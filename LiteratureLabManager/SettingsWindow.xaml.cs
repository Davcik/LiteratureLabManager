using System.IO;
using System.Windows;
using System.Windows.Media;
using LiteratureLabManager.Models;
using Microsoft.Win32;

namespace LiteratureLabManager
{
    public partial class SettingsWindow : Window
    {
        public ManagerSettings Result { get; }
        public bool StartWithWindows { get; private set; }

        public SettingsWindow(ManagerSettings settings, bool startWithWindows)
        {
            InitializeComponent();
            Result = settings;
            LabFolderBox.Text = settings.LabFolder;
            OllamaBox.Text = settings.OllamaCommand;
            BackupFolderBox.Text = settings.BackupFolder;
            KeepBox.Text = settings.BackupsToKeep.ToString();
            StartLabBox.IsChecked = settings.StartLabOnLaunch;
            StartOllamaBox.IsChecked = settings.StartOllamaIfNeeded;
            AutoRestartBox.IsChecked = settings.AutoRestartOnFailure;
            TrayBox.IsChecked = settings.MinimizeToTray;
            AppWindowBox.IsChecked = settings.OpenInAppWindow;
            AutoStartBox.IsChecked = startWithWindows;
            UpdateLabHint();
        }

        private void LabFolderBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdateLabHint();

        private void UpdateLabHint()
        {
            if (LabFolderHint == null) return;
            string folder = LabFolderBox.Text.Trim();
            bool ok = LabConfig.IsLabFolder(folder);
            LabFolderHint.Text = folder.Length == 0 ? "Not set."
                : ok ? $"Literature Lab found. Address: {LabConfig.Load(folder).BaseUrl}"
                : "This folder does not contain Literature Lab (app\\main.py is missing).";
            LabFolderHint.Foreground = ok ? new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B)) : new SolidColorBrush(Color.FromRgb(0xC8, 0x42, 0x3B));
        }

        private void BrowseLab_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Choose the Literature Lab folder" };
            if (Directory.Exists(LabFolderBox.Text)) dialog.InitialDirectory = LabFolderBox.Text;
            if (dialog.ShowDialog(this) == true) LabFolderBox.Text = dialog.FolderName;
        }

        private void BrowseBackup_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Choose where backups are stored" };
            if (Directory.Exists(BackupFolderBox.Text)) dialog.InitialDirectory = BackupFolderBox.Text;
            if (dialog.ShowDialog(this) == true) BackupFolderBox.Text = dialog.FolderName;
        }

        private void BrowseOllama_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "Choose ollama.exe", Filter = "ollama.exe|ollama.exe|Programs (*.exe)|*.exe" };
            if (dialog.ShowDialog(this) == true) OllamaBox.Text = dialog.FileName;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            string folder = LabFolderBox.Text.Trim();
            if (folder.Length > 0 && !LabConfig.IsLabFolder(folder) &&
                MessageBox.Show(this, "This folder does not look like Literature Lab. Save it anyway?", "Settings",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            if (!int.TryParse(KeepBox.Text.Trim(), out int keep) || keep < 0)
            {
                MessageBox.Show(this, "\"Backups to keep\" must be a whole number of 0 or more.", "Settings",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Result.LabFolder = folder;
            Result.OllamaCommand = string.IsNullOrWhiteSpace(OllamaBox.Text) ? "ollama" : OllamaBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(BackupFolderBox.Text)) Result.BackupFolder = BackupFolderBox.Text.Trim();
            Result.BackupsToKeep = keep;
            Result.StartLabOnLaunch = StartLabBox.IsChecked == true;
            Result.StartOllamaIfNeeded = StartOllamaBox.IsChecked == true;
            Result.AutoRestartOnFailure = AutoRestartBox.IsChecked == true;
            Result.MinimizeToTray = TrayBox.IsChecked == true;
            Result.OpenInAppWindow = AppWindowBox.IsChecked == true;
            StartWithWindows = AutoStartBox.IsChecked == true;
            DialogResult = true;
        }
    }
}
