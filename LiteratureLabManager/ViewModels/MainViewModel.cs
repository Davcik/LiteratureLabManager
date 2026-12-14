using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LiteratureLabManager.Models;
using LiteratureLabManager.Services;

namespace LiteratureLabManager.ViewModels
{
    public sealed class MainViewModel : ObservableObject
    {
        private const int MaxLogLines = 1000;
        private const int MaxRestartsPerWindow = 3;
        private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);

        private readonly IUserInteraction _ui;
        private readonly LogSink _log;
        private readonly LiteratureLabService _lab;
        private readonly HealthCheckService _health;
        private readonly BackupService _backup;
        private readonly UpdateService _updates;
        private readonly DispatcherTimer _timer;
        private readonly List<DateTime> _restarts = new();
        private readonly Dispatcher _dispatcher;

        private ManagerSettings _settings;
        private bool _refreshing;
        private bool _busy;
        private string _busyText = "";
        private string _labStateText = "Checking...";
        private string _activityText = "";
        private string _backupText = "";
        private string _updateText = "";
        private LabState _labState = LabState.Stopped;
        private LabStatusReport? _lastReport;

        public MainViewModel(ManagerSettings settings, LogSink log, IUserInteraction ui)
        {
            _settings = settings;
            _log = log;
            _ui = ui;
            _dispatcher = Application.Current.Dispatcher;

            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var ollama = new OllamaService(http, log);
            _lab = new LiteratureLabService(http, log, ollama);
            _health = new HealthCheckService(_lab, ollama);
            _backup = new BackupService(log);
            _updates = new UpdateService(log);

            _log.LineWritten += line => _dispatcher.InvokeAsync(() =>
            {
                LogLines.Add(line);
                while (LogLines.Count > MaxLogLines) LogLines.RemoveAt(0);
            });
            _lab.StateChanged += state => _dispatcher.InvokeAsync(() => ApplyState(state));
            _lab.UnexpectedExit += code => _dispatcher.InvokeAsync(async () => await OnUnexpectedExitAsync(code));

            StartCommand = new AsyncCommand(StartAsync, () => !IsBusy && !IsLabUp && _labState != LabState.Preparing && _labState != LabState.Starting);
            StopCommand = new AsyncCommand(() => StopAsync(askIfBusy: true), () => !IsBusy && (IsLabUp || _labState == LabState.Failed));
            RestartCommand = new AsyncCommand(RestartAsync, () => !IsBusy && IsLabUp);
            OpenCommand = new RelayCommand(OpenLab, () => IsLabUp);
            OpenInBrowserCommand = new RelayCommand(() => OpenUrl(CurrentConfig()?.BaseUrl), () => IsLabUp);
            BackupCommand = new AsyncCommand(BackupAsync, () => !IsBusy && HasLabFolder);
            RestoreCommand = new AsyncCommand(RestoreAsync, () => !IsBusy && HasLabFolder);
            OpenLogsCommand = new RelayCommand(() => OpenPath(_log.LogFolder));
            OpenDataFolderCommand = new RelayCommand(() => OpenPath(CurrentConfig()?.DataDir), () => HasLabFolder);
            OpenBackupFolderCommand = new RelayCommand(() => { Directory.CreateDirectory(_settings.BackupFolder); OpenPath(_settings.BackupFolder); });
            CheckUpdatesCommand = new AsyncCommand(CheckUpdatesAsync, () => !IsBusy && HasLabFolder);
            SettingsCommand = new RelayCommand(EditSettings, () => !IsBusy);
            ClearLogCommand = new RelayCommand(() => LogLines.Clear());

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _timer.Tick += async (_, _) => await RefreshAsync();
            UpdateBackupText();
        }

        // ------------------------------------------------------------------ bindable state

        public ObservableCollection<ComponentStatus> Components { get; } = new();
        public ObservableCollection<string> LogLines { get; } = new();

        public ICommand StartCommand { get; }
        public ICommand StopCommand { get; }
        public ICommand RestartCommand { get; }
        public ICommand OpenCommand { get; }
        public ICommand OpenInBrowserCommand { get; }
        public ICommand BackupCommand { get; }
        public ICommand RestoreCommand { get; }
        public ICommand OpenLogsCommand { get; }
        public ICommand OpenDataFolderCommand { get; }
        public ICommand OpenBackupFolderCommand { get; }
        public ICommand CheckUpdatesCommand { get; }
        public ICommand SettingsCommand { get; }
        public ICommand ClearLogCommand { get; }

        public string LabStateText { get => _labStateText; private set => SetProperty(ref _labStateText, value); }
        public string ActivityText { get => _activityText; private set => SetProperty(ref _activityText, value); }
        public string BackupText { get => _backupText; private set => SetProperty(ref _backupText, value); }
        public string UpdateText { get => _updateText; private set => SetProperty(ref _updateText, value); }
        public string BusyText { get => _busyText; private set => SetProperty(ref _busyText, value); }

        public bool IsBusy
        {
            get => _busy;
            private set
            {
                if (SetProperty(ref _busy, value)) CommandManager.InvalidateRequerySuggested();
            }
        }

        public LabState LabState => _labState;
        public bool IsLabUp => _labState is LabState.Running or LabState.RunningExternally;
        public bool HasLabFolder => LabConfig.IsLabFolder(_settings.LabFolder);
        public ManagerSettings Settings => _settings;

        // ------------------------------------------------------------------ lifecycle

        public async Task InitializeAsync()
        {
            _log.Info($"Literature Lab Manager {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)} started.");
            if (!HasLabFolder)
            {
                string? found = AutoDetectLabFolder();
                if (found != null)
                {
                    _settings.LabFolder = found;
                    _settings.Save();
                    _log.Info($"Found Literature Lab in {found}.");
                }
                else
                {
                    _ui.ShowInfo("Welcome",
                        "Please choose the folder that contains Literature Lab (the folder with start.bat, requirements.txt and the app folder).");
                    EditSettings();
                }
            }

            await RefreshAsync();
            _timer.Start();
            if (_settings.StartLabOnLaunch && HasLabFolder && !IsLabUp) await StartAsync();
        }

        /// <summary>Called when the user exits. Stops the backend if the manager started it.</summary>
        public async Task<bool> PrepareExitAsync()
        {
            _timer.Stop();
            if (!_lab.OwnsProcess) return true;
            if (_lastReport?.IsBusy == true &&
                !_ui.Confirm("Exit", BusyMessage(_lastReport) + "\n\nExit and stop Literature Lab anyway?"))
            {
                _timer.Start();
                return false;
            }
            await RunBusy("Stopping Literature Lab...", () => _lab.StopAsync(_settings));
            return true;
        }

        // ------------------------------------------------------------------ commands

        private async Task StartAsync()
        {
            if (!HasLabFolder)
            {
                EditSettings();
                if (!HasLabFolder) return;
            }
            bool ok = await RunBusy("Starting Literature Lab...", () => _lab.StartAsync(_settings));
            if (!ok) _ui.Notify("Literature Lab", "Could not start Literature Lab; see the log.", isError: true);
            await RefreshAsync();
        }

        private async Task<bool> StopAsync(bool askIfBusy)
        {
            var cfg = CurrentConfig();
            var report = cfg != null ? await _lab.GetReportAsync(cfg) : null;
            if (askIfBusy && report?.IsBusy == true &&
                !_ui.Confirm("Stop Literature Lab", BusyMessage(report) + "\n\nStop anyway?"))
                return false;
            bool ok = await RunBusy("Stopping Literature Lab...", () => _lab.StopAsync(_settings));
            await RefreshAsync();
            return ok;
        }

        private async Task RestartAsync()
        {
            if (await StopAsync(askIfBusy: true)) await StartAsync();
        }

        private void OpenLab()
        {
            var cfg = CurrentConfig();
            if (cfg == null) return;
            if (_settings.OpenInAppWindow) _ui.ShowLabWindow(cfg.BaseUrl);
            else OpenUrl(cfg.BaseUrl);
        }

        private async Task BackupAsync()
        {
            var cfg = CurrentConfig();
            if (cfg == null) return;
            if (!Directory.Exists(cfg.DataDir))
            {
                _ui.ShowInfo("Backup", "There is no data to back up yet.");
                return;
            }

            bool wasUp = IsLabUp;
            if (wasUp && !_ui.Confirm("Backup",
                    "Literature Lab will be stopped while the backup is written, so that the library database is not " +
                    "changed half-way, and started again afterwards. Continue?"))
                return;
            if (wasUp && !await StopAsync(askIfBusy: true)) return;

            try
            {
                string zip = await RunBusy("Writing backup...", () => _backup.CreateBackupAsync(cfg, _settings.BackupFolder, _settings.BackupsToKeep));
                _ui.Notify("Backup created", Path.GetFileName(zip));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Error("Backup failed: " + ex.Message);
                _ui.ShowError("Backup failed", ex.Message);
            }
            finally
            {
                UpdateBackupText();
                if (wasUp) await StartAsync();
            }
        }

        private async Task RestoreAsync()
        {
            var cfg = CurrentConfig();
            if (cfg == null) return;
            string? archive = _ui.PickBackupArchive(_settings.BackupFolder);
            if (archive == null) return;

            if (!_ui.Confirm("Restore backup",
                    $"Restore {Path.GetFileName(archive)}?\n\n" +
                    $"Literature Lab will be stopped. Your current data folder will be renamed to " +
                    $"\"{Path.GetFileName(cfg.DataDir)}.before-restore-<date>\" (nothing is deleted), and the backup " +
                    "will be unpacked in its place. config.json is left unchanged."))
                return;

            bool wasUp = IsLabUp;
            if (wasUp && !await StopAsync(askIfBusy: true)) return;
            try
            {
                string previous = await RunBusy("Restoring backup...", () => _backup.RestoreAsync(cfg, archive));
                _ui.ShowInfo("Backup restored", $"The backup has been restored.\n\nYour previous data is kept in:\n{previous}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _log.Error("Restore failed: " + ex.Message);
                _ui.ShowError("Restore failed", ex.Message);
            }
            finally
            {
                if (wasUp || _settings.StartLabOnLaunch) await StartAsync();
            }
        }

        private async Task CheckUpdatesAsync()
        {
            var result = await RunBusy("Checking for updates...", () => _updates.CheckAsync(_settings.LabFolder));
            UpdateText = result.Message;
            _log.Info(result.Message);
            if (!result.CanCheck || result.Behind == 0) return;

            string question = result.Message + "\n\nUpdate now? Literature Lab will be stopped, updated with " +
                              "\"git pull --ff-only\" and started again; new Python packages are installed automatically.";
            if (result.HasLocalChanges)
                question += "\n\nBecause some program files were changed locally, the update may be refused; nothing is overwritten.";
            if (!_ui.Confirm("Update Literature Lab", question)) return;

            bool wasUp = IsLabUp;
            if (wasUp && !await StopAsync(askIfBusy: true)) return;
            bool ok = await RunBusy("Updating...", () => _updates.ApplyAsync(_settings.LabFolder));
            UpdateText = ok ? "Updated just now." : "Update failed; see the log.";
            if (wasUp) await StartAsync();
        }

        private void EditSettings()
        {
            var edited = _ui.EditSettings(_settings);
            if (edited == null) return;
            bool folderChanged = !string.Equals(edited.LabFolder, _settings.LabFolder, StringComparison.OrdinalIgnoreCase);
            _settings = edited;
            _settings.Save();
            _log.Info("Settings saved.");
            UpdateBackupText();
            if (folderChanged && IsLabUp)
                _ui.ShowInfo("Settings", "The Literature Lab folder has changed. Restart Literature Lab to use the new folder.");
            CommandManager.InvalidateRequerySuggested();
            _ = RefreshAsync();
        }

        // ------------------------------------------------------------------ monitoring

        public async Task RefreshAsync()
        {
            if (_refreshing) return;
            _refreshing = true;
            try
            {
                var status = await _health.CheckAsync(_settings);
                _lastReport = status.Lab;
                ApplyState(_lab.State);

                Components.Clear();
                foreach (var c in status.Components) Components.Add(c);
                ActivityText = DescribeActivity(status.Lab);
            }
            catch (Exception ex)
            {
                _log.Error("Status check failed: " + ex.Message);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private async Task OnUnexpectedExitAsync(int exitCode)
        {
            if (!_settings.AutoRestartOnFailure)
            {
                _ui.Notify("Literature Lab stopped", $"Literature Lab stopped unexpectedly (exit code {exitCode}).", isError: true);
                return;
            }
            _restarts.RemoveAll(t => DateTime.Now - t > RestartWindow);
            if (_restarts.Count >= MaxRestartsPerWindow)
            {
                _log.Error($"Literature Lab failed {MaxRestartsPerWindow} times within {RestartWindow.TotalMinutes:N0} minutes; not restarting it again automatically.");
                _ui.Notify("Literature Lab keeps stopping", "Automatic restarts have been paused; see the log.", isError: true);
                return;
            }
            _restarts.Add(DateTime.Now);
            _log.Warn("Restarting Literature Lab automatically...");
            _ui.Notify("Literature Lab stopped", "Restarting it automatically.");
            await Task.Delay(2000);
            await StartAsync();
        }

        private void ApplyState(LabState state)
        {
            _labState = state;
            LabStateText = state switch
            {
                LabState.Running => "Running",
                LabState.RunningExternally => "Running (started outside the manager)",
                LabState.Preparing => "Preparing...",
                LabState.Starting => "Starting...",
                LabState.Stopping => "Stopping...",
                LabState.Failed => "Failed",
                _ => "Stopped",
            };
            OnPropertyChanged(nameof(LabState));
            OnPropertyChanged(nameof(IsLabUp));
            StateChanged?.Invoke();
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>Lets the window react to state changes (tray icon text).</summary>
        public event Action? StateChanged;

        // ------------------------------------------------------------------ helpers

        private async Task<T> RunBusy<T>(string text, Func<Task<T>> action)
        {
            IsBusy = true;
            BusyText = text;
            try { return await action(); }
            finally
            {
                IsBusy = false;
                BusyText = "";
            }
        }

        private LabConfig? CurrentConfig() => HasLabFolder ? LabConfig.Load(_settings.LabFolder) : null;

        private static string DescribeActivity(LabStatusReport? r)
        {
            if (r == null) return "";
            if (!r.IsBusy) return "Idle: no papers waiting.";
            var parts = new List<string>();
            if (r.WikiQueue > 0) parts.Add($"{r.WikiQueue} paper{(r.WikiQueue == 1 ? "" : "s")} for the wiki");
            if (r.MetadataQueue > 0) parts.Add($"{r.MetadataQueue} metadata lookup{(r.MetadataQueue == 1 ? "" : "s")}");
            if (r.IndexQueue > 0) parts.Add($"{r.IndexQueue} paper{(r.IndexQueue == 1 ? "" : "s")} to index");
            string text = "Working: " + string.Join(", ", parts) + ".";
            if (!string.IsNullOrEmpty(r.CurrentPaper))
                text += $"\nNow: {r.CurrentPaper}{(string.IsNullOrEmpty(r.CurrentStep) ? "" : $" ({r.CurrentStep})")}";
            return text;
        }

        private static string BusyMessage(LabStatusReport r) =>
            "Literature Lab is still working in the background (" +
            $"{r.WikiQueue + r.MetadataQueue + r.IndexQueue} item(s) waiting" +
            (string.IsNullOrEmpty(r.CurrentPaper) ? "" : $", currently \"{r.CurrentPaper}\"") + "). " +
            "Stopping interrupts it; interrupted papers are processed again from the start the next time Literature Lab starts.";

        private void UpdateBackupText()
        {
            var last = BackupService.ListBackups(_settings.BackupFolder).FirstOrDefault();
            BackupText = last == null ? "No backups yet." : $"Last backup: {last.Created:g} ({last.Bytes / 1024.0 / 1024.0:N1} MB)";
        }

        private void OpenUrl(string? url)
        {
            if (string.IsNullOrEmpty(url)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { _log.Error($"Could not open {url}: {ex.Message}"); }
        }

        private void OpenPath(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!Directory.Exists(path) && !File.Exists(path))
            {
                _ui.ShowInfo("Not found", $"{path} does not exist yet.");
                return;
            }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { _log.Error($"Could not open {path}: {ex.Message}"); }
        }

        /// <summary>Looks for a Literature Lab checkout in the usual places.</summary>
        private static string? AutoDetectLabFolder()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var bases = new List<string> { home, docs, desktop,
                Path.Combine(docs, "GitHub"), Path.Combine(home, "source", "repos"), Path.Combine(home, "GitHub") };

            // Also the folders above the manager itself (e.g. both repositories side by side).
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent) bases.Add(dir.FullName);

            foreach (string b in bases.Where(Directory.Exists))
                foreach (string name in new[] { "literature_lab", "literature-lab", "academic_paper_tracker" })
                {
                    string candidate = Path.Combine(b, name);
                    if (LabConfig.IsLabFolder(candidate)) return candidate;
                }
            return null;
        }
    }
}
