# Literature Lab Manager

Literature Lab Manager is a free Windows desktop companion for Literature Lab, an open-source research assistant that reads academic PDFs with a language model running locally and organises them into a linked, citable wiki. The manager starts the application and its local AI models with a single click. It monitors their health, restarts them after a failure, and makes and restores backups of the research library. Literature Lab itself runs on the researcher's own computer, so papers, notes and the database stay there, while Ollama provides the local models.

Download: https://doi.org/10.5281/zenodo.25248176


<img width="919" height="705" alt="image" src="https://github.com/user-attachments/assets/5683acc3-2697-4704-9933-84a9c61e54ae" />

<img width="1261" height="844" alt="image" src="https://github.com/user-attachments/assets/fc3526e9-ac52-4ecb-8f3f-95a8c40a8484" />

<img width="1261" height="842" alt="image" src="https://github.com/user-attachments/assets/60966e22-45b7-496f-a59c-d84a8f0946e8" />



A Windows desktop application (C#, WPF, .NET 10) that runs and develops on [Literature Lab](https://github.com/Davcik/literature_lab) by [Dries Faems](https://github.com/DriesFaems). It does not replace or modify Literature Lab: the Python/FastAPI backend, the Ollama models and the SQLite library remain exactly as they are, and the manager acts as their controller and UI.

## What it does

- **Start, Stop, Restart, Open.** Start performs the same preparation as `start.bat` (Python environment, packages, `config.json`, Ollama) but without a console window, then launches `uvicorn app.main:app`. Packages are reinstalled only when `requirements.txt` has changed. Literature Lab opens in its own window (Microsoft Edge WebView2) or, if preferred, in the default browser.
- **System status.** Every few seconds, the manager checks Literature Lab (`/api/status`), Ollama, the chat model and the embedding model named in `config.json`, and the SQLite library file. It also shows what the background worker is doing (papers waiting for the wiki, metadata lookups, indexing, and the paper currently being processed).
- **Safe stopping.** Stopping ends the backend in the same way as `start.bat` does, so the manager warns when papers are still being processed; interrupted papers are processed again from the start at the next launch.
- **Instances started elsewhere.** If Literature Lab was started with `start.bat`, the manager recognises it and can stop it.
- **Automatic recovery.** If the backend stops unexpectedly, it is restarted (at most three times in ten minutes).
- **Notification area.** Closing the window keeps the manager running beside the clock; the icon's menu offers Open, Start, Stop and Exit. Exiting stops a backend that the manager started.
- **Start with Windows** (optional), in the notification area.
- **Backup and restore.** A backup is a zip of the data folder (library database, PDFs, wikis and page history, notes, podcasts, trash) plus `config.json`; the downloadable voice model is omitted. Literature Lab is stopped while the backup is written and restarted afterwards. Restoring never deletes anything: the current data folder is renamed to `data.before-restore-<date>` first.

## Requirements

- Windows 10 or 11
- Visual Studio 2026 with the **.NET desktop development** workload (includes the .NET 10 SDK)
- A Literature Lab folder with Python 3.10+ and Ollama installed, as described in its README
- Microsoft Edge WebView2 Runtime (already present on Windows 11); without it, Literature Lab opens in the browser instead

## Building and running

1. Open `LiteratureLabManager.sln` in Visual Studio. The WebView2 package is restored automatically.
2. Press **F5** to run, or choose **Build > Publish** to create a stand-alone folder.
3. On first start, the manager looks for Literature Lab in the usual places (for example `Documents\GitHub\literature_lab`); if it is not found, choose the folder in Settings.

From a command prompt: `dotnet run --project LiteratureLabManager`.

## Where things are stored

| What | Where |
|---|---|
| Manager settings | `%LOCALAPPDATA%\LiteratureLabManager\settings.json` |
| Logs (manager and backend output) | `%LOCALAPPDATA%\LiteratureLabManager\logs\` |
| Embedded browser profile | `%LOCALAPPDATA%\LiteratureLabManager\WebView2\` |
| Backups (default) | `Documents\Literature Lab Backups\` |
| Start with Windows | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` |

Literature Lab's own files (`config.json`, `data\`, `.venv\`) stay in its folder. The manager reads `config.json` but never changes it, and adds only one marker file, `.venv\manager-requirements.sha256`.

## Project structure

```text
LiteratureLabManager/
├── App.xaml(.cs)              start-up, single instance, error handling
├── MainWindow.xaml(.cs)       main window, notification-area icon, dialogs
├── LabWindow.xaml(.cs)        Literature Lab in WebView2
├── SettingsWindow.xaml(.cs)
├── Models/                    ApplicationStatus, LabConfig, ManagerSettings
├── Services/                  LiteratureLabService, OllamaService, HealthCheckService,
│                              BackupService, UpdateService, AutoStartService,
│                              PortInspector, ProcessRunner, LogSink
└── ViewModels/                MainViewModel and command helpers
```

## Licence

LiteratureLabManager is MIT-licensed (©Nebojsa Davcik). This manager is a separate program that starts it as a process and communicates with it over its local HTTP API.
