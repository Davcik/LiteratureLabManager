using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiteratureLabManager.Models;

namespace LiteratureLabManager.Services
{
    /// <summary>Collects the status of Literature Lab, Ollama, both models and the SQLite library.</summary>
    public sealed class HealthCheckService
    {
        private readonly LiteratureLabService _lab;
        private readonly OllamaService _ollama;

        public HealthCheckService(LiteratureLabService lab, OllamaService ollama)
        {
            _lab = lab;
            _ollama = ollama;
        }

        public async Task<ApplicationStatus> CheckAsync(ManagerSettings settings, CancellationToken ct = default)
        {
            if (!LabConfig.IsLabFolder(settings.LabFolder))
            {
                return new ApplicationStatus
                {
                    LabState = _lab.State,
                    Components = new[]
                    {
                        new ComponentStatus("Literature Lab", HealthLevel.Error, "Folder not set; choose it in Settings"),
                    },
                };
            }

            var cfg = LabConfig.Load(settings.LabFolder);
            var reportTask = _lab.GetReportAsync(cfg, ct);
            var ollamaTask = _ollama.GetStatusAsync(cfg.OllamaUrl, ct);
            await Task.WhenAll(reportTask, ollamaTask).ConfigureAwait(false);
            var report = reportTask.Result;
            var ollama = ollamaTask.Result;
            _lab.Observe(report);

            var rows = new List<ComponentStatus>
            {
                LabRow(_lab.State, report, cfg),
                ollama.Reachable
                    ? new ComponentStatus("Ollama", HealthLevel.Ok, $"Connected ({cfg.OllamaUrl})")
                    : new ComponentStatus("Ollama", HealthLevel.Error, $"Not reachable at {cfg.OllamaUrl}"),
                ModelRow("Chat model", cfg.Model, ollama),
                ModelRow("Embedding model", cfg.EmbedModel, ollama),
                DatabaseRow(cfg.DatabasePath, report != null),
            };

            return new ApplicationStatus { LabState = _lab.State, Lab = report, Ollama = ollama, Components = rows };
        }

        private static ComponentStatus LabRow(LabState state, LabStatusReport? report, LabConfig cfg) => state switch
        {
            LabState.Running => new("Literature Lab", HealthLevel.Ok, $"Running at {cfg.BaseUrl}"),
            LabState.RunningExternally => new("Literature Lab", HealthLevel.Ok, $"Running at {cfg.BaseUrl} (started outside the manager)"),
            LabState.Preparing => new("Literature Lab", HealthLevel.Warning, "Preparing Python environment..."),
            LabState.Starting => new("Literature Lab", HealthLevel.Warning, "Starting..."),
            LabState.Stopping => new("Literature Lab", HealthLevel.Warning, "Stopping..."),
            LabState.Failed => new("Literature Lab", HealthLevel.Error, "Failed; see the log"),
            _ => report != null
                ? new("Literature Lab", HealthLevel.Ok, $"Running at {cfg.BaseUrl}")
                : new("Literature Lab", HealthLevel.Unknown, "Stopped"),
        };

        private static ComponentStatus ModelRow(string label, string model, OllamaStatus ollama)
        {
            if (!ollama.Reachable) return new(label, HealthLevel.Unknown, $"{model} (Ollama not reachable)");
            return ollama.HasModel(model)
                ? new(label, HealthLevel.Ok, $"{model} available")
                : new(label, HealthLevel.Error, $"{model} missing; run: ollama pull {model}");
        }

        /// <summary>
        /// Checks the file without opening it (no SQLite library is needed and no lock is taken):
        /// it must exist and start with the SQLite header.
        /// </summary>
        private static ComponentStatus DatabaseRow(string path, bool labAnswers)
        {
            if (!File.Exists(path))
                return new("SQLite library", labAnswers ? HealthLevel.Error : HealthLevel.Unknown,
                    labAnswers ? $"Not found: {path}" : "Created on first start");
            try
            {
                var header = new byte[16];
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Read(header, 0, header.Length) < header.Length)
                        return new("SQLite library", HealthLevel.Error, "File is too short to be a database");
                }
                if (Encoding.ASCII.GetString(header, 0, 15) != "SQLite format 3")
                    return new("SQLite library", HealthLevel.Error, "File is not a SQLite database");
                long kb = new FileInfo(path).Length / 1024;
                return new("SQLite library", HealthLevel.Ok,
                    labAnswers ? $"Connected ({kb:N0} KB)" : $"Present ({kb:N0} KB); opened when Literature Lab runs");
            }
            catch (IOException ex)
            {
                return new("SQLite library", HealthLevel.Warning, ex.Message);
            }
        }
    }
}
