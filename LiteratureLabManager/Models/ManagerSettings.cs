using System;
using System.IO;
using System.Text.Json;

namespace LiteratureLabManager.Models
{
    /// <summary>Settings of the manager itself, stored in %LOCALAPPDATA%\LiteratureLabManager\settings.json.</summary>
    public sealed class ManagerSettings
    {
        /// <summary>Folder that contains Literature Lab (app\, requirements.txt, start.bat).</summary>
        public string LabFolder { get; set; } = "";

        /// <summary>Command or full path used to start Ollama when it is not already running.</summary>
        public string OllamaCommand { get; set; } = "ollama";

        /// <summary>Where backup archives are written.</summary>
        public string BackupFolder { get; set; } = DefaultBackupFolder();

        public bool StartLabOnLaunch { get; set; } = true;
        public bool StartOllamaIfNeeded { get; set; } = true;
        public bool AutoRestartOnFailure { get; set; } = true;
        public bool MinimizeToTray { get; set; } = true;
        public bool OpenInAppWindow { get; set; } = true;

        /// <summary>Backups to keep; older archives are deleted after a new backup. 0 keeps all of them.</summary>
        public int BackupsToKeep { get; set; } = 10;

        public static string AppDataFolder
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LiteratureLabManager");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string SettingsPath => Path.Combine(AppDataFolder, "settings.json");

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        public static ManagerSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                    return JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(SettingsPath)) ?? new ManagerSettings();
            }
            catch (Exception)
            {
                // A damaged settings file should not stop the manager; start from defaults.
            }
            return new ManagerSettings();
        }

        public void Save()
        {
            string tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, SettingsPath, overwrite: true);
        }

        public ManagerSettings Clone() =>
            JsonSerializer.Deserialize<ManagerSettings>(JsonSerializer.Serialize(this))!;

        private static string DefaultBackupFolder()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs)) docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(docs, "Literature Lab Backups");
        }
    }
}
