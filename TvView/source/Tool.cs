using System;
using System.Diagnostics;

namespace TvView
{
    // Starts small helper programs without the game's own library folders, which would disturb them.
    internal static class Tool
    {
        public static string Quote(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        public static Process Start(string program, string arguments, bool withInput = false)
        {
            ProcessStartInfo info = new(program, arguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = withInput,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            info.EnvironmentVariables.Remove("LD_LIBRARY_PATH");
            info.EnvironmentVariables.Remove("LD_PRELOAD");
            return Process.Start(info);
        }

        public static void End(Process process)
        {
            if (process == null)
            {
                return;
            }

            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (Exception)
            {
                // It has ended by itself.
            }
        }
    }
}
