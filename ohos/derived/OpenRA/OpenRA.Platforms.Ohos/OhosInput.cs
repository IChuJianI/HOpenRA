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
using System.Collections.Generic;
using OpenRA.Platforms.Default;
using OpenRA.Primitives;

namespace OpenRA.Platforms.Ohos
{
	static class OhosInputEventKind
	{
		public const int KeyDown = 1;
		public const int KeyUp = 2;
		public const int MouseDown = 3;
		public const int MouseUp = 4;
		public const int MouseMove = 5;
		public const int MouseScroll = 6;
	}

	sealed class OhosInput
	{
		readonly OhosNative.InputEvent[] buffer = new OhosNative.InputEvent[64];
		readonly HashSet<Keycode> heldKeys = new();
		int2 lastMouse;
		bool hasMousePosition;
		MouseButton pressedButtons;
		MouseButton lastPressedButton;
		Modifiers modifiers;
		bool pollFailed;
		bool loggedFirstMouse;
		bool loggedFirstScroll;
		int keyLogs;

		// The native side resolves the pointer into window pixels; the engine
		// hit-tests in effective window coordinates, i.e. surface pixels divided
		// by the UI scale.
		public void PumpInput(IInputHandler inputHandler, float windowScale)
		{
			int count;
			try
			{
				count = OhosNative.OhosPollInput(buffer, buffer.Length);
			}
			catch (Exception e)
			{
				if (!pollFailed)
				{
					pollFailed = true;
					Log.Write("debug", "Failed to poll OHOS input events: " + e.Message);
				}

				return;
			}

			var toEffective = windowScale > 0.1f ? 1f / windowScale : 1f;
			for (var i = 0; i < count; i++)
			{
				var ev = buffer[i];
				switch (ev.Kind)
				{
					case OhosInputEventKind.KeyDown:
						HandleKey(inputHandler, ev, KeyInputEvent.Down);
						break;
					case OhosInputEventKind.KeyUp:
						HandleKey(inputHandler, ev, KeyInputEvent.Up);
						break;
					case OhosInputEventKind.MouseDown:
					case OhosInputEventKind.MouseUp:
					case OhosInputEventKind.MouseMove:
						HandleMouse(inputHandler, ev, toEffective);
						break;
					case OhosInputEventKind.MouseScroll:
						HandleScroll(inputHandler, ev, toEffective);
						break;
				}
			}
		}

		// Set by the shell when the modifier mask was sampled from the
		// compositor rather than inferred from the key event stream.
		const int ExternalModsValid = 0x100;

		void HandleKey(IInputHandler inputHandler, OhosNative.InputEvent ev, KeyInputEvent keyEvent)
		{
			var key = MapKeycode(ev.Code);
			if (key == Keycode.UNKNOWN)
				return;

			var externalMods = (ev.Mods & ExternalModsValid) != 0;
			var modifier = MapModifier(key);
			if (externalMods)
			{
				modifiers = (Modifiers)(ev.Mods & ~ExternalModsValid);
				inputHandler.ModifierKeys(modifiers);
			}
			else if (modifier != Modifiers.None)
			{
				if (keyEvent == KeyInputEvent.Down)
					modifiers |= modifier;
				else
					modifiers &= ~modifier;

				inputHandler.ModifierKeys(modifiers);
			}

			// The shell sends the character the compositor produced (shift,
			// caps lock and layout applied); fall back to keycode synthesis
			// only for events without one.
			var codePoint = (int)ev.X;
			var text = codePoint >= 0x20 && codePoint <= 0xFFFF && codePoint != 0x7F
				? (char)codePoint
				: TextOf(key);

			// OS auto-repeat arrives as repeated downs without an up, which is
			// also how widgets distinguish held hotkeys from fresh presses.
			var repeat = false;
			if (keyEvent == KeyInputEvent.Down)
				repeat = !heldKeys.Add(key);
			else
				heldKeys.Remove(key);

			var tapCount = keyEvent == KeyInputEvent.Down
				? MultiTapDetection.DetectFromKeyboard(key, modifiers)
				: MultiTapDetection.InfoFromKeyboard(key, modifiers);

			if (keyLogs < 16 && keyEvent == KeyInputEvent.Down)
			{
				keyLogs++;
				Console.WriteLine($"key: raw={ev.Code} text=0x{codePoint:x} mods={(int)modifiers} tap={tapCount} repeat={repeat} source={(externalMods ? "shell" : "tracked")}");
			}

			inputHandler.OnKeyInput(new KeyInput
			{
				Event = keyEvent,
				Key = key,
				Modifiers = modifiers,
				MultiTapCount = tapCount,
				UnicodeChar = keyEvent == KeyInputEvent.Down ? text : '\0',
				IsRepeat = repeat
			});

			if (keyEvent == KeyInputEvent.Down && (modifiers & (Modifiers.Ctrl | Modifiers.Alt | Modifiers.Meta)) == Modifiers.None)
			{
				if (text != '\0')
					inputHandler.OnTextInput(text.ToString());
			}
		}

		void HandleMouse(IInputHandler inputHandler, OhosNative.InputEvent ev, float toEffective)
		{
			var location = new int2((int)MathF.Round(ev.X * toEffective), (int)MathF.Round(ev.Y * toEffective));
			var delta = hasMousePosition ? new int2(location.X - lastMouse.X, location.Y - lastMouse.Y) : int2.Zero;
			lastMouse = location;
			hasMousePosition = true;

			if (!loggedFirstMouse)
			{
				loggedFirstMouse = true;
				Console.WriteLine($"input: window px=({ev.X:F0},{ev.Y:F0}) effective=({location.X},{location.Y}) scale={1f / toEffective:F3}");
			}

			var named = ev.Code switch
			{
				1 => MouseButton.Left,
				2 => MouseButton.Right,
				3 => MouseButton.Middle,
				_ => MouseButton.None
			};

			var mouseEvent = ev.Kind switch
			{
				OhosInputEventKind.MouseDown => MouseInputEvent.Down,
				OhosInputEventKind.MouseUp => MouseInputEvent.Up,
				_ => MouseInputEvent.Move
			};

			// Mirrors the SDL platform: Move carries the held buttons, Up names
			// the button being released (falling back to the press), and the tap
			// count lets widgets detect double clicks.
			var button = named;
			var multiTapCount = 0;
			if (mouseEvent == MouseInputEvent.Down)
			{
				if (named == MouseButton.None)
					return;

				pressedButtons |= named;
				lastPressedButton = named;
				multiTapCount = MultiTapDetection.DetectFromMouse((byte)named, location);
			}
			else if (mouseEvent == MouseInputEvent.Up)
			{
				// Release events occasionally omit the button; pair them with
				// the most recent press instead of clearing every held button.
				if (named == MouseButton.None)
					named = lastPressedButton != MouseButton.None ? lastPressedButton : pressedButtons;

				if (named == MouseButton.None)
					return;

				button = named;
				pressedButtons &= ~named;
				lastPressedButton = pressedButtons;
				multiTapCount = MultiTapDetection.InfoFromMouse((byte)button);
			}
			else
				button = pressedButtons;

			inputHandler.OnMouseInput(new MouseInput(mouseEvent, button, location, delta, modifiers, multiTapCount));
		}

		void HandleScroll(IInputHandler inputHandler, OhosNative.InputEvent ev, float toEffective)
		{
			var location = new int2((int)MathF.Round(ev.X * toEffective), (int)MathF.Round(ev.Y * toEffective));
			lastMouse = location;
			hasMousePosition = true;

			if (!loggedFirstScroll)
			{
				loggedFirstScroll = true;
				Console.WriteLine($"input: scroll ticks=({ev.Mods},{ev.Code}) effective=({location.X},{location.Y}) scale={1f / toEffective:F3}");
			}

			// The shell already reduced the axis stream to whole detents; the
			// code field carries the vertical and the mods field the horizontal
			// tick count, matching SDL's (0, wheel.y) delta order and sign.
			inputHandler.OnMouseInput(new MouseInput(MouseInputEvent.Scroll, MouseButton.None, location, new int2(ev.Mods, ev.Code), modifiers, 0));
		}

		char TextOf(Keycode key)
		{
			if (key >= Keycode.A && key <= Keycode.Z)
			{
				var c = (char)('a' + (key - Keycode.A));
				var upper = (modifiers & Modifiers.Shift) != 0;
				return upper ? char.ToUpperInvariant(c) : c;
			}

			if (key >= Keycode.NUMBER_0 && key <= Keycode.NUMBER_9)
				return (char)('0' + (key - Keycode.NUMBER_0));

			if (key == Keycode.SPACE)
				return ' ';

			return '\0';
		}

		static Modifiers MapModifier(Keycode key)
		{
			return key switch
			{
				Keycode.LSHIFT or Keycode.RSHIFT => Modifiers.Shift,
				Keycode.LCTRL or Keycode.RCTRL => Modifiers.Ctrl,
				Keycode.LALT or Keycode.RALT => Modifiers.Alt,
				Keycode.LGUI or Keycode.RGUI => Modifiers.Meta,
				_ => Modifiers.None
			};
		}

		// HarmonyOS KeyCode values (see @ohos.multimodalInput.keyCode).
		static Keycode MapKeycode(int code)
		{
			if (code >= 2000 && code <= 2009)
				return Keycode.NUMBER_0 + (code - 2000);

			if (code >= 2017 && code <= 2042)
				return Keycode.A + (code - 2017);

			switch (code)
			{
				case 2012: return Keycode.UP;
				case 2013: return Keycode.DOWN;
				case 2014: return Keycode.LEFT;
				case 2015: return Keycode.RIGHT;
				case 2016: return Keycode.RETURN;
				case 2043: return Keycode.COMMA;
				case 2044: return Keycode.PERIOD;
				case 2045: return Keycode.LALT;
				case 2046: return Keycode.RALT;
				case 2047: return Keycode.LSHIFT;
				case 2048: return Keycode.RSHIFT;
				case 2049: return Keycode.TAB;
				case 2050: return Keycode.SPACE;
				case 2054: return Keycode.RETURN;
				case 2055: return Keycode.BACKSPACE;
				case 2056: return Keycode.BACKQUOTE;
				case 2057: return Keycode.MINUS;
				case 2058: return Keycode.EQUALS;
				case 2059: return Keycode.LEFTBRACKET;
				case 2060: return Keycode.RIGHTBRACKET;
				case 2061: return Keycode.BACKSLASH;
				case 2062: return Keycode.SEMICOLON;
				case 2063: return Keycode.QUOTE;
				case 2064: return Keycode.SLASH;
				case 2065: return Keycode.AT;
				case 2066: return Keycode.PLUS;
				case 2067: return Keycode.APPLICATION;
				case 2068: return Keycode.PAGEUP;
				case 2069: return Keycode.PAGEDOWN;
				case 2070: return Keycode.ESCAPE;
				case 2071: return Keycode.DELETE;
				case 2072: return Keycode.LCTRL;
				case 2073: return Keycode.RCTRL;
				case 2074: return Keycode.CAPSLOCK;
				case 2076: return Keycode.LGUI;
				case 2077: return Keycode.RGUI;
				case 2081: return Keycode.HOME;
				case 2082: return Keycode.END;
				case 2083: return Keycode.INSERT;
				case 2090: return Keycode.F1;
				case 2091: return Keycode.F2;
				case 2092: return Keycode.F3;
				case 2093: return Keycode.F4;
				case 2094: return Keycode.F5;
				case 2095: return Keycode.F6;
				case 2096: return Keycode.F7;
				case 2097: return Keycode.F8;
				case 2098: return Keycode.F9;
				case 2099: return Keycode.F10;
				case 2100: return Keycode.F11;
				case 2101: return Keycode.F12;
				case 2103: return Keycode.KP_0;
				case 2104: return Keycode.KP_1;
				case 2105: return Keycode.KP_2;
				case 2106: return Keycode.KP_3;
				case 2107: return Keycode.KP_4;
				case 2108: return Keycode.KP_5;
				case 2109: return Keycode.KP_6;
				case 2110: return Keycode.KP_7;
				case 2111: return Keycode.KP_8;
				case 2112: return Keycode.KP_9;
				case 2113: return Keycode.KP_DIVIDE;
				case 2114: return Keycode.KP_MULTIPLY;
				case 2115: return Keycode.KP_MINUS;
				case 2116: return Keycode.KP_PLUS;
				case 2117: return Keycode.KP_PERIOD;
				case 2118: return Keycode.KP_COMMA;
				case 2119: return Keycode.KP_ENTER;
				case 2120: return Keycode.KP_EQUALS;
				default: return Keycode.UNKNOWN;
			}
		}
	}
}