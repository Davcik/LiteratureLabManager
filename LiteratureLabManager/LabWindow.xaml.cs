using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using LiteratureLabManager.Models;
using Microsoft.Web.WebView2.Core;

namespace LiteratureLabManager
{
    /// <summary>
    /// Literature Lab in its own window (Microsoft Edge WebView2). PDFs opened from the app ("Open PDF at page")
    /// appear in WebView2's built-in PDF viewer; exports and podcast downloads go to the Downloads folder.
    /// </summary>
    public partial class LabWindow : Window
    {
        private readonly string _url;

        public LabWindow(string url)
        {
            _url = url;
            InitializeComponent();
            Loaded += async (_, _) => await InitializeAsync();
        }

        private async System.Threading.Tasks.Task InitializeAsync()
        {
            try
            {
                // Keep the browser profile (cookies, local storage, zoom) with the manager's data, not next to the .exe.
                string profile = Path.Combine(ManagerSettings.AppDataFolder, "WebView2");
                var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                await Web.EnsureCoreWebView2Async(environment);

                var core = Web.CoreWebView2;
                core.DocumentTitleChanged += (_, _) =>
                    Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Literature Lab" : core.DocumentTitle;
                core.NavigationCompleted += (_, e) =>
                {
                    Loading.Visibility = Visibility.Collapsed;
                    // Only a refused connection means the backend is down; cancelled navigations and downloads also report !IsSuccess.
                    if (!e.IsSuccess && e.WebErrorStatus == CoreWebView2WebErrorStatus.CannotConnect)
                        MessageBox.Show(this, "Literature Lab did not answer. Check that it is running in the manager, then press F5 here to reload.",
                            "Literature Lab", MessageBoxButton.OK, MessageBoxImage.Warning);
                };
                // Links to other websites (DOIs, publisher pages) open in the default browser.
                core.NewWindowRequested += (_, e) =>
                {
                    if (!IsLocal(e.Uri))
                    {
                        e.Handled = true;
                        OpenExternally(e.Uri);
                    }
                };
                core.NavigationStarting += (_, e) =>
                {
                    if (!IsLocal(e.Uri))
                    {
                        e.Cancel = true;
                        OpenExternally(e.Uri);
                    }
                };

                core.Navigate(_url);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                MessageBox.Show(this,
                    "The Microsoft Edge WebView2 Runtime is not installed, so Literature Lab will open in your web browser instead. " +
                    "You can install the runtime from Microsoft's website, or turn off \"Open Literature Lab in its own window\" in Settings.",
                    "Literature Lab", MessageBoxButton.OK, MessageBoxImage.Information);
                OpenExternally(_url);
                Close();
            }
        }

        private bool IsLocal(string uri)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var target)) return true;
            if (target.Scheme is "about" or "blob" or "data") return true;
            var home = new Uri(_url);
            return target.IsLoopback && target.Port == home.Port;
        }

        private static void OpenExternally(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception) { /* nothing sensible to do */ }
        }
    }
}
