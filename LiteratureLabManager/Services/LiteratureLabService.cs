using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiteratureLabManager.Models;

namespace LiteratureLabManager.Services
{
    /// <summary>
    /// Starts, stops and watches the Literature Lab backend (uvicorn app.main:app). It does what start.bat
    /// does — Python environment, packages, config.json, Ollama — but without a console window, and it
    /// keeps hold of the process so that it can be stopped, restarted and monitored.
    /// </summary>
    public sealed class LiteratureLabService
    {
        private readonly HttpClient _http;
        private readonly LogSink _log;
        private readonly OllamaService _ollama;
        private readonly SemaphoreSlim _operation = new(1, 1);
        private readonly Queue<string> _recentOutput = new();

        private Process? _process;
        private volatile bool _stopRequested;
        private LabState _state = LabState.Stopped;

        public event Action<LabState>? StateChanged;

        /// <summary>Raised when a backend that was running stops without being asked to (argument: exit code).</summary>
        public event Action<int>? UnexpectedExit;

        public LiteratureLabService(HttpClient http, LogSink log, OllamaService ollama)
        {
            _http = http;
            _log = log;
            _ollama = ollama;
        }

        public LabState State => _state;

        /// <summary>True when the manager started the backend and it is still running.</summary>
        public bool OwnsProcess
        {
            get
            {
                var p = _process;
                try { return p != null && !p.HasExited; }
                catch (InvalidOperationException) { return false; }
            }
        }

        public bool IsOperationInProgress => _operation.CurrentCount == 0;

        public static string PythonExe(string labFolder) => OperatingSystem.IsWindows()
            ? Path.Combine(labFolder, ".venv", "Scripts", "python.exe")
            : Path.Combine(labFolder, ".venv", "bin", "python");

        // ------------------------------------------------------------------ status

        /// <summary>Reads /api/status; null when Literature Lab does not answer.</summary>
        public async Task<LabStatusReport?> GetReportAsync(LabConfig cfg, CancellationToken ct = default)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                // /api/status itself waits up to 3 s for Ollama, so allow a little longer.
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                using var response = await _http.GetAsync($"{cfg.BaseUrl}/api/status", cts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                var r = doc.RootElement;
                string? paper = null, step = null;
                if (r.TryGetProperty("wiki_current", out var cur) && cur.ValueKind == JsonValueKind.Object)
                {
                    paper = Str(cur, "title");
                    step = Str(cur, "step");
                }
                return new LabStatusReport
                {
                    OllamaReachable = Bool(r, "ollama"),
                    Model = Str(r, "model") ?? cfg.Model,
                    ModelAvailable = Bool(r, "model_available"),
                    MetadataQueue = Int(r, "metadata_queue"),
                    WikiQueue = Int(r, "wiki_queue"),
                    IndexQueue = Int(r, "index_queue"),
                    IndexStep = Str(r, "index_step"),
                    CurrentPaper = paper,
                    CurrentStep = step,
                    DataDir = Str(r, "data_dir") ?? cfg.DataDir,
                };
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Keeps the state in line with reality when no start/stop is in progress: notices a Literature Lab
        /// that was started elsewhere (for example with start.bat) and one that has gone away.
        /// </summary>
        public void Observe(LabStatusReport? report)
        {
            if (IsOperationInProgress || OwnsProcess) return;
            if (report != null && _state is LabState.Stopped or LabState.Failed)
                SetState(LabState.RunningExternally);
            else if (report == null && _state is LabState.RunningExternally or LabState.Running)
                SetState(LabState.Stopped);
        }

        // ------------------------------------------------------------------ start

        public async Task<bool> StartAsync(ManagerSettings settings, CancellationToken ct = default)
        {
            await _operation.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!LabConfig.IsLabFolder(settings.LabFolder))
                {
                    _log.Error("The Literature Lab folder is not set or does not contain app\\main.py. Choose it in Settings.");
                    SetState(LabState.Failed);
                    return false;
                }
                if (OwnsProcess) return true;

                var cfg = LabConfig.Load(settings.LabFolder);
                if (await GetReportAsync(cfg, ct).ConfigureAwait(false) != null)
                {
                    _log.Info($"Literature Lab is already running at {cfg.BaseUrl} (started outside the manager).");
                    SetState(LabState.RunningExternally);
                    return true;
                }
                if (PortInspector.IsListening(cfg.Port))
                {
                    int? pid = await PortInspector.FindListeningProcessAsync(cfg.Port).ConfigureAwait(false);
                    _log.Error($"Port {cfg.Port} is used by another program{(pid is int p ? $" (process {p}: {ProcessName(p)})" : "")}. " +
                               "Close it or change \"port\" in Literature Lab's config.json.");
                    SetState(LabState.Failed);
                    return false;
                }

                SetState(LabState.Preparing);
                if (settings.StartOllamaIfNeeded &&
                    !await _ollama.EnsureRunningAsync(cfg.OllamaUrl, settings.OllamaCommand, ct).ConfigureAwait(false))
                    _log.Warn("Continuing without Ollama: the library opens, but papers cannot be read and questions cannot be answered.");

                if (!await EnsureEnvironmentAsync(settings.LabFolder, ct).ConfigureAwait(false))
                {
                    SetState(LabState.Failed);
                    return false;
                }

                cfg = LabConfig.Load(settings.LabFolder); // config.json may have just been created
                SetState(LabState.Starting);
                var process = Launch(settings.LabFolder, cfg.Port);
                if (process == null)
                {
                    SetState(LabState.Failed);
                    return false;
                }

                var deadline = DateTime.UtcNow.AddSeconds(90);
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    if (process.HasExited)
                    {
                        _log.Error($"Literature Lab stopped during start-up (exit code {process.ExitCode}). Last output:\n{RecentOutput()}");
                        SetState(LabState.Failed);
                        return false;
                    }
                    if (await GetReportAsync(cfg, ct).ConfigureAwait(false) != null)
                    {
                        _log.Info($"Literature Lab is running at {cfg.BaseUrl}.");
                        SetState(LabState.Running);
                        return true;
                    }
                }
                _log.Error("Literature Lab did not answer within 90 seconds; stopping it.");
                KillOwned();
                SetState(LabState.Failed);
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Error("Could not start Literature Lab: " + ex.Message);
                KillOwned();
                SetState(LabState.Failed);
                return false;
            }
            finally
            {
                _operation.Release();
            }
        }

        private Process? Launch(string labFolder, int port)
        {
            var psi = new ProcessStartInfo(PythonExe(labFolder))
            {
                WorkingDirectory = labFolder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { "-m", "uvicorn", "app.main:app", "--host", "127.0.0.1", "--port", port.ToString() })
                psi.ArgumentList.Add(a);
            psi.Environment["PYTHONUNBUFFERED"] = "1";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            DataReceivedEventHandler onData = (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data) || IsRoutineStatusRequest(e.Data)) return;
                lock (_recentOutput)
                {
                    _recentOutput.Enqueue(e.Data);
                    while (_recentOutput.Count > 40) _recentOutput.Dequeue();
                }
                _log.Lab(e.Data);
            };
            process.OutputDataReceived += onData;
            process.ErrorDataReceived += onData;
            process.Exited += (_, _) => OnExited(process);

            lock (_recentOutput) _recentOutput.Clear();
            _stopRequested = false;
            try
            {
                process.Start();
            }
            catch (Win32Exception ex)
            {
                _log.Error($"Could not start Python ({ex.Message}).");
                process.Dispose();
                return null;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;
            _log.Info($"Started Literature Lab (process {process.Id}).");
            return process;
        }

        private void OnExited(Process process)
        {
            if (_stopRequested || !ReferenceEquals(process, _process)) return;
            int code;
            try { code = process.ExitCode; } catch (InvalidOperationException) { code = -1; }
            bool wasRunning = _state == LabState.Running;
            _log.Error($"Literature Lab stopped unexpectedly (exit code {code}).");
            SetState(LabState.Failed);
            if (wasRunning) UnexpectedExit?.Invoke(code);
        }

        // ------------------------------------------------------------------ Python environment

        /// <summary>
        /// Creates .venv, config.json and installs the packages when needed. Unlike start.bat, pip only runs
        /// when requirements.txt has changed since the last successful installation.
        /// </summary>
        private async Task<bool> EnsureEnvironmentAsync(string labFolder, CancellationToken ct)
        {
            string python = PythonExe(labFolder);
            if (!File.Exists(python))
            {
                _log.Info("First start: creating a Python environment (.venv). This takes a minute...");
                if (OperatingSystem.IsWindows())
                {
                    var r = await ProcessRunner.RunAsync("py", new[] { "-3", "-m", "venv", ".venv" }, labFolder, _log.Info, cancellationToken: ct).ConfigureAwait(false);
                    if (!r.Succeeded || !File.Exists(python))
                        await ProcessRunner.RunAsync("python", new[] { "-m", "venv", ".venv" }, labFolder, _log.Info, cancellationToken: ct).ConfigureAwait(false);
                }
                else
                {
                    await ProcessRunner.RunAsync("python3", new[] { "-m", "venv", ".venv" }, labFolder, _log.Info, cancellationToken: ct).ConfigureAwait(false);
                }
                if (!File.Exists(python))
                {
                    _log.Error("Could not create the Python environment. Install Python 3.10 or newer from https://www.python.org/downloads/ " +
                               "and tick \"Add python.exe to PATH\".");
                    return false;
                }
                await ProcessRunner.RunAsync(python, new[] { "-m", "pip", "install", "-q", "--upgrade", "pip" }, labFolder, _log.Info, cancellationToken: ct).ConfigureAwait(false);
            }

            string config = Path.Combine(labFolder, "config.json");
            string example = Path.Combine(labFolder, "config.example.json");
            if (!File.Exists(config) && File.Exists(example))
            {
                File.Copy(example, config);
                _log.Info("Created config.json from config.example.json.");
            }

            string requirements = Path.Combine(labFolder, "requirements.txt");
            string marker = Path.Combine(labFolder, ".venv", "manager-requirements.sha256");
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(requirements)));
            if (File.Exists(marker) && File.ReadAllText(marker).Trim() == hash) return true;

            _log.Info("Installing or updating Python packages (requirements.txt)...");
            var install = await ProcessRunner.RunAsync(python, new[] { "-m", "pip", "install", "-q", "-r", "requirements.txt" },
                labFolder, _log.Info, cancellationToken: ct).ConfigureAwait(false);
            if (!install.Succeeded)
            {
                _log.Error("Package installation failed; see the lines above.");
                return false;
            }

            // Voice engine for podcasts: optional, installed the same way as in start.bat.
            var probe = await ProcessRunner.RunAsync(python, new[] { "-c", "import kokoro_onnx" }, labFolder, cancellationToken: ct).ConfigureAwait(false);
            if (!probe.Succeeded)
            {
                var kokoro = await ProcessRunner.RunAsync(python,
                    new[] { "-m", "pip", "install", "-q", "--ignore-requires-python", "--no-deps", "kokoro-onnx==0.6.1" },
                    labFolder, _log.Info, cancellationToken: ct).ConfigureAwait(false);
                if (!kokoro.Succeeded) _log.Warn("The podcast voice engine (kokoro-onnx) could not be installed; everything else works.");
            }

            File.WriteAllText(marker, hash);
            _log.Info("Python packages are up to date.");
            return true;
        }

        // ------------------------------------------------------------------ stop

        public async Task<bool> StopAsync(ManagerSettings settings, CancellationToken ct = default)
        {
            await _operation.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var cfg = LabConfig.IsLabFolder(settings.LabFolder) ? LabConfig.Load(settings.LabFolder) : null;
                SetState(LabState.Stopping);
                _stopRequested = true;

                if (OwnsProcess)
                {
                    KillOwned();
                }
                else if (cfg != null && await GetReportAsync(cfg, ct).ConfigureAwait(false) != null)
                {
                    // Started elsewhere (e.g. start.bat): stop whatever answers as Literature Lab on its port.
                    int? pid = await PortInspector.FindListeningProcessAsync(cfg.Port).ConfigureAwait(false);
                    if (pid is int p)
                    {
                        try
                        {
                            using var external = Process.GetProcessById(p);
                            external.Kill(entireProcessTree: true);
                            _log.Info($"Stopped the Literature Lab started outside the manager (process {p}).");
                        }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
                        {
                            _log.Error($"Could not stop process {p}: {ex.Message}");
                        }
                    }
                    else
                    {
                        _log.Warn("Literature Lab answers, but the process listening on its port could not be identified.");
                    }
                }

                if (cfg != null)
                {
                    for (int i = 0; i < 20 && PortInspector.IsListening(cfg.Port); i++)
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    if (PortInspector.IsListening(cfg.Port))
                    {
                        _log.Error($"Port {cfg.Port} is still in use after stopping.");
                        SetState(LabState.Failed);
                        return false;
                    }
                }

                _process?.Dispose();
                _process = null;
                SetState(LabState.Stopped);
                _log.Info("Literature Lab is stopped.");
                return true;
            }
            finally
            {
                _stopRequested = false;
                _operation.Release();
            }
        }

        public async Task<bool> RestartAsync(ManagerSettings settings, CancellationToken ct = default)
        {
            return await StopAsync(settings, ct).ConfigureAwait(false)
                && await StartAsync(settings, ct).ConfigureAwait(false);
        }

        private void KillOwned()
        {
            var p = _process;
            if (p == null) return;
            _stopRequested = true;
            try
            {
                // On Windows the .venv python.exe is a launcher; the tree kill also stops the real interpreter.
                p.Kill(entireProcessTree: true);
                p.WaitForExit(15000);
            }
            catch (InvalidOperationException) { /* already exited */ }
            catch (Win32Exception ex) { _log.Error($"Could not stop Literature Lab: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// True for uvicorn's access-log line of a successful /api/status request, which the manager itself
        /// makes every few seconds. Failed status requests (any code other than 200) are still logged.
        /// </summary>
        public static bool IsRoutineStatusRequest(string line) => RoutineStatusLine.IsMatch(line);

        private static readonly System.Text.RegularExpressions.Regex RoutineStatusLine = new(
            @"""GET /api/status HTTP/[\d.]+"" 200\b", System.Text.RegularExpressions.RegexOptions.Compiled);

        private void SetState(LabState state)
        {
            if (_state == state) return;
            _state = state;
            StateChanged?.Invoke(state);
        }

        private string RecentOutput()
        {
            lock (_recentOutput) return string.Join(Environment.NewLine, _recentOutput);
        }

        private static string ProcessName(int pid)
        {
            try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
            catch (Exception) { return "unknown"; }
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool Bool(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        private static int Int(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0;
    }
}
