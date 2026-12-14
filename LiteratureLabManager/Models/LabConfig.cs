using System;
using System.IO;
using System.Text.Json;

namespace LiteratureLabManager.Models
{
    /// <summary>
    /// The settings of the Literature Lab installation itself, read from its config.json
    /// (or config.example.json before the first start), with the same defaults as app/config.py.
    /// The manager only reads this file; it never changes it.
    /// </summary>
    public sealed class LabConfig
    {
        public string LabFolder { get; }
        public int Port { get; private set; } = 8765;
        public string OllamaUrl { get; private set; } = "http://localhost:11434";
        public string Model { get; private set; } = "gemma4:26b";
        public string EmbedModel { get; private set; } = "embeddinggemma";
        public string DataDirSetting { get; private set; } = "data";

        public string BaseUrl => $"http://localhost:{Port}";
        public string ConfigPath => Path.Combine(LabFolder, "config.json");
        public string ExampleConfigPath => Path.Combine(LabFolder, "config.example.json");

        /// <summary>Absolute data folder; relative paths are relative to the Literature Lab folder, as in app/config.py.</summary>
        public string DataDir => Path.IsPathRooted(DataDirSetting)
            ? DataDirSetting
            : Path.GetFullPath(Path.Combine(LabFolder, DataDirSetting));

        public string DatabasePath => Path.Combine(DataDir, "library.db");

        private LabConfig(string labFolder) => LabFolder = labFolder;

        public static LabConfig Load(string labFolder)
        {
            var cfg = new LabConfig(labFolder);
            string? path = File.Exists(cfg.ConfigPath) ? cfg.ConfigPath
                : File.Exists(cfg.ExampleConfigPath) ? cfg.ExampleConfigPath : null;
            if (path == null) return cfg;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                if (root.TryGetProperty("port", out var p) && p.TryGetInt32(out int port)) cfg.Port = port;
                cfg.OllamaUrl = ReadString(root, "ollama_url", cfg.OllamaUrl).TrimEnd('/');
                cfg.Model = ReadString(root, "model", cfg.Model);
                cfg.EmbedModel = ReadString(root, "embed_model", cfg.EmbedModel);
                cfg.DataDirSetting = ReadString(root, "data_dir", cfg.DataDirSetting);
            }
            catch (Exception)
            {
                // Literature Lab itself falls back to its defaults when config.json cannot be read; do the same.
            }
            return cfg;
        }

        /// <summary>True when the folder looks like a Literature Lab checkout.</summary>
        public static bool IsLabFolder(string? folder) =>
            !string.IsNullOrWhiteSpace(folder)
            && File.Exists(Path.Combine(folder, "app", "main.py"))
            && File.Exists(Path.Combine(folder, "requirements.txt"));

        private static string ReadString(JsonElement root, string name, string fallback) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString()!
                : fallback;
    }
}
