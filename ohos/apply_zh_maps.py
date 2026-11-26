#!/usr/bin/env python3
"""Merge Chinese campaign map translations into the derived RA tree.

Sources:
- map.ftl briefing/map strings: community patch Janlhin/OpenRA_simplified_chinese
  (files/mods/ra/maps/<map>/map.ftl, playtest-20261026 layout).
- Mission titles and mission group headers: translations authored here.

Only keys already present in our map.ftl are replaced; unmatched keys stay English.
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PATCH = os.path.join(ROOT, "ohos/third_party/OpenRA_Simplified_Chinese-main")
PATCH_MAPS = os.path.join(PATCH, "playtest-20261026/files/mods/ra/maps")
FALLBACK_MAPS = os.path.join(PATCH, "release-20250330/files/mods/ra/maps")
MAPS = os.path.join(ROOT, "ohos/derived/OpenRA/mods/ra/maps")

TITLES = {
    "allies-01": "01：身陷重围",
    "allies-02": "02：以一敌五",
    "allies-03a": "03a：死路",
    "allies-03b": "03b：死路",
    "allies-04": "04：以一敌十",
    "allies-05a": "05a：谭雅的故事",
    "allies-05b": "05b：谭雅的故事",
    "allies-05c": "05c：谭雅的故事",
    "allies-06a": "06a：瘫痪铁幕研究",
    "allies-06b": "06b：瘫痪铁幕研究",
    "allies-07": "07：沉没的宝藏",
    "allies-08a": "08a：保卫超时空传送仪",
    "allies-08b": "08b：保卫超时空传送仪",
    "allies-09a": "09a：撤离科西金",
    "allies-10a": "10a：疑云",
    "allies-10b": "10b：证据",
    "allies-13": "13：集中爆破",
    "ant-01": "01：发现",
    "ant-03": "03：猎杀！",
    "evacuation": "撤离行动",
    "exodus": "逃亡",
    "infiltration": "渗透行动",
    "fall-of-greece-1-personal-war": "希腊陷落 1：私人恩怨",
    "fall-of-greece-2-evacuation": "希腊陷落 2：撤离",
    "in-the-nick-of-time": "千钧一发",
    "intervention": "武装干涉",
    "monster-tank-madness": "怪物坦克狂潮",
    "mousetrap": "捕鼠夹",
    "negotiations": "谈判",
    "production-disruption": "破坏生产",
    "proving-grounds": "试验场",
    "sarin-gas-1-crackdown": "沙林毒气 1：镇压",
    "sarin-gas-2-down-under": "沙林毒气 2：深入腹地",
    "sarin-gas-3-controlled-burn": "沙林毒气 3：受控焚烧",
    "shock-therapy": "休克疗法",
    "siberian-conflict-1-fresh-tracks": "西伯利亚冲突 1：新足迹",
    "siberian-conflict-3-wasteland": "西伯利亚冲突 3：荒原",
    "situation-critical": "危急时刻",
    "soviet-01": "01：血的教训",
    "soviet-02a": "02a：细红线",
    "soviet-02b": "02b：细红线",
    "soviet-03": "03：秘密清扫",
    "soviet-04a": "04a：深入敌后",
    "soviet-04b": "04b：深入敌后",
    "soviet-05": "05：远方雷声",
    "soviet-06a": "06a：格罗兹尼河之桥",
    "soviet-06b": "06b：维兹戈伊河之桥",
    "soviet-07": "07：问题核心",
    "soviet-08a": "08a：调查厄尔巴岛",
    "soviet-08b": "08b：调查厄尔巴岛",
    "soviet-09": "09：清除隐患",
    "soviet-10": "10：监工",
    "soviet-11a": "11a：沉没成本",
    "soviet-11b": "11b：沉没成本",
    "soviet-13a": "13a：夺取超时空传送仪",
    "soviet-13b": "13b：夺取超时空传送仪",
    "soviet-soldier-volkov-n-chitzkoi": "苏联战士沃尔科夫与奇兹科伊",
    "survival01": "生存 01",
    "survival02": "生存 02",
    "top-o-the-world": "世界之巅",
}

DIFFICULTY_ZH = {
    "easy": "简单",
    "normal": "普通",
    "hard": "困难",
    "tough": "真硬汉",
    "veryeasy": "非常简单",
    "endless": "无尽模式",
}
DIFFICULTY_ORDER = ["easy", "normal", "hard", "tough", "veryeasy", "endless"]


GROUP_HEADERS = {
    "Allied Campaign": "盟军战役",
    "Soviet Campaign": "苏军战役",
    "Counterstrike Allied Missions": "反击行动·盟军任务",
    "Counterstrike Soviet Missions": "反击行动·苏军任务",
    "Aftermath Allied Missions": "余波·盟军任务",
    "Aftermath Soviet Missions": "余波·苏军任务",
    "OpenRA Originals": "OpenRA 原创",
    "Ant Missions": "蚂蚁任务",
}

KEY_RE = re.compile(r"^([A-Za-z][A-Za-z0-9_.-]*)\s*=", re.M)


def key_blocks(text):
    """Return ordered list of (key, block_text) using Fluent message boundaries."""
    lines = text.splitlines(keepends=True)
    blocks = []
    key = None
    buf = []
    for line in lines:
        if line.startswith("#"):
            continue
        m = KEY_RE.match(line)
        if m:
            if key is not None:
                blocks.append((key, "".join(buf)))
            key = m.group(1)
            buf = [line]
        elif key is not None:
            buf.append(line)
    if key is not None:
        blocks.append((key, "".join(buf)))
    return blocks


def strip_block(block):
    """Drop trailing blank/comment lines that belong to the next section."""
    lines = block.splitlines(keepends=True)
    while lines and (lines[-1].strip() == "" or lines[-1].startswith("#")):
        lines.pop()
    return "".join(lines)


def load_patch_ftl(map_name):
    for base in (PATCH_MAPS, FALLBACK_MAPS):
        path = os.path.join(base, map_name, "map.ftl")
        if os.path.isfile(path):
            return open(path, encoding="utf-8").read(), path
    return None, None


def merge_map_ftl(map_name):
    our = os.path.join(MAPS, map_name, "map.ftl")
    if not os.path.isfile(our):
        return 0, "no map.ftl"
    patch_text, src = load_patch_ftl(map_name)
    if patch_text is None:
        return 0, "no patch"
    patch_blocks = dict(key_blocks(patch_text))
    our_blocks = key_blocks(open(our, encoding="utf-8").read())
    replaced = []
    parts = []
    for key, block in our_blocks:
        if key in patch_blocks:
            parts.append(strip_block(patch_blocks[key]).rstrip("\n") + "\n")
            replaced.append(key)
        else:
            parts.append(strip_block(block).rstrip("\n") + "\n")
    text = "\n".join(p.rstrip("\n") for p in parts) + "\n"
    open(our, "w", encoding="utf-8").write(text)
    return len(replaced), src


def update_title(map_name):
    path = os.path.join(MAPS, map_name, "map.yaml")
    if not os.path.isfile(path):
        return False
    text = open(path, encoding="utf-8").read()
    new, n = re.subn(r"(?m)^Title:.*$", "Title: " + TITLES[map_name], text, count=1)
    if n != 1:
        return False
    open(path, "w", encoding="utf-8").write(new)
    return True


def update_group_headers():
    path = os.path.join(ROOT, "ohos/derived/OpenRA/mods/ra/missions.yaml")
    text = open(path, encoding="utf-8").read()
    for en, zh in GROUP_HEADERS.items():
        text = re.sub(r"(?m)^" + re.escape(en) + r":$", zh + ":", text)
    open(path, "w", encoding="utf-8").write(text)
    return path



def difficulty_value_keys(map_name):
    path = os.path.join(MAPS, map_name, "rules.yaml")
    if not os.path.isfile(path):
        return None
    text = open(path, encoding="utf-8").read()
    trait = re.search(r"(?ms)^\tScriptLobbyDropdown@difficulty:\n(.*?)(?=^\t[A-Za-z]|\Z)", text)
    if not trait:
        return None
    values = re.search(r"(?ms)^\t\tValues:\n(.*?)(?=^\t\t[A-Za-z]|\Z)", trait.group(1))
    if not values:
        return []
    return re.findall(r"(?m)^\t\t\t[a-z0-9]+:\s*options-difficulty\.([A-Za-z0-9_-]+)", values.group(1))


def inject_difficulty(map_name):
    keys = difficulty_value_keys(map_name)
    if not keys:
        return 0
    path = os.path.join(MAPS, map_name, "map.ftl")
    if not os.path.isfile(path):
        return 0
    text = open(path, encoding="utf-8").read()
    keys = [k for k in DIFFICULTY_ORDER if k in keys]
    m = re.search(r"(?m)^options-difficulty =\n((?:    \.[A-Za-z0-9_-]+ = .*\n)*)", text)
    if m:
        have = re.findall(r"(?m)^    \.([A-Za-z0-9_-]+) = ", m.group(1))
        missing = [k for k in keys if k not in have]
        if not missing:
            return 0
        add = "".join(f"    .{k} = {DIFFICULTY_ZH[k]}\n" for k in missing)
        end = m.start(1) + len(m.group(1))
        text = text[:end] + add + text[end:]
    else:
        add = "".join(f"    .{k} = {DIFFICULTY_ZH[k]}\n" for k in keys)
        text = text.rstrip("\n") + "\n\noptions-difficulty =\n" + add
    open(path, "w", encoding="utf-8").write(text)
    return len(keys)


def strip_lobby_titles():
    removed = 0
    for map_name in sorted(os.listdir(MAPS)):
        path = os.path.join(MAPS, map_name, "map.ftl")
        if not os.path.isfile(path):
            continue
        text = open(path, encoding="utf-8").read()
        stripped = re.sub(r"(?m)^skirmish-title = .*\n?", "", text).rstrip("\n") + "\n"
        if stripped != text:
            open(path, "w", encoding="utf-8").write(stripped)
            removed += 1
    return removed


def main():
    if not os.path.isdir(PATCH_MAPS):
        sys.exit("patch tree missing: " + PATCH_MAPS)
    total = 0
    for name in sorted(TITLES):
        n, src = merge_map_ftl(name)
        total += n
        print(f"{name}: keys={n} <- {src}")
        if not update_title(name):
            print(f"  WARN: title not updated for {name}")
    for name in sorted(os.listdir(MAPS)):
        n = inject_difficulty(name)
        if n:
            print(f"{name}: difficulty keys={n}")
    print("lobby title overrides removed:", strip_lobby_titles())
    print("group headers:", update_group_headers())
    print("total keys replaced:", total)


if __name__ == "__main__":
    main()