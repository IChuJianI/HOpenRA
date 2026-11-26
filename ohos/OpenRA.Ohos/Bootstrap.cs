using System;
using System.IO;
using System.Runtime.InteropServices;

public static class Bootstrap
{
    public static int StartFromNative(IntPtr argPtr)
    {
        string supportDir = Marshal.PtrToStringUTF8(argPtr) ?? "";
        try
        {
            Directory.CreateDirectory(supportDir);
            string logPath = Path.Combine(supportDir, "managed.log");
            using (var writer = new StreamWriter(logPath, false))
            {
                writer.WriteLine("time: " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + "Z");
                writer.WriteLine("framework: " + RuntimeInformation.FrameworkDescription);
                writer.WriteLine("os: " + RuntimeInformation.OSDescription);
                writer.WriteLine("arch: " + RuntimeInformation.OSArchitecture);
                writer.WriteLine("support: " + supportDir);
                writer.WriteLine("assembly: " + typeof(Bootstrap).Assembly.Location);
                int warm = 0;
                for (int i = 0; i < 1000; i++)
                {
                    warm += i;
                }
                writer.WriteLine("jit: " + warm);
                writer.WriteLine("OK");
            }
            return 0;
        }
        catch (Exception e)
        {
            try
            {
                File.AppendAllText(Path.Combine(supportDir, "managed.log"), "FATAL " + e + Environment.NewLine);
            }
            catch
            {
            }
            return 1;
        }
    }
}