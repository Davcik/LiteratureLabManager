using System;
using Microsoft.Win32;

namespace LiteratureLabManager.Services
{
    /// <summary>Starts the manager when the user signs in to Windows (HKCU\...\Run; no administrator rights needed).</summary>
    public static class AutoStartService
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "LiteratureLabManager";
        public const string MinimizedArgument = "--minimized";

        public static bool IsEnabled()
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }

        public static void SetEnabled(bool enabled)
        {
            if (!OperatingSystem.IsWindows()) return;
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unknown.");
                key.SetValue(ValueName, $"\"{exe}\" {MinimizedArgument}");
            }
            else if (key.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName);
            }
        }
    }
}
