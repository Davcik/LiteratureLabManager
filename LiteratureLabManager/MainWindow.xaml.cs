using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using LiteratureLabManager.Models;
using LiteratureLabManager.Services;
using LiteratureLabManager.ViewModels;
using Forms = System.Windows.Forms;

namespace LiteratureLabManager
{
    /// <summary>
    /// Main window. It also owns the notification-area icon and provides the dialogs the view model asks for.
    /// </summary>
    public partial class MainWindow : Window, IUserInteraction
    {
        private MainViewModel? _vm;
        private Forms.NotifyIcon? _tray;
        private Forms.ToolStripMenuItem? _trayStart;
        private Forms.ToolStripMenuItem? _trayStop;
        private Forms.ToolStripMenuItem? _trayOpen;
        private LabWindow? _labWindow;
        private bool _exiting;
        private bool _toldAboutTray;

        public MainWindow()
        {
            InitializeComponent();
            ((INotifyCollectionChanged)LogList.Items).CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Add && LogList.Items.Count > 0)
                    LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
            };
        }

        public void Attach(MainViewModel vm)
        {
            _vm = vm;
            DataContext = vm;
            CreateTrayIcon();
            vm.StateChanged += UpdateTray;
        }

        // ------------------------------------------------------------------ tray icon

        private void CreateTrayIcon()
        {
            var menu = new Forms.ContextMenuStrip();
            _trayOpen = new Forms.ToolStripMenuItem("Open Literature Lab", null, (_, _) => Execute(_vm?.OpenCommand));
            menu.Items.Add(_trayOpen);
            menu.Items.Add("Show manager", null, (_, _) => ShowManager());
            menu.Items.Add(new Forms.ToolStripSeparator());
            _trayStart = new Forms.ToolStripMenuItem("Start", null, (_, _) => Execute(_vm?.StartCommand));
            _trayStop = new Forms.ToolStripMenuItem("Stop", null, (_, _) => Execute(_vm?.StopCommand));
            menu.Items.Add(_trayStart);
            menu.Items.Add(_trayStop);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, async (_, _) => await ExitAsync());
            menu.Opening += (_, _) => UpdateTray();

            string? exe = Environment.ProcessPath;
            _tray = new Forms.NotifyIcon
            {
                Icon = exe != null ? System.Drawing.Icon.ExtractAssociatedIcon(exe) : System.Drawing.SystemIcons.Application,
                Text = "Literature Lab Manager",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _tray.DoubleClick += (_, _) => ShowManager();
        }

        private void UpdateTray()
        {
            if (_tray == null || _vm == null) return;
            string text = "Literature Lab: " + _vm.LabStateText;
            _tray.Text = text.Length > 63 ? text[..63] : text;
            if (_trayStart != null) _trayStart.Enabled = _vm.StartCommand.CanExecute(null);
            if (_trayStop != null) _trayStop.Enabled = _vm.StopCommand.CanExecute(null);
            if (_trayOpen != null) _trayOpen.Enabled = _vm.OpenCommand.CanExecute(null);
        }

        private static void Execute(System.Windows.Input.ICommand? command)
        {
            if (command != null && command.CanExecute(null)) command.Execute(null);
        }

        private void ShowManager()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        // ------------------------------------------------------------------ closing and exit

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_exiting)
            {
                base.OnClosing(e);
                return;
            }
            e.Cancel = true;
            if (_vm?.Settings.MinimizeToTray == true)
            {
                Hide();
                if (!_toldAboutTray)
                {
                    Notify("Still running", "Literature Lab Manager keeps running here. Right-click the icon to exit.");
                    _toldAboutTray = true;
                }
            }
            else
            {
                _ = ExitAsync();
            }
        }

        private async System.Threading.Tasks.Task ExitAsync()
        {
            if (_vm != null && !await _vm.PrepareExitAsync()) return;
            _exiting = true;
            _labWindow?.Close();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
            Application.Current.Shutdown();
        }

        // ------------------------------------------------------------------ IUserInteraction

        private Window? DialogOwner => IsVisible ? this : null;

        public bool Confirm(string title, string message) =>
            ShowMessage(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        public void ShowInfo(string title, string message) =>
            ShowMessage(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

        public void ShowError(string title, string message) =>
            ShowMessage(message, title, MessageBoxButton.OK, MessageBoxImage.Error);

        private MessageBoxResult ShowMessage(string message, string title, MessageBoxButton buttons, MessageBoxImage image) =>
            DialogOwner != null
                ? MessageBox.Show(DialogOwner, message, title, buttons, image)
                : MessageBox.Show(message, title, buttons, image);

        public string? PickBackupArchive(string initialFolder)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a Literature Lab backup",
                Filter = "Literature Lab backups (*.zip)|*.zip",
                InitialDirectory = System.IO.Directory.Exists(initialFolder) ? initialFolder : "",
            };
            var owner = DialogOwner;
            bool? ok = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
            return ok == true ? dialog.FileName : null;
        }

        public ManagerSettings? EditSettings(ManagerSettings current)
        {
            var window = new SettingsWindow(current.Clone(), AutoStartService.IsEnabled());
            if (DialogOwner != null) window.Owner = DialogOwner;
            else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (window.ShowDialog() != true) return null;
            try { AutoStartService.SetEnabled(window.StartWithWindows); }
            catch (Exception ex) { ShowError("Settings", "Could not change the Windows start-up setting: " + ex.Message); }
            return window.Result;
        }

        public void ShowLabWindow(string url)
        {
            if (_labWindow == null)
            {
                _labWindow = new LabWindow(url);
                _labWindow.Closed += (_, _) => _labWindow = null;
                _labWindow.Show();
            }
            else
            {
                if (_labWindow.WindowState == WindowState.Minimized) _labWindow.WindowState = WindowState.Normal;
                _labWindow.Activate();
            }
        }

        public void Notify(string title, string message, bool isError = false) =>
            _tray?.ShowBalloonTip(4000, title, message, isError ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Info);
    }
}
