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
using OpenRA.Primitives;
using OpenRA.Platforms.Default;

namespace OpenRA.Platforms.Ohos
{
	public class OhosPlatform : IPlatform
	{
		public IPlatformWindow CreateWindow(
			Size size, WindowMode windowMode, float scaleModifier, int vertexBatchSize, int indexBatchSize, int videoDisplay, GLProfile profile)
		{
			return new OhosPlatformWindow(size, scaleModifier, vertexBatchSize, indexBatchSize);
		}

		public ISoundEngine CreateSound(string device)
		{
			try
			{
				var engine = new OpenAlSoundEngine(device);
				Console.WriteLine("sound: OpenAL engine ready (shim=soft_oal, device=" + (device ?? "default") + ")");
				return engine;
			}
			catch (Exception e)
			{
				Console.WriteLine("sound: OpenAL engine failed: " + e.GetType().Name + ": " + e.Message);
				return new DummySoundEngine();
			}
		}

		public IFont CreateFont(byte[] data)
		{
			return new FreeTypeFont(data);
		}
	}
}