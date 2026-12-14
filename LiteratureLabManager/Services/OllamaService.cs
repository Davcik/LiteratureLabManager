using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiteratureLabManager.Models;

namespace LiteratureLabManager.Services
{
    /// <summary>Checks the local Ollama server and starts it when it is not running.</summary>
    public sealed class OllamaService
    {
        private readonly HttpClient _http;
        private readonly LogSink _log;

        public OllamaService(HttpClient http, LogSink log)
        {
            _http = http;
            _log = log;
        }

        public async Task<OllamaStatus> GetStatusAsync(string ollamaUrl, CancellationToken ct = default)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                using var response = await _http.GetAsync($"{ollamaUrl}/api/tags", cts.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                var names = new List<string>();
                if (doc.RootElement.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
                    foreach (var m in models.EnumerateArray())
                        if (m.TryGetProperty("name", out var n) && n.GetString() is string s) names.Add(s);
                return new OllamaStatus { Reachable = true, Models = names };
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                return new OllamaStatus { Reachable = false, Error = ex.Message };
            }
        }

        /// <summary>Starts "ollama serve" if Ollama does not answer, then waits up to 20 seconds for it.</summary>
        public async Task<bool> EnsureRunningAsync(string ollamaUrl, string command, CancellationToken ct = default)
        {
            if ((await GetStatusAsync(ollamaUrl, ct).ConfigureAwait(false)).Reachable) return true;

            string exe = ResolveCommand(command);
            _log.Info($"Ollama is not answering at {ollamaUrl}; starting \"{exe} serve\".");
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                psi.ArgumentList.Add("serve");
                Process.Start(psi);
            }
            catch (Win32Exception ex)
            {
                _log.Error($"Could not start Ollama ({ex.Message}). Install it from https://ollama.com or set its path in Settings.");
                return false;
            }

            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if ((await GetStatusAsync(ollamaUrl, ct).ConfigureAwait(false)).Reachable)
                {
                    _log.Info("Ollama is running.");
                    return true;
                }
            }
            _log.Error("Ollama was started but did not answer within 20 seconds.");
            return false;
        }

        /// <summary>"ollama" on PATH, or the default per-user install location of the Windows installer.</summary>
        private static string ResolveCommand(string command)
        {
            if (!string.Equals(command, "ollama", StringComparison.OrdinalIgnoreCase) || !OperatingSystem.IsWindows())
                return command;
            string candidate = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Ollama", "ollama.exe");
            return File.Exists(candidate) ? candidate : command;
        }
    }
}
