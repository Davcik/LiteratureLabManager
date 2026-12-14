using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace LiteratureLabManager.Services
{
    public sealed record UpdateCheck(bool CanCheck, int Behind, bool HasLocalChanges, string Message);

    /// <summary>
    /// Updates of Literature Lab when its folder is a git clone: compares with the upstream branch
    /// (your fork on GitHub) and fast-forwards. Local edits are never overwritten.
    /// </summary>
    public sealed class UpdateService
    {
        private readonly LogSink _log;

        public UpdateService(LogSink log) => _log = log;

        public async Task<UpdateCheck> CheckAsync(string labFolder)
        {
            if (!Directory.Exists(Path.Combine(labFolder, ".git")))
                return new UpdateCheck(false, 0, false, "The Literature Lab folder is not a git clone, so updates cannot be checked.");

            var fetch = await Git(labFolder, "fetch", "--quiet");
            if (!fetch.Succeeded)
                return new UpdateCheck(false, 0, false, fetch.ExitCode == -1
                    ? "Git is not installed or not on PATH."
                    : $"Could not contact the remote repository: {fetch.Output.Trim()}");

            var count = await Git(labFolder, "rev-list", "--count", "HEAD..@{u}");
            if (!count.Succeeded)
                return new UpdateCheck(false, 0, false, "The current branch has no upstream branch to compare with.");
            int behind = int.TryParse(count.Output.Trim(), out int n) ? n : 0;

            // Tracked files changed locally (config.json, data\ and .venv\ are ignored by git and do not count).
            var status = await Git(labFolder, "status", "--porcelain", "--untracked-files=no");
            bool dirty = status.Output.Split('\n').Any(l => l.Trim().Length > 0);

            string msg = behind == 0 ? "Literature Lab is up to date."
                : $"{behind} new commit{(behind == 1 ? "" : "s")} available.";
            if (dirty) msg += " Some program files were changed locally.";
            return new UpdateCheck(true, behind, dirty, msg);
        }

        /// <summary>git pull --ff-only. Packages are reinstalled at the next start if requirements.txt changed.</summary>
        public async Task<bool> ApplyAsync(string labFolder)
        {
            var pull = await Git(labFolder, "pull", "--ff-only");
            if (pull.Succeeded)
            {
                _log.Info("Literature Lab updated: " + pull.Output.Trim());
                return true;
            }
            _log.Error("Update failed (local changes or diverged history?): " + pull.Output.Trim());
            return false;
        }

        private Task<ProcessResult> Git(string folder, params string[] args) =>
            ProcessRunner.RunAsync("git", args, folder, timeout: TimeSpan.FromMinutes(2));
    }
}
