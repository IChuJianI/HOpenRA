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
using System.IO;
using OpenRA.Primitives;

namespace OpenRA.Platforms.Default
{
	sealed class Texture : ThreadAffine, ITextureInternal
	{
		// Not all of these are exposed as constants elsewhere, they are only used by the diagnostics here.
		const int GL_TEXTURE_BINDING_2D = 0x8069;
		const int GL_ACTIVE_TEXTURE = 0x84E0;
		const int GL_CURRENT_PROGRAM = 0x8B8D;
		const int GL_UNPACK_ALIGNMENT = 0x0CF5;

		static int glStateDumps;

		uint texture;
		TextureScaleFilter scaleFilter;
		bool bgraUnsupported;

		static bool ReportGl(string label, uint texture)
		{
			if (!OpenGL.TryDrainGLErrors(out var text))
				return false;

			Console.WriteLine($"tex-gl: {text}; at={label}; tex={texture}");
			if (glStateDumps < 8)
			{
				glStateDumps++;
				OpenGL.glGetIntegerv(GL_TEXTURE_BINDING_2D, out var bound);
				OpenGL.glGetIntegerv(GL_ACTIVE_TEXTURE, out var unit);
				OpenGL.glGetIntegerv(GL_CURRENT_PROGRAM, out var program);
				OpenGL.glGetIntegerv(OpenGL.GL_FRAMEBUFFER_BINDING, out var framebuffer);
				OpenGL.glGetIntegerv(GL_UNPACK_ALIGNMENT, out var alignment);
				OpenGL.glGetIntegerv(OpenGL.GL_UNPACK_ROW_LENGTH, out var rowLength);
				Console.WriteLine($"tex-state: bound={bound} unit=0x{unit:X4} program={program} fbo={framebuffer} unpackAlign={alignment} rowLength={rowLength}");
			}

			return true;
		}

		public uint ID => texture;
		public Size Size { get; private set; }

		bool disposed;

		public TextureScaleFilter ScaleFilter
		{
			get => scaleFilter;

			set
			{
				VerifyThreadAffinity();
				if (scaleFilter == value)
					return;

				scaleFilter = value;
				PrepareTexture();
			}
		}

		public Texture()
		{
			OpenGL.glGenTextures(1, out texture);
			ReportGl("genTextures", texture);
		}

		bool PrepareTexture()
		{
			var ok = !ReportGl("pre", texture);
			OpenGL.glBindTexture(OpenGL.GL_TEXTURE_2D, texture);
			if (ReportGl("bindTexture", texture))
				ok = false;

			var filter = scaleFilter == TextureScaleFilter.Linear ? OpenGL.GL_LINEAR : OpenGL.GL_NEAREST;
			OpenGL.glTexParameteri(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MAG_FILTER, filter);
			if (ReportGl("magFilter", texture))
				ok = false;
			OpenGL.glTexParameteri(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MIN_FILTER, filter);
			if (ReportGl("minFilter", texture))
				ok = false;

			OpenGL.glTexParameterf(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_WRAP_S, OpenGL.GL_CLAMP_TO_EDGE);
			if (ReportGl("wrapS", texture))
				ok = false;
			OpenGL.glTexParameterf(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_WRAP_T, OpenGL.GL_CLAMP_TO_EDGE);
			if (ReportGl("wrapT", texture))
				ok = false;

			OpenGL.glTexParameteri(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_BASE_LEVEL, 0);
			if (ReportGl("baseLevel", texture))
				ok = false;
			OpenGL.glTexParameteri(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MAX_LEVEL, 0);
			if (ReportGl("maxLevel", texture))
				ok = false;

			return ok;
		}

		static void LogSlowUpload(int width, int height, long start)
		{
			var elapsed = Environment.TickCount64 - start;
			if (elapsed >= 20)
				Console.WriteLine($"tex: slow upload {width}x{height} {elapsed}ms");
		}

		bool UploadData(IntPtr data, int width, int height, bool bgra)
		{
			var prepared = PrepareTexture();
			var internalFormat = !bgra ? OpenGL.GL_RGBA : (OpenGL.Profile == GLProfile.Embedded ? OpenGL.GL_BGRA : OpenGL.GL_RGBA8);
			var pixelFormat = bgra ? OpenGL.GL_BGRA : OpenGL.GL_RGBA;

			var start = Environment.TickCount64;
			OpenGL.glTexImage2D(OpenGL.GL_TEXTURE_2D, 0, internalFormat, width, height, 0, pixelFormat, OpenGL.GL_UNSIGNED_BYTE, data);
			var failed = ReportGl(bgra ? "texImage-bgra" : "texImage-rgba", texture);

			LogSlowUpload(width, height, start);
			return prepared && !failed;
		}

		public void SetData(byte[] colors, int width, int height)
		{
			VerifyThreadAffinity();
			if (!Exts.IsPowerOf2(width) || !Exts.IsPowerOf2(height))
				throw new InvalidDataException($"Non-power-of-two array {width}x{height}");

			Size = new Size(width, height);

			bool ok;
			unsafe
			{
				fixed (byte* ptr = &colors[0])
					ok = UploadData(new IntPtr(ptr), width, height, !bgraUnsupported);
			}

			if (ok)
				return;

			// Some drivers reject BGRA as an upload format on ES3, retry with plain RGBA.
			Console.WriteLine($"tex-upload: retrying {width}x{height} as RGBA");
			bgraUnsupported = true;
			var rgba = new byte[colors.Length];
			for (var i = 0; i + 3 < colors.Length; i += 4)
			{
				rgba[i] = colors[i + 2];
				rgba[i + 1] = colors[i + 1];
				rgba[i + 2] = colors[i];
				rgba[i + 3] = colors[i + 3];
			}

			unsafe
			{
				fixed (byte* ptr = rgba)
				{
					if (!UploadData(new IntPtr(ptr), width, height, false))
						Console.WriteLine($"tex-upload: rgba retry also failed {width}x{height}");
				}
			}
		}

		void SetSubData(IntPtr data, int xoffset, int yoffset, int width, int height)
		{
			PrepareTexture();

			OpenGL.glPixelStorei(OpenGL.GL_UNPACK_ROW_LENGTH, Size.Width);
			OpenGL.glPixelStorei(OpenGL.GL_UNPACK_SKIP_PIXELS, xoffset);
			OpenGL.glPixelStorei(OpenGL.GL_UNPACK_SKIP_ROWS, yoffset);

			OpenGL.glTexSubImage2D(OpenGL.GL_TEXTURE_2D, 0, xoffset, yoffset, width, height,
				OpenGL.GL_BGRA, OpenGL.GL_UNSIGNED_BYTE, data);

			ReportGl("texSubImage", texture);

			OpenGL.glPixelStorei(OpenGL.GL_UNPACK_ROW_LENGTH, 0);
			OpenGL.glPixelStorei(OpenGL.GL_UNPACK_SKIP_PIXELS, 0);
			OpenGL.glPixelStorei(OpenGL.GL_UNPACK_SKIP_ROWS, 0);
		}

		public void SetSubData(byte[] colors, int xoffset, int yoffset, int width, int height)
		{
			VerifyThreadAffinity();
			unsafe
			{
				fixed (byte* ptr = &colors[0])
					SetSubData(new IntPtr(ptr), xoffset, yoffset, width, height);
			}
		}

		public void SetFloatData(float[] data, int width, int height)
		{
			VerifyThreadAffinity();
			if (!Exts.IsPowerOf2(width) || !Exts.IsPowerOf2(height))
				throw new InvalidDataException($"Non-power-of-two array {width}x{height}");

			Size = new Size(width, height);
			unsafe
			{
				fixed (float* ptr = &data[0])
				{
					PrepareTexture();
					var start = Environment.TickCount64;
					OpenGL.glTexImage2D(OpenGL.GL_TEXTURE_2D, 0, OpenGL.GL_RGBA16F, width, height,
						0, OpenGL.GL_RGBA, OpenGL.GL_FLOAT, new IntPtr(ptr));
					ReportGl("texImage-float", texture);

					LogSlowUpload(width, height, start);
				}
			}
		}

		public void SetDataFromReadBuffer(Rectangle rect)
		{
			VerifyThreadAffinity();
			if (!Exts.IsPowerOf2(rect.Width) || !Exts.IsPowerOf2(rect.Height))
				throw new InvalidDataException($"Non-power-of-two rectangle {rect.Width}x{rect.Height}");

			PrepareTexture();

			// ES3 requires a sized internal format for glCopyTexImage2D; the BGRA enum is not valid here.
			OpenGL.glCopyTexImage2D(OpenGL.GL_TEXTURE_2D, 0, OpenGL.GL_RGBA8, rect.X, rect.Y, rect.Width, rect.Height, 0);
			ReportGl("copyTexImage", texture);
		}

		public byte[] GetData()
		{
			VerifyThreadAffinity();
			var data = new byte[4 * Size.Width * Size.Height];

			// GLES doesn't support glGetTexImage so data must be read back via a frame buffer
			if (OpenGL.Profile == GLProfile.Embedded)
			{
				// Query the active framebuffer so we can restore it afterwards
				OpenGL.glGetIntegerv(OpenGL.GL_FRAMEBUFFER_BINDING, out var lastFramebuffer);

				OpenGL.glGenFramebuffers(1, out var framebuffer);
				OpenGL.glBindFramebuffer(OpenGL.GL_FRAMEBUFFER, framebuffer);
				OpenGL.CheckGLError();

				OpenGL.glFramebufferTexture2D(OpenGL.GL_FRAMEBUFFER, OpenGL.GL_COLOR_ATTACHMENT0, OpenGL.GL_TEXTURE_2D, texture, 0);
				OpenGL.CheckGLError();

				var canReadBGRA = OpenGL.Features.HasFlag(OpenGL.GLFeatures.ESReadFormatBGRA);

				unsafe
				{
					fixed (byte* ptr = &data[0])
					{
						var intPtr = new IntPtr(ptr);

						var format = canReadBGRA ? OpenGL.GL_BGRA : OpenGL.GL_RGBA;
						OpenGL.glReadPixels(0, 0, Size.Width, Size.Height, format, OpenGL.GL_UNSIGNED_BYTE, intPtr);
						OpenGL.CheckGLError();
					}
				}

				// Convert RGBA to BGRA
				if (!canReadBGRA)
				{
					for (var i = 0; i < 4 * Size.Width * Size.Height; i += 4)
					{
						(data[i + 2], data[i]) = (data[i], data[i + 2]);
					}
				}

				OpenGL.glBindFramebuffer(OpenGL.GL_FRAMEBUFFER, (uint)lastFramebuffer);
				OpenGL.glDeleteFramebuffers(1, ref framebuffer);
				OpenGL.CheckGLError();
			}
			else
			{
				OpenGL.glBindTexture(OpenGL.GL_TEXTURE_2D, texture);
				unsafe
				{
					fixed (byte* ptr = &data[0])
					{
						var intPtr = new IntPtr(ptr);
						OpenGL.glGetTexImage(OpenGL.GL_TEXTURE_2D, 0, OpenGL.GL_BGRA,
							OpenGL.GL_UNSIGNED_BYTE, intPtr);
					}
				}

				OpenGL.CheckGLError();
			}

			return data;
		}

		public void SetEmpty(int width, int height)
		{
			VerifyThreadAffinity();
			if (!Exts.IsPowerOf2(width) || !Exts.IsPowerOf2(height))
				throw new InvalidDataException($"Non-power-of-two array {width}x{height}");

			Size = new Size(width, height);
			if (!UploadData(IntPtr.Zero, width, height, true))
			{
				Console.WriteLine($"tex-upload: empty {width}x{height} retrying as RGBA");
				if (!UploadData(IntPtr.Zero, width, height, false))
					Console.WriteLine($"tex-upload: empty RGBA retry also failed {width}x{height}");
			}
		}

		public void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			OpenGL.glDeleteTextures(1, ref texture);
		}
	}
}
