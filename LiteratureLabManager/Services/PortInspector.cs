using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LiteratureLabManager.Services
{
    /// <summary>Finds out whether a local TCP port is in use and, if so, which process listens on it.</summary>
    public static class PortInspector
    {
        public static bool IsListening(int port)
        {
            foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                if (ep.Port == port) return true;
            return false;
        }

        /// <summary>
        /// Process id of the program listening on the port, or null. Uses "netstat -ano" on Windows
        /// (the same approach as start.bat) and "ss -ltnp" elsewhere.
        /// </summary>
        public static async Task<int?> FindListeningProcessAsync(int port)
        {
            if (OperatingSystem.IsWindows())
            {
                var r = await ProcessRunner.RunAsync("netstat", new[] { "-ano", "-p", "TCP" }, timeout: TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                return ParseNetstat(r.Output, port);
            }
            else
            {
                var r = await ProcessRunner.RunAsync("ss", new[] { "-ltnpH", $"sport = :{port}" }, timeout: TimeSpan.FromSeconds(15)).ConfigureAwait(false);
                var m = Regex.Match(r.Output, @"pid=(\d+)");
                return m.Success ? int.Parse(m.Groups[1].Value) : null;
            }
        }

        /// <summary>Finds the PID listening on the port in the output of "netstat -ano" (Windows, any display language).</summary>
        public static int? ParseNetstat(string netstatOutput, int port)
        {
            foreach (string raw in netstatOutput.Split('\n'))
            {
                string[] parts = Regex.Split(raw.Trim(), @"\s+");
                // Proto  Local-Address  Foreign-Address  State  PID. The state word ("LISTENING") is translated on
                // some Windows display languages, so a listening socket is recognised by its foreign address instead.
                if (parts.Length >= 5 && parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase)
                    && parts[1].EndsWith(":" + port, StringComparison.Ordinal)
                    && (parts[2] == "0.0.0.0:0" || parts[2] == "[::]:0")
                    && int.TryParse(parts[^1], out int pid) && pid > 0)
                    return pid;
            }
            return null;
        }
    }
}
