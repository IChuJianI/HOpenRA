#!/usr/bin/env python3
"""Generate FieldLoader collection registrations for NativeAOT.

The HAP sandbox forbids executable memory, so NativeAOT cannot build the
reflection invokers that FieldLoader's Activator/MethodInfo.Invoke path needs.
Instead we statically register every closed collection type that mod YAML can
produce, giving FieldLoader compiled create/add/finish delegates.

Scans field/property declarations plus FieldLoader.GetValue<T> calls in
OpenRA.Game, OpenRA.Mods.Common and OpenRA.Mods.Cnc.
"""

import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "derived", "OpenRA")
ASSEMBLIES = ["OpenRA.Game", "OpenRA.Mods.Common", "OpenRA.Mods.Cnc"]
OUT = os.path.join(ROOT, "OpenRA.Ohos.Aot", "FieldLoaderCollections.g.cs")

SHAPES = {
    "HashSet": "System.Collections.Generic.HashSet",
    "List": "System.Collections.Generic.List",
    "Dictionary": "System.Collections.Generic.Dictionary",
    "ImmutableArray": "System.Collections.Immutable.ImmutableArray",
    "FrozenSet": "System.Collections.Frozen.FrozenSet",
    "FrozenDictionary": "System.Collections.Frozen.FrozenDictionary",
    "BitSet": "OpenRA.Primitives.BitSet",
    "Nullable": "System.Nullable",
}

PRIMITIVES = {
    "string": "string", "int": "int", "uint": "uint", "long": "long",
    "ulong": "ulong", "short": "short", "ushort": "ushort", "byte": "byte",
    "sbyte": "sbyte", "float": "float", "double": "double", "decimal": "decimal",
    "bool": "bool", "char": "char", "object": "object",
    "Type": "System.Type", "MethodInfo": "System.Reflection.MethodInfo",
    "MethodBase": "System.Reflection.MethodBase",
    "DateTime": "System.DateTime", "TimeSpan": "System.TimeSpan",
    "Guid": "System.Guid",
    "Vector2": "System.Numerics.Vector2", "Vector3": "System.Numerics.Vector3",
    "Vector4": "System.Numerics.Vector4",
}

HEAD_RE = re.compile(r"\b(HashSet|List|Dictionary|ImmutableArray|FrozenSet|FrozenDictionary|BitSet|Nullable)\s*<")
# FieldLoader only loads public fields (non-public ones need an explicit
# [Require]/[LoadUsing], and the codebase has none), so only public fields
# are scanned. Private runtime fields like List<PaintMarkerTile> must not be
# registered because they are inaccessible from the AOT assembly anyway.
DECL_RE = re.compile(
    r"(?:^|\n)[ \t]*(?:\[[^\]\n]*\][ \t]*)*(public[ \t]+)"
    r"(?:static[ \t]+|readonly[ \t]+|new[ \t]+|unsafe[ \t]+)*"
    r"(?:HashSet|List|Dictionary|ImmutableArray|FrozenSet|FrozenDictionary|BitSet|Nullable)\s*<")
GETVALUE_RE = re.compile(r"\bGetValue\s*<")
NS_RE = re.compile(r"^\s*namespace\s+([A-Za-z_][\w.]*)\s*([;{])")
USING_RE = re.compile(r"^\s*using\s+(?:static\s+)?([A-Za-z_][\w.]*)\s*;")
TYPE_RE = re.compile(r"\b(?:class|struct|interface|enum|record(?:\s+(?:class|struct))?)\s+([A-Za-z_]\w*)")

TYPE_PARAM_NAMES = {
    "T", "K", "V", "E", "TKey", "TValue", "TElement", "TItem", "TInfo",
    "TTrait", "TAttribute", "TSelf", "TState", "TWidget", "TParams",
    "TResult", "TBase", "TEnum", "TNode", "TRoot", "TSource", "TTarget",
    "TType", "TArg", "TArgs", "TFirst", "TSecond", "TIn", "TOut",
}


def strip_comments(text):
    text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
    text = re.sub(r"//[^\n]*", "", text)
    return text


def split_top(text, sep=","):
    parts, depth, cur = [], 0, []
    for ch in text:
        if ch in "<([":
            depth += 1
        elif ch in ">)]":
            depth -= 1
        if ch == sep and depth == 0:
            parts.append("".join(cur))
            cur = []
        else:
            cur.append(ch)
    parts.append("".join(cur))
    return parts


def parse_generic_at(text, pos):
    """text[pos] == '<'; return (inner_text, end_index_past_gt) or None."""
    depth = 0
    for i in range(pos, len(text)):
        ch = text[i]
        if ch == "<":
            depth += 1
        elif ch == ">":
            depth -= 1
            if depth == 0:
                return text[pos + 1:i], i + 1
    return None


def normalize(t):
    t = re.sub(r"\s+", "", t)
    return t


def collect_generic_nodes(expr, out):
    """Given a (possibly nested) type expression, add every collection-shaped node."""
    expr = normalize(expr)
    m = HEAD_RE.search(expr)
    if not m:
        return
    inner, _ = parse_generic_at(expr, m.end() - 1)
    if inner is None:
        return
    head = m.group(1)
    args = [a for a in split_top(inner)]
    if head == "Nullable":
        return
    key = head + "<" + ",".join(args) + ">"
    out.add(key)
    for a in args:
        collect_generic_nodes(a, out)


def register_types(text, file_ns, index, public_types):
    ns = file_ns
    depth = 0
    braces = []
    pending = None
    for line in text.splitlines():
        m = NS_RE.match(line)
        if m:
            ns = m.group(1)
        if pending is None:
            tm = TYPE_RE.search(line)
            if tm:
                # Accessibility of the type itself; nested types also require
                # every enclosing type to be public to be usable elsewhere.
                is_public = "public" in line[:tm.start()].split()
                pending = (tm.group(1), is_public)
        opens = line.count("{")
        closes = line.count("}")
        if pending is not None and opens > 0:
            name, is_public = pending
            outer_public = all(b[2] for b in braces)
            braces.append([name, depth + 1, is_public])
            qualified = ".".join([ns] + [b[0] for b in braces])
            index.setdefault(name, set()).add(qualified)
            if is_public and outer_public:
                public_types.add(qualified)
            pending = None
        elif pending is not None and ";" in line:
            # Positional record (`record struct Foo(...);`) has no body braces;
            # still index it so it can be resolved as an element type.
            name, is_public = pending
            if "record" in line:
                qualified = ".".join([ns] + [b[0] for b in braces] + [name])
                index.setdefault(name, set()).add(qualified)
                if is_public and all(b[2] for b in braces):
                    public_types.add(qualified)
            pending = None
        depth += opens - closes
        while braces and depth < braces[-1][1]:
            braces.pop()


def main():
    files = []
    for asm in ASSEMBLIES:
        base = os.path.join(SRC, asm)
        for dirpath, dirnames, filenames in os.walk(base):
            dirnames[:] = [d for d in dirnames if d not in ("bin", "obj")]
            for name in filenames:
                if name.endswith(".cs"):
                    files.append(os.path.join(dirpath, name))
    print(f"scanning {len(files)} files")

    index = {}
    public_types = set()
    file_meta = {}
    for path in files:
        try:
            with open(path, "r", encoding="utf-8", errors="replace") as f:
                raw = f.read()
        except OSError:
            continue
        text = strip_comments(raw)
        ns = ""
        m = re.search(r"^\s*namespace\s+([A-Za-z_][\w.]*)", text, flags=re.M)
        if m:
            ns = m.group(1)
        usings = set(x.group(1) for x in USING_RE.finditer(text))
        file_meta[path] = (ns, usings)
        register_types(text, ns, index, public_types)

    local = {}
    for simple, quals in index.items():
        for q in quals:
            # The generated registrations live in the AOT assembly and can only
            # name types that are public all the way out.
            if q in public_types:
                local.setdefault(simple, set()).add(q)

    def resolve(expr, ctx_ns, ctx_usings):
        expr = normalize(expr)
        if not expr:
            return None
        if expr.endswith("[]"):
            inner = resolve(expr[:-2], ctx_ns, ctx_usings)
            return inner + "[]" if inner else None
        m = re.match(r"^(.*?)<(.*)>$", expr)
        if m:
            head, inner = m.group(1), m.group(2)
            base = SHAPES.get(head) or PRIMITIVES.get(head)
            if base is None:
                return None
            args = [resolve(a, ctx_ns, ctx_usings) for a in split_top(inner)]
            if any(a is None for a in args):
                return None
            return base + "<" + ",".join(args) + ">"
        if expr in PRIMITIVES:
            return PRIMITIVES[expr]
        simple = expr.rsplit(".", 1)[-1]
        if simple in TYPE_PARAM_NAMES:
            return None
        if "." in expr:
            # nested type reference like Outer.Inner: find an indexed match ending with it
            for cand in local.get(simple, ()):
                if cand.endswith("." + expr):
                    return cand
            return None
        cands = local.get(simple)
        if not cands:
            return None
        if len(cands) == 1:
            return next(iter(cands))
        for cand in cands:
            cand_ns = cand.rsplit(".", 1)[0]
            if cand_ns == ctx_ns or cand_ns in ctx_usings or any(cand_ns.endswith("." + u) for u in ctx_usings):
                return cand
        return sorted(cands)[0]

    found = set()
    skipped = set()
    for path in files:
        try:
            with open(path, "r", encoding="utf-8", errors="replace") as f:
                raw = f.read()
        except OSError:
            continue
        text = strip_comments(raw)
        ctx_ns, ctx_usings = file_meta.get(path, ("", set()))
        matched = []
        for m in DECL_RE.finditer(text):
            pos = text.rfind("<", m.start(), m.end())
            parsed = parse_generic_at(text, pos)
            if parsed:
                head = text[m.start():pos].split()
                if head:
                    matched.append(head[-1] + "<" + parsed[0] + ">")
        for m in GETVALUE_RE.finditer(text):
            parsed = parse_generic_at(text, m.end() - 1)
            if parsed:
                matched.append(parsed[0])
        for expr in matched:
            nodes = set()
            collect_generic_nodes(expr, nodes)
            for node in nodes:
                m = re.match(r"^(\w+)<(.*)>$", node)
                head, inner = m.group(1), m.group(2)
                args = split_top(inner)
                resolved = [resolve(a, ctx_ns, ctx_usings) for a in args]
                if any(r is None for r in resolved):
                    skipped.add(node)
                    continue
                found.add((head, tuple(resolved)))

    lines = []
    lines.append("// <auto-generated>")
    lines.append("// Generated by ohos/tools/gen_fieldloader_collections.py.")
    lines.append("// OpenRA is GPLv3; this generated file inherits that license.")
    lines.append("// </auto-generated>")
    lines.append("")
    lines.append("namespace OpenRA.Ohos.Aot")
    lines.append("{")
    lines.append("\t/// <summary>")
    lines.append("\t/// Static registrations that let FieldLoader build every YAML collection")
    lines.append("\t/// without reflection invoke, which NativeAOT cannot emit on OHOS.")
    lines.append("\t/// </summary>")
    lines.append("\tstatic class FieldLoaderCollections")
    lines.append("\t{")
    lines.append("\t\tpublic static void RegisterAll()")
    lines.append("\t\t{")
    seen_calls = set()
    bit_sets = sorted((h, a) for h, a in found if h == "BitSet")
    for head, args in sorted(found):
        if head == "BitSet":
            continue
        if head in ("Dictionary", "FrozenDictionary"):
            k, v = args
            call = f"\t\t\tFieldLoader.RegisterDictionaryType<{k}, {v}>();"
        else:
            call = f"\t\t\tFieldLoader.RegisterCollectionType<{args[0]}>();"
        if call in seen_calls:
            continue
        seen_calls.add(call)
        lines.append(call)
    for head, args in bit_sets:
        call = f"\t\t\tFieldLoader.RegisterBitSetType<{args[0]}>();"
        if call in seen_calls:
            continue
        seen_calls.add(call)
        lines.append(call)
    lines.append("\t\t}")
    lines.append("\t}")
    lines.append("}")
    lines.append("")

    with open(OUT, "w", encoding="utf-8") as f:
        f.write("\n".join(lines))

    print(f"wrote {OUT}: {len(seen_calls)} registrations")
    print(f"skipped {len(skipped)} unresolved nodes")
    if skipped:
        for s in sorted(skipped)[:40]:
            print("  skip:", s)


if __name__ == "__main__":
    main()