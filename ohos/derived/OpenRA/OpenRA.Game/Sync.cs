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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA
{
	[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
	public sealed class VerifySyncAttribute : Attribute { }

	// Marker interface
	public interface ISync { }

	public static class Sync
	{
		static readonly ConcurrentCache<Type, Func<object, int>> HashFunctions =
			new(GenerateHashFunc);

		internal static Func<object, int> GetHashFunction(ISync sync)
		{
			return HashFunctions[sync.GetType()];
		}

		internal static int Hash(ISync sync)
		{
			return GetHashFunction(sync)(sync);
		}

		static readonly FrozenDictionary<Type, Func<object, int>> CustomHashFunctions = new Dictionary<Type, Func<object, int>>
		{
			{ typeof(int2), o => HashInt2((int2)o) },
			{ typeof(CPos), o => HashCPos((CPos)o) },
			{ typeof(CVec), o => HashCVec((CVec)o) },
			{ typeof(WDist), o => HashUsingHashCode((WDist)o) },
			{ typeof(WPos), o => HashUsingHashCode((WPos)o) },
			{ typeof(WVec), o => HashUsingHashCode((WVec)o) },
			{ typeof(WAngle), o => HashUsingHashCode((WAngle)o) },
			{ typeof(WRot), o => HashUsingHashCode((WRot)o) },
			{ typeof(Actor), o => HashActor((Actor)o) },
			{ typeof(Player), o => HashPlayer((Player)o) },
			{ typeof(Target), o => HashTarget((Target)o) },
		}.ToFrozenDictionary();

		static int HashValue(Type type, object value)
		{
			if (CustomHashFunctions.TryGetValue(type, out var hashFunction))
				return hashFunction(value);

			if (type == typeof(bool))
				return (bool)value ? 0xaaa : 0x555;

			if (type == typeof(int))
				return (int)value;

			throw new NotImplementedException($"{nameof(VerifySyncAttribute)} on member of unhashable type: {type.FullName}");
		}

		static Func<object, int> GenerateHashFunc(Type t)
		{
			const BindingFlags Binding = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
			var fields = t.GetFields(Binding).Where(x => x.HasAttribute<VerifySyncAttribute>()).ToArray();
			var props = t.GetProperties(Binding).Where(x => x.HasAttribute<VerifySyncAttribute>()).ToArray();

			return o =>
			{
				var hash = 0;
				foreach (var field in fields)
					hash ^= HashValue(field.FieldType, field.GetValue(o));

				foreach (var prop in props)
					hash ^= HashValue(prop.PropertyType, prop.GetValue(o, null));

				return hash;
			};
		}

		public static int HashInt2(int2 i2)
		{
			return ((i2.X * 5) ^ (i2.Y * 3)) / 4;
		}

		public static int HashCPos(CPos i2)
		{
			return i2.Bits;
		}

		public static int HashCVec(CVec i2)
		{
			return ((i2.X * 5) ^ (i2.Y * 3)) / 4;
		}

		public static int HashActor(Actor a)
		{
			if (a != null)
				return (int)(a.ActorID << 16);
			return 0;
		}

		public static int HashPlayer(Player p)
		{
			if (p != null)
				return (int)(p.PlayerActor.ActorID << 16) * 0x567;
			return 0;
		}

		public static int HashTarget(Target t)
		{
			switch (t.Type)
			{
				case TargetType.Actor:
					return (int)(t.Actor.ActorID << 16) * 0x567;

				case TargetType.FrozenActor:
					var actor = t.FrozenActor.Actor;
					if (actor == null)
						return 0;

					return (int)(actor.ActorID << 16) * 0x567;

				case TargetType.Terrain:
					return HashUsingHashCode(t.CenterPosition);

				case TargetType.Invalid:
				default:
					return 0;
			}
		}

		public static int HashUsingHashCode<T>(T t)
		{
			return t.GetHashCode();
		}

		public static void RunUnsynced(World world, Action fn)
		{
			RunUnsynced(Game.Settings.Debug.SyncCheckUnsyncedCode, world, () => { fn(); return true; });
		}

		public static void RunUnsynced(bool checkSyncHash, World world, Action fn)
		{
			RunUnsynced(checkSyncHash, world, () => { fn(); return true; });
		}

		static int unsyncCount = 0;

		public static T RunUnsynced<T>(World world, Func<T> fn)
		{
			return RunUnsynced(Game.Settings.Debug.SyncCheckUnsyncedCode, world, fn);
		}

		public static T RunUnsynced<T>(bool checkSyncHash, World world, Func<T> fn)
		{
			unsyncCount++;

			// Detect sync changes in top level entry point only. Do not recalculate sync hash during reentry.
			var sync = unsyncCount == 1 && checkSyncHash && world != null ? world.SyncHash() : 0;

			// Running this inside a try with a finally statement means unsyncCount is decremented as soon as fn completes
			try
			{
				return fn();
			}
			finally
			{
				unsyncCount--;

				// When the world is disposing all actors and effects have been removed
				// So do not check the hash for a disposing world since it definitively has changed
				if (unsyncCount == 0 && checkSyncHash && world != null && !world.Disposing && sync != world.SyncHash())
					throw new InvalidOperationException("RunUnsynced: sync-changing code may not run here");
			}
		}

		public static void AssertUnsynced(string message)
		{
			if (unsyncCount == 0)
				throw new InvalidOperationException(message);
		}
	}
}
