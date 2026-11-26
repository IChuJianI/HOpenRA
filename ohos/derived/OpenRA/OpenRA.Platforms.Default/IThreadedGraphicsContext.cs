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

namespace OpenRA.Platforms.Default
{
	using OpenRA.Primitives;

	/// <summary>
	/// Backend graphics context that ThreadedGraphicsContext drives from its dedicated render thread.
	/// </summary>
	interface IThreadedGraphicsContext : IGraphicsContext
	{
		void InitializeOpenGL();
		IFrameBuffer CreateFrameBuffer(Size s, ITextureInternal texture, Color clearColor);
	}
}