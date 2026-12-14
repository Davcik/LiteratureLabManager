using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using LiteratureLabManager.Models;

namespace LiteratureLabManager.Services
{
    public sealed record BackupInfo(string Path, DateTime Created, long Bytes);

    /// <summary>
    /// Zip backups of the Literature Lab data folder (library.db, PDFs, wikis, page history, podcasts, trash)
    /// plus config.json. The downloaded voice model (data\tts) is left out because Literature Lab downloads it
    /// again when needed. The caller stops Literature Lab first so that library.db is not being written.
    /// </summary>
    public sealed class BackupService
    {
        public const string FilePrefix = "LiteratureLab-backup-";
        private const string ConfigEntry = "_manager/config.json";
        private static readonly string[] ExcludedTopFolders = { "tts" };

        private readonly LogSink _log;

        public BackupService(LogSink log) => _log = log;

        public Task<string> CreateBackupAsync(LabConfig cfg, string backupFolder, int keep) => Task.Run(() =>
        {
            string dataDir = cfg.DataDir;
            if (!Directory.Exists(dataDir)) throw new DirectoryNotFoundException($"Data folder not found: {dataDir}");
            Directory.CreateDirectory(backupFolder);

            string target = Path.Combine(backupFolder, $"{FilePrefix}{DateTime.Now:yyyy-MM-dd_HHmmss}.zip");
            string partial = target + ".partial";
            int files = 0;
            using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                foreach (string file in Directory.EnumerateFiles(dataDir, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(dataDir, file);
                    string top = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                    if (ExcludedTopFolders.Contains(top, StringComparer.OrdinalIgnoreCase)) continue;
                    // PDFs and MP3s are already compressed.
                    var level = file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
                        ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    zip.CreateEntryFromFile(file, rel.Replace('\\', '/'), level);
                    files++;
                }
                if (File.Exists(cfg.ConfigPath)) zip.CreateEntryFromFile(cfg.ConfigPath, ConfigEntry);
            }
            File.Move(partial, target);
            _log.Info($"Backup created: {target} ({files} files, {new FileInfo(target).Length / 1024 / 1024.0:N1} MB).");

            if (keep > 0)
            {
                foreach (var old in ListBackups(backupFolder).Skip(keep))
                {
                    try { File.Delete(old.Path); _log.Info($"Removed old backup {Path.GetFileName(old.Path)}."); }
                    catch (IOException ex) { _log.Warn($"Could not remove old backup {old.Path}: {ex.Message}"); }
                }
            }
            return target;
        });

        /// <summary>Backups in the folder, newest first.</summary>
        public static IReadOnlyList<BackupInfo> ListBackups(string backupFolder)
        {
            if (!Directory.Exists(backupFolder)) return Array.Empty<BackupInfo>();
            return Directory.EnumerateFiles(backupFolder, FilePrefix + "*.zip")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => new BackupInfo(f.FullName, f.LastWriteTime, f.Length))
                .ToList();
        }

        /// <summary>
        /// Restores a backup into the data folder. Nothing is deleted: the current data folder is renamed to
        /// "&lt;data&gt;.before-restore-&lt;time&gt;" first. config.json is not overwritten (it is in the archive
        /// under _manager\ for reference). Returns the folder that holds the previous data.
        /// </summary>
        public Task<string> RestoreAsync(LabConfig cfg, string archive) => Task.Run(() =>
        {
            using (var check = ZipFile.OpenRead(archive))
            {
                if (check.GetEntry("library.db") == null)
                    throw new InvalidDataException("This archive does not contain library.db at its top level; it is not a Literature Lab backup.");
            }

            string dataDir = Path.TrimEndingDirectorySeparator(cfg.DataDir);
            string previous = $"{dataDir}.before-restore-{DateTime.Now:yyyy-MM-dd_HHmmss}";
            if (Directory.Exists(dataDir))
            {
                Directory.Move(dataDir, previous);
                _log.Info($"Current data moved to {previous}.");
            }

            try
            {
                Directory.CreateDirectory(dataDir);
                using (var zip = ZipFile.OpenRead(archive))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (entry.FullName.StartsWith("_manager/", StringComparison.Ordinal) || entry.FullName.EndsWith("/")) continue;
                        string dest = Path.GetFullPath(Path.Combine(dataDir, entry.FullName));
                        if (!dest.StartsWith(Path.GetFullPath(dataDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Unsafe path in archive: {entry.FullName}");
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        entry.ExtractToFile(dest, overwrite: true);
                    }
                }
            }
            catch
            {
                // Put the previous data back so that a failed restore leaves things as they were.
                if (Directory.Exists(previous))
                {
                    if (Directory.Exists(dataDir)) Directory.Delete(dataDir, recursive: true);
                    Directory.Move(previous, dataDir);
                    _log.Warn("Restore failed; the previous data has been put back.");
                }
                throw;
            }

            // Keep the downloaded voice model, which backups leave out.
            string oldTts = Path.Combine(previous, "tts");
            string newTts = Path.Combine(dataDir, "tts");
            if (Directory.Exists(oldTts) && !Directory.Exists(newTts))
            {
                try { CopyDirectory(oldTts, newTts); }
                catch (IOException ex) { _log.Warn($"Voice model not copied ({ex.Message}); it will be downloaded again."); }
            }

            _log.Info($"Restored {Path.GetFileName(archive)} into {dataDir}.");
            return previous;
        });

        private static void CopyDirectory(string source, string target)
        {
            foreach (string dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
            Directory.CreateDirectory(target);
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)));
        }
    }
}
