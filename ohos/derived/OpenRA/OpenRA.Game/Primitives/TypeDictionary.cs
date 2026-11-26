#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace OpenRA.Primitives
{
	public class TypeDictionary : IEnumerable<object>
	{
		// Keys are only known at runtime, and NativeAOT cannot instantiate generic
		// types at runtime. Storage is therefore untyped; the typed views are
		// created by generic code that is compiled at the call sites.
		readonly Dictionary<Type, TypeStorage> data;

		public TypeDictionary()
		{
			data = [];
		}

		public TypeDictionary(TypeDictionary cloneFrom)
		{
			data = cloneFrom.data.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Clone());
		}

		TypeStorage InnerGet(Type t)
		{
			return data.GetOrAdd(t, static _ => new TypeStorage());
		}

		public void Add(object val)
		{
			var t = val.GetType();

			foreach (var i in t.GetInterfaces())
				InnerAdd(i, val);
			foreach (var tt in t.BaseTypes())
				InnerAdd(tt, val);
		}

		void InnerAdd(Type t, object val)
		{
			InnerGet(t).Add(val);
		}

		public bool Contains<T>()
		{
			return data.ContainsKey(typeof(T));
		}

		public bool Contains(Type t)
		{
			return data.ContainsKey(t);
		}

		public T Get<T>()
		{
			return Get<T>(true);
		}

		public T GetOrDefault<T>()
		{
			return Get<T>(false);
		}

		T Get<T>(bool throwsIfMissing)
		{
			if (!data.TryGetValue(typeof(T), out var storage))
			{
				if (throwsIfMissing)
					throw new InvalidOperationException($"TypeDictionary does not contain instance of type `{typeof(T)}`");
				return default;
			}

			var list = storage.Objects;
			if (list.Count > 1)
				throw new InvalidOperationException($"TypeDictionary contains multiple instances of type `{typeof(T)}`");
			return (T)list[0];
		}

		public IReadOnlyCollection<T> WithInterface<T>()
		{
			if (data.TryGetValue(typeof(T), out var storage))
				return storage.View<T>();

			return [];
		}

		public void Remove<T>(T val)
		{
			var t = val.GetType();

			foreach (var i in t.GetInterfaces())
				InnerRemove(i, val);
			foreach (var tt in t.BaseTypes())
				InnerRemove(tt, val);
		}

		void InnerRemove(Type t, object val)
		{
			if (!data.TryGetValue(t, out var storage))
				return;

			storage.Remove(val);
			if (storage.Count == 0)
				data.Remove(t);
		}

		public void TrimExcess()
		{
			data.TrimExcess();
			foreach (var t in data.Keys)
				InnerGet(t).TrimExcess();
		}

		public IEnumerator<object> GetEnumerator()
		{
			return WithInterface<object>().GetEnumerator();
		}

		IEnumerator IEnumerable.GetEnumerator()
		{
			return GetEnumerator();
		}

		sealed class TypeStorage
		{
			public readonly List<object> Objects = [];
			object typedView;

			public int Count => Objects.Count;

			public void Add(object value)
			{
				Objects.Add(value);
			}

			public void Remove(object value)
			{
				Objects.Remove(value);
			}

			public void TrimExcess()
			{
				Objects.TrimExcess();
			}

			public TypeStorage Clone()
			{
				var clone = new TypeStorage();
				clone.Objects.AddRange(Objects);
				return clone;
			}

			public IReadOnlyCollection<T> View<T>()
			{
				if (typedView is TypedView<T> view)
					return view;

				view = new TypedView<T>(Objects);
				typedView = view;
				return view;
			}
		}

		sealed class TypedView<T> : IReadOnlyCollection<T>
		{
			readonly List<object> items;

			public TypedView(List<object> items)
			{
				this.items = items;
			}

			public int Count => items.Count;

			public IEnumerator<T> GetEnumerator()
			{
				foreach (var item in items)
					yield return (T)item;
			}

			IEnumerator IEnumerable.GetEnumerator()
			{
				return GetEnumerator();
			}
		}
	}

	public static class TypeExts
	{
		public static IEnumerable<Type> BaseTypes(this Type t)
		{
			while (t != null)
			{
				yield return t;
				t = t.BaseType;
			}
		}
	}
}