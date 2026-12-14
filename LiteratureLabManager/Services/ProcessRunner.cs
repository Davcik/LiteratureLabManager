using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LiteratureLabManager.Services
{
    public sealed record ProcessResult(int ExitCode, string Output)
    {
        public bool Succeeded => ExitCode == 0;
    }

    /// <summary>Runs short helper commands (python -m venv, pip, git, netstat) without a console window.</summary>
    public static class ProcessRunner
    {
        public static async Task<ProcessResult> RunAsync(
            string fileName,
            IEnumerable<string> arguments,
            string? workingDirectory = null,
            Action<string>? onLine = null,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in arguments) psi.ArgumentList.Add(a);
            if (workingDirectory != null) psi.WorkingDirectory = workingDirectory;
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["PIP_DISABLE_PIP_VERSION_CHECK"] = "1";

            var output = new StringBuilder();
            using var process = new Process { StartInfo = psi };
            DataReceivedEventHandler handler = (_, e) =>
            {
                if (e.Data == null) return;
                lock (output) output.AppendLine(e.Data);
                onLine?.Invoke(e.Data);
            };
            process.OutputDataReceived += handler;
            process.ErrorDataReceived += handler;

            try
            {
                process.Start();
            }
            catch (Win32Exception ex)
            {
                // The program is not installed or not on PATH.
                return new ProcessResult(-1, ex.Message);
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(30));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                lock (output) output.AppendLine(cancellationToken.IsCancellationRequested ? "Cancelled." : "Timed out.");
                return new ProcessResult(-2, output.ToString());
            }

            string text;
            lock (output) text = output.ToString();
            return new ProcessResult(process.ExitCode, text);
        }
    }
}
