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
using System.Runtime.InteropServices;

namespace OpenRA.Support
{
	public static class OhosPerf
	{
		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		static extern int OhosPerfCpu(out long processNs, out long threadNs);

		static bool unavailable;

		public static bool TryGetCpuTime(out long processNs, out long threadNs)
		{
			processNs = 0;
			threadNs = 0;
			if (unavailable)
				return false;

			try
			{
				return OhosPerfCpu(out processNs, out threadNs) == 0;
			}
			catch (DllNotFoundException)
			{
				unavailable = true;
				return false;
			}
			catch (EntryPointNotFoundException)
			{
				unavailable = true;
				return false;
			}
		}
	}
}
