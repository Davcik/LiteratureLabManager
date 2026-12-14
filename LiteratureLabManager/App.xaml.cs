using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using LiteratureLabManager.Models;
using LiteratureLabManager.Services;
using LiteratureLabManager.ViewModels;

namespace LiteratureLabManager
{
    public partial class App : Application
    {
        private Mutex? _singleInstance;
        private LogSink? _log;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _singleInstance = new Mutex(true, @"Local\LiteratureLabManager.SingleInstance", out bool isFirst);
            if (!isFirst)
            {
                MessageBox.Show("Literature Lab Manager is already running. Look for its icon in the notification area of the taskbar.",
                    "Literature Lab Manager", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            _log = new LogSink(Path.Combine(ManagerSettings.AppDataFolder, "logs"));
            DispatcherUnhandledException += OnUnhandledException;

            var settings = ManagerSettings.Load();
            bool minimized = e.Args.Any(a => string.Equals(a, AutoStartService.MinimizedArgument, StringComparison.OrdinalIgnoreCase));

            var window = new MainWindow();
            var viewModel = new MainViewModel(settings, _log, window);
            window.Attach(viewModel);
            MainWindow = window;

            if (!(minimized && settings.MinimizeToTray)) window.Show();
            _ = viewModel.InitializeAsync();
        }

        private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            _log?.Error("Unexpected error: " + e.Exception);
            MessageBox.Show($"An unexpected error occurred:\n\n{e.Exception.Message}\n\nDetails are in the log.",
                "Literature Lab Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _singleInstance?.Dispose();
            base.OnExit(e);
        }
    }
}
