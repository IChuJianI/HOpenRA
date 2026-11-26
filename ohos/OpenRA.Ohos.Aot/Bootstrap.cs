using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenRA;
using OpenRA.Platforms.Ohos;

namespace OpenRA.Ohos.Aot
{
    public static class Bootstrap
    {
        sealed class LogWriter : TextWriter
        {
            readonly object sync = new();
            readonly StreamWriter writer;

            public LogWriter(string path)
            {
                // Append so diagnostics from a crash survive the next launch.
                writer = new StreamWriter(path, true, new UTF8Encoding(false)) { AutoFlush = true };
            }

            public override Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                lock (sync)
                    writer.Write(value);
            }

            public override void Write(string value)
            {
                lock (sync)
                    writer.Write(value);
            }

            public override void WriteLine(string value)
            {
                lock (sync)
                    writer.WriteLine(value);
            }

            protected override void Dispose(bool disposing)
            {
                lock (sync)
                    writer.Dispose();
                base.Dispose(disposing);
            }
        }

        [UnmanagedCallersOnly(EntryPoint = "PalOpenRAStart")]
        public static int Start(IntPtr supportDirPtr, IntPtr nativeWindow, IntPtr languagePtr)
        {
            var supportDir = supportDirPtr == IntPtr.Zero
                ? ""
                : Marshal.PtrToStringUTF8(supportDirPtr) ?? "";
            var seedLanguage = languagePtr == IntPtr.Zero
                ? ""
                : Marshal.PtrToStringUTF8(languagePtr) ?? "";

            try
            {
                Directory.CreateDirectory(supportDir);
                var log = new LogWriter(Path.Combine(supportDir, "engine.log"));
                Console.SetOut(log);
                Console.SetError(log);

                Console.WriteLine("time: " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + "Z");
                Console.WriteLine("runtime: NativeAOT (no JIT)");
                Console.WriteLine("framework: " + RuntimeInformation.FrameworkDescription);
                Console.WriteLine("os: " + RuntimeInformation.OSDescription);
                Console.WriteLine("support: " + supportDir);
                Console.WriteLine("native window: 0x" + nativeWindow.ToInt64().ToString("X"));

                if (nativeWindow == IntPtr.Zero)
                    throw new InvalidOperationException("Native window handle was not provided.");

                OhosNative.NativeWindow = nativeWindow;
                Game.PlatformFactory = () => new OhosPlatform();

                // NativeAOT cannot emit reflection invokers on OHOS, so every
                // collection shape that mod YAML can produce is compiled here.
                FieldLoaderCollections.RegisterAll();

                var launchArgs = new List<string>
                {
                    "Game.Mod=ra",
                    "Engine.EngineDir=" + supportDir,
                    "Engine.SupportDir=" + supportDir
                };

                // First run only: seed the UI scale from the display density so the
                // interface matches the device scale. Later launches keep the
                // user's saved value from settings.yaml.
                var settingsPath = Path.Combine(supportDir, "settings.yaml");
                if (!File.Exists(settingsPath))
                {
                    var scale = OhosNative.OhosWindowScale();
                    Console.WriteLine("first run: ui scale " + scale.ToString(CultureInfo.InvariantCulture));
                    Console.WriteLine("first run: seed language '" + seedLanguage + "'");
                    launchArgs.Add("Graphics.UIScale=" + scale.ToString(CultureInfo.InvariantCulture));
                    if (seedLanguage == "zh-CN")
                        launchArgs.Add("Game.Language=zh-CN");
                }
                else
                {
                    // Earlier settings files predate the language option, so their
                    // saved "en" is the field default rather than a user choice.
                    var migrationFlag = Path.Combine(supportDir, ".lang-default-zh");
                    if (!File.Exists(migrationFlag))
                    {
                        try
                        {
                            var lines = File.ReadAllLines(settingsPath);
                            for (var i = 0; i < lines.Length; i++)
                            {
                                if (lines[i].Trim() == "Language: en")
                                {
                                    lines[i] = lines[i].Replace("Language: en", "Language: zh-CN");
                                    File.WriteAllLines(settingsPath, lines);
                                    Console.WriteLine("language migration: en -> zh-CN");
                                    break;
                                }
                            }

                            File.WriteAllText(migrationFlag, "1");
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine("language migration failed: " + e.Message);
                        }
                    }

                    try
                    {
                        foreach (var line in File.ReadAllLines(settingsPath))
                            if (line.TrimStart().StartsWith("Language:", StringComparison.Ordinal))
                                Console.WriteLine("settings.yaml: " + line.Trim());
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine("settings.yaml: unreadable (" + e.Message + ")");
                    }
                }

                var status = Game.InitializeAndRun(launchArgs.ToArray());

                Console.WriteLine("game exited with status " + status);
                return 0;
            }
            catch (Exception e)
            {
                try
                {
                    // e.ToString() keeps the inner exception chain visible; reflection Invoke
// failures hide the real cause inside a TargetInvocationException otherwise.
                    File.AppendAllText(
                        Path.Combine(supportDir, "engine.log"),
                        "FATAL " + e + Environment.NewLine);
                }
                catch
                {
                    // nothing else we can do without a log
                }

                return 1;
            }
        }
    }
}