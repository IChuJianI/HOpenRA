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

namespace OpenRA.Platforms.Ohos
{
	public static class OhosNative
	{
		public const int EGL_SUCCESS = 0x3000;
		public const int EGL_NONE = 0x3038;
		public const int EGL_OPENGL_ES_API = 0x30A0;
		public const int EGL_SURFACE_TYPE = 0x3033;
		public const int EGL_WINDOW_BIT = 0x0004;
		public const int EGL_RENDERABLE_TYPE = 0x3040;
		public const int EGL_OPENGL_ES3_BIT = 0x0040;
		public const int EGL_RED_SIZE = 0x3024;
		public const int EGL_GREEN_SIZE = 0x3023;
		public const int EGL_BLUE_SIZE = 0x3022;
		public const int EGL_ALPHA_SIZE = 0x3021;
		public const int EGL_DEPTH_SIZE = 0x3025;
		public const int EGL_CONTEXT_CLIENT_VERSION = 0x3098;
		public const int EGL_WIDTH = 0x3057;
		public const int EGL_HEIGHT = 0x3056;

		// Filled in by the NativeAOT host before Game.InitializeAndRun is called.
		public static IntPtr NativeWindow = IntPtr.Zero;

		static IntPtr glesHandle;
		static bool glesLoadFailed;

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern IntPtr eglGetDisplay(IntPtr nativeDisplay);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglInitialize(IntPtr display, IntPtr major, IntPtr minor);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglTerminate(IntPtr display);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglBindAPI(int api);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglChooseConfig(IntPtr display, int[] attribList, IntPtr[] configs, int configSize, out int numConfig);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern IntPtr eglCreateWindowSurface(IntPtr display, IntPtr config, IntPtr nativeWindow, IntPtr attribList);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglDestroySurface(IntPtr display, IntPtr surface);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern IntPtr eglCreateContext(IntPtr display, IntPtr config, IntPtr shareContext, int[] attribList);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglDestroyContext(IntPtr display, IntPtr context);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglMakeCurrent(IntPtr display, IntPtr draw, IntPtr read, IntPtr context);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglSwapBuffers(IntPtr display, IntPtr surface);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglSwapInterval(IntPtr display, int interval);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglQuerySurface(IntPtr display, IntPtr surface, int attribute, out int value);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern IntPtr eglGetProcAddress(string procName);

		[DllImport("libEGL.so", CallingConvention = CallingConvention.Cdecl)]
		internal static extern int eglGetError();

		public static IntPtr EglProc(string name)
		{
			return eglGetProcAddress(name);
		}

		// eglGetProcAddress may return null for core GLES entry points, so fall back
		// to the driver's exported symbols. HarmonyOS has no libdl.so (dlopen/dlsym
		// live in musl's libc), so the portable NativeLibrary loader is used instead.
		public static IntPtr GlesExport(string name)
		{
			if (glesHandle == IntPtr.Zero && !glesLoadFailed)
			{
				try
				{
					glesHandle = NativeLibrary.Load("libGLESv3.so");
					Console.WriteLine("gl: libGLESv3 handle 0x" + glesHandle.ToString("X"));
				}
				catch (Exception e)
				{
					glesLoadFailed = true;
					Console.WriteLine("gl: NativeLibrary.Load(libGLESv3.so) failed: " + e.GetType().Name + ": " + e.Message);
				}
			}

			if (glesHandle != IntPtr.Zero && NativeLibrary.TryGetExport(glesHandle, name, out var export))
				return export;

			return IntPtr.Zero;
		}

		public static IntPtr LoadGL(string name)
		{
			var address = EglProc(name);
			if (address != IntPtr.Zero)
				return address;

			return GlesExport(name);
		}

		[StructLayout(LayoutKind.Sequential)]
		public struct InputEvent
		{
			public int Kind;
			public int Code;
			public int Mods;
			public float X;
			public float Y;
		}

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern int OhosPollInput([Out] InputEvent[] events, int max);

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern float OhosWindowScale();

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern int OhosTakeSurfaceResize(out int width, out int height);

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern int OhosCursorWindowId();

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern long OhosCursorCreate(byte[] bgra, int width, int height, int hotspotX, int hotspotY);

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern int OhosCursorShow(long handle);

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern void OhosCursorShowDefault();

		[DllImport("libentry.so", CallingConvention = CallingConvention.Cdecl)]
		public static extern void OhosCursorDestroy(long handle);
	}
}