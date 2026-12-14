using System;
using System.IO;

namespace LiteratureLabManager.Services
{
    /// <summary>
    /// Thread-safe log: every line goes to a daily file in %LOCALAPPDATA%\LiteratureLabManager\logs
    /// and is raised as an event for the log panel. Lines from the Python backend are prefixed "lab".
    /// </summary>
    public sealed class LogSink
    {
        private readonly object _gate = new();
        public string LogFolder { get; }

        public event Action<string>? LineWritten;

        public LogSink(string logFolder)
        {
            LogFolder = logFolder;
            Directory.CreateDirectory(LogFolder);
        }

        public string CurrentLogFile => Path.Combine(LogFolder, $"manager-{DateTime.Now:yyyy-MM-dd}.log");

        public void Info(string message) => Write("info", message);
        public void Warn(string message) => Write("warn", message);
        public void Error(string message) => Write("error", message);
        public void Lab(string message) => Write("lab", message);

        private void Write(string kind, string message)
        {
            string line = $"{DateTime.Now:HH:mm:ss} [{kind}] {message}";
            lock (_gate)
            {
                try { File.AppendAllText(CurrentLogFile, line + Environment.NewLine); }
                catch (IOException) { /* the panel still shows the line */ }
            }
            LineWritten?.Invoke(line);
        }
    }
}
