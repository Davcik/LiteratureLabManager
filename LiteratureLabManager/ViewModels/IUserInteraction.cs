using LiteratureLabManager.Models;

namespace LiteratureLabManager.ViewModels
{
    /// <summary>What the view model needs from the window: dialogs, pickers and notifications.</summary>
    public interface IUserInteraction
    {
        bool Confirm(string title, string message);
        void ShowInfo(string title, string message);
        void ShowError(string title, string message);

        /// <summary>Lets the user choose a backup archive; null when cancelled.</summary>
        string? PickBackupArchive(string initialFolder);

        /// <summary>Shows the settings dialog on a copy; returns the edited copy, or null when cancelled.</summary>
        ManagerSettings? EditSettings(ManagerSettings current);

        /// <summary>Opens (or brings forward) the embedded Literature Lab window.</summary>
        void ShowLabWindow(string url);

        /// <summary>Short notification from the tray icon.</summary>
        void Notify(string title, string message, bool isError = false);
    }
}
