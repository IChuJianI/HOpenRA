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

namespace OpenRA.Platforms.Ohos
{
	sealed class OhosHardwareCursor : IHardwareCursor
	{
		readonly string name;
		long handle;

		public OhosHardwareCursor(string name, long handle)
		{
			this.name = name;
			this.handle = handle;
		}

		public void Show()
		{
			if (handle != 0 && OhosNative.OhosCursorShow(handle) == 0)
				Console.WriteLine($"Failed to show hardware cursor {name}.");
		}

		public void Dispose()
		{
			if (handle != 0)
			{
				OhosNative.OhosCursorDestroy(handle);
				handle = 0;
			}
		}
	}
}