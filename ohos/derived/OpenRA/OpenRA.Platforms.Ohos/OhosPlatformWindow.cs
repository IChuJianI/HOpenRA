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
using System.Threading;
using OpenRA.Primitives;
using OpenRA.Platforms.Default;

namespace OpenRA.Platforms.Ohos
{
	sealed class OhosPlatformWindow : ThreadAffine, IPlatformWindow
	{
		const int ResizeRelayoutDelayMs = 250;

		readonly Lock syncObject = new();
		readonly OhosInput input = new();
		Size windowSize;
		Size surfaceSize;
		float scaleModifier;
		bool disposed;

		readonly IntPtr display;
		readonly IntPtr config;
		IntPtr surface;

		readonly OhosGraphicsContext glContext;
		readonly ThreadedGraphicsContext threadedContext;
		long resizeRelayoutDeadline;
		bool resizeRelayoutPending;

		internal IntPtr Display => display;
		internal IntPtr Config => config;
		internal IntPtr Surface => surface;

		public IGraphicsContext Context { get; }

		public Size NativeWindowSize
		{
			get
			{
				lock (syncObject)
					return windowSize;
			}
		}

		public Size EffectiveWindowSize
		{
			get
			{
				lock (syncObject)
					return new Size((int)(windowSize.Width / scaleModifier), (int)(windowSize.Height / scaleModifier));
			}
		}

		// Physical pixels per ArkUI logical (vp) pixel. The cursor images are authored
// in logical pixels, so the SDL convention of pixel-doubling above 1.5 keeps
// them the intended physical size on a high-density screen.
		public float NativeWindowScale => OhosNative.OhosWindowScale();

		public float EffectiveWindowScale
		{
			get
			{
				lock (syncObject)
					return scaleModifier;
			}
		}

		public Size SurfaceSize
		{
			get
			{
				lock (syncObject)
					return surfaceSize;
			}
		}

		public int DisplayCount => 1;
		public int CurrentDisplay => 0;
		public bool HasInputFocus { get; internal set; } = true;
		public bool IsSuspended { get; internal set; }
		public GLProfile GLProfile => GLProfile.Embedded;
		public GLProfile[] SupportedGLProfiles { get; } = [GLProfile.Embedded];

		public event Action<float, float, float, float> OnWindowScaleChanged = (oldNative, oldEffective, newNative, newEffective) => { };

		public OhosPlatformWindow(Size requestEffectiveWindowSize, float scaleModifier, int vertexBatchSize, int indexBatchSize)
		{
			this.scaleModifier = scaleModifier;

			display = OhosNative.eglGetDisplay(IntPtr.Zero);
			if (display == IntPtr.Zero)
				throw new InvalidOperationException("Can not get EGL display.");

			if (OhosNative.eglInitialize(display, IntPtr.Zero, IntPtr.Zero) != 1)
				throw new InvalidOperationException($"Can not initialize EGL. (EGL error 0x{OhosNative.eglGetError():X})");

			OhosNative.eglBindAPI(OhosNative.EGL_OPENGL_ES_API);

			var configAttribs = new[]
			{
				OhosNative.EGL_SURFACE_TYPE, OhosNative.EGL_WINDOW_BIT,
				OhosNative.EGL_RENDERABLE_TYPE, OhosNative.EGL_OPENGL_ES3_BIT,
				OhosNative.EGL_RED_SIZE, 8,
				OhosNative.EGL_GREEN_SIZE, 8,
				OhosNative.EGL_BLUE_SIZE, 8,
				OhosNative.EGL_ALPHA_SIZE, 8,
				OhosNative.EGL_DEPTH_SIZE, 16,
				OhosNative.EGL_NONE,
			};

			var configs = new IntPtr[1];
			if (OhosNative.eglChooseConfig(display, configAttribs, configs, 1, out var numConfig) != 1 || numConfig < 1)
				throw new InvalidOperationException($"Can not find an EGL config. (EGL error 0x{OhosNative.eglGetError():X})");

			config = configs[0];

			if (OhosNative.NativeWindow == IntPtr.Zero)
				throw new InvalidOperationException("OHOS native window handle is missing.");

			surface = OhosNative.eglCreateWindowSurface(display, config, OhosNative.NativeWindow, IntPtr.Zero);
			if (surface == IntPtr.Zero)
				throw new InvalidOperationException($"Can not create EGL window surface. (EGL error 0x{OhosNative.eglGetError():X})");

			OhosNative.eglQuerySurface(display, surface, OhosNative.EGL_WIDTH, out var width);
			OhosNative.eglQuerySurface(display, surface, OhosNative.EGL_HEIGHT, out var height);

			if (width <= 0 || height <= 0)
			{
				width = requestEffectiveWindowSize.Width;
				height = requestEffectiveWindowSize.Height;
			}

			if (width <= 0 || height <= 0)
			{
				width = 1920;
				height = 1080;
			}

			windowSize = new Size(width, height);
			surfaceSize = new Size(width, height);

			Console.WriteLine($"Using OHOS surface: {width}x{height}");

			glContext = new OhosGraphicsContext(this);
			threadedContext = new ThreadedGraphicsContext(glContext, vertexBatchSize, indexBatchSize);
			Context = threadedContext;
			Context.SetVSyncEnabled(Game.Settings.Graphics.VSync);
		}

		internal IntPtr RecreateEglSurface(int requestedWidth, int requestedHeight)
		{
			var oldSurface = surface;
			var newSurface = OhosNative.eglCreateWindowSurface(display, config, OhosNative.NativeWindow, IntPtr.Zero);
			if (newSurface == IntPtr.Zero)
			{
				Console.WriteLine($"egl: recreate surface failed (EGL error 0x{OhosNative.eglGetError():X})");
				return IntPtr.Zero;
			}

			surface = newSurface;
			if (oldSurface != IntPtr.Zero)
				OhosNative.eglDestroySurface(display, oldSurface);

			OhosNative.eglQuerySurface(display, newSurface, OhosNative.EGL_WIDTH, out var width);
			OhosNative.eglQuerySurface(display, newSurface, OhosNative.EGL_HEIGHT, out var height);

			if (width <= 0 || height <= 0)
			{
				width = requestedWidth;
				height = requestedHeight;
			}

			lock (syncObject)
			{
				windowSize = new Size(width, height);
				surfaceSize = new Size(width, height);
			}

			Console.WriteLine($"egl: surface recreated requested {requestedWidth}x{requestedHeight} actual {width}x{height}");
			return newSurface;
		}

		public IHardwareCursor CreateHardwareCursor(string name, Size size, byte[] data, int2 hotspot, bool pixelDouble)
		{
			VerifyThreadAffinity();
			if (OhosNative.OhosCursorWindowId() < 0)
				return null;

			if (NativeWindowScale > 1.5f || pixelDouble)
			{
				data = DoublePixelData(data, size);
				size = new Size(2 * size.Width, 2 * size.Height);
				hotspot *= 2;
			}

			var handle = OhosNative.OhosCursorCreate(data, size.Width, size.Height, hotspot.X, hotspot.Y);
			if (handle == 0)
			{
				Console.WriteLine($"Failed to create hardware cursor {name}.");
				return null;
			}

			return new OhosHardwareCursor(name, handle);
		}

		static byte[] DoublePixelData(byte[] data, Size size)
		{
			var scaledData = new byte[4 * data.Length];
			for (var y = 0; y < size.Height; y++)
			{
				for (var x = 0; x < size.Width; x++)
				{
					var a = 4 * (y * size.Width + x);
					var b = 8 * (2 * y * size.Width + x);
					var c = b + 8 * size.Width;
					for (var i = 0; i < 4; i++)
						scaledData[b + i] = scaledData[b + 4 + i] = scaledData[c + i] = scaledData[c + 4 + i] = data[a + i];
				}
			}

			return scaledData;
		}

		public void SetHardwareCursor(IHardwareCursor cursor)
		{
			VerifyThreadAffinity();
			if (cursor is OhosHardwareCursor hardwareCursor)
				hardwareCursor.Show();
			else if (cursor == null)
				OhosNative.OhosCursorShowDefault();
		}

		public void SetWindowTitle(string title)
		{
			VerifyThreadAffinity();
			Console.WriteLine($"Window title: {title}");
		}

		public void SetRelativeMouseMode(bool mode) { }

		public void SetScaleModifier(float scale)
		{
			var oldScaleModifier = scaleModifier;
			scaleModifier = scale;
			OnWindowScaleChanged(NativeWindowScale, oldScaleModifier, NativeWindowScale, scaleModifier);
		}

		public void Dispose()
		{
			if (disposed)
				return;

			disposed = true;

			Context?.Dispose();

			if (surface != IntPtr.Zero && display != IntPtr.Zero)
				OhosNative.eglDestroySurface(display, surface);

			if (display != IntPtr.Zero)
				OhosNative.eglTerminate(display);
		}

		public void GrabWindowMouseFocus() { }
		public void ReleaseWindowMouseFocus() { }

		public void PumpInput(IInputHandler inputHandler)
		{
			VerifyThreadAffinity();
			HandlePendingResize();
			input.PumpInput(inputHandler, EffectiveWindowScale);
		}

		void HandlePendingResize()
		{
			var now = Environment.TickCount64;
			if (OhosNative.OhosTakeSurfaceResize(out var width, out var height) != 0 && width > 0 && height > 0)
			{
				bool changed;
				lock (syncObject)
					changed = width != windowSize.Width || height != windowSize.Height;

				if (changed)
				{
					// Adopt the new size immediately so the renderer lays out for it,
					// then rebuild the EGL surface on the render thread.
					lock (syncObject)
					{
						windowSize = new Size(width, height);
						surfaceSize = new Size(width, height);
					}

					var requestedWidth = width;
					var requestedHeight = height;
					threadedContext.Post(() => glContext.RecreateSurface(requestedWidth, requestedHeight));
					Console.WriteLine($"egl: resize requested {width}x{height}");
				}

				resizeRelayoutDeadline = now + ResizeRelayoutDelayMs;
				resizeRelayoutPending = true;
			}

			// Widget bounds and viewport zooms are only refreshed once dragging settles.
			if (resizeRelayoutPending && now >= resizeRelayoutDeadline)
			{
				resizeRelayoutPending = false;
				Game.RunAfterTick(Game.OnWindowResized);
			}
		}

		public string GetClipboardText()
		{
			VerifyThreadAffinity();
			return "";
		}

		public bool SetClipboardText(string text)
		{
			VerifyThreadAffinity();
			return false;
		}

		public bool TryOpenUrl(string url)
		{
			return false;
		}
	}
}