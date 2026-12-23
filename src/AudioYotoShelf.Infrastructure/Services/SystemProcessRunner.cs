using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>The real <see cref="IProcessRunner"/>: starts an operating-system process.</summary>
public sealed class SystemProcessRunner(ILogger<SystemProcessRunner> logger, TimeProvider clock) : IProcessRunner
{
    // A killed process stuck in uninterruptible I/O may never exit; the caller's error matters more than reaping it.
    private static readonly TimeSpan ExitWaitAfterKill = TimeSpan.FromSeconds(5);

    public async Task<ProcessResult> RunAsync(
        string fileName, string arguments, bool captureStandardError, TimeSpan timeout, CancellationToken ct,
        Action<string>? onStandardOutputLine = null)
    {
        // Started before the process, so the limit covers all of it; a hung ffmpeg held a transfer for good (#184).
        using var deadline = new CancellationTokenSource(timeout, clock);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();

        try
        {
            // Both pipes are drained even when unused: a child that fills a pipe nobody reads blocks forever.
            var stdout = onStandardOutputLine is null
                ? process.StandardOutput.ReadToEndAsync(run.Token)
                : ReadLinesAsync(process.StandardOutput, onStandardOutputLine, run.Token);
            var stderr = process.StandardError.ReadToEndAsync(run.Token);
            await process.WaitForExitAsync(run.Token);
            var standardOutput = await stdout;
            var standardError = await stderr;

            return new ProcessResult(process.ExitCode, captureStandardError ? standardError : "", standardOutput);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            await StopAsync(process, fileName);
            logger.LogWarning("{FileName} ran longer than {Timeout} and was killed", fileName, timeout);
            throw new TimeoutException($"{fileName} did not finish within {DurationText.Describe(timeout)} and was stopped.");
        }
        catch
        {
            // Left running, ffmpeg keeps writing output after the caller has deleted what it saw.
            await StopAsync(process, fileName);
            throw;
        }
    }

    private static async Task<string> ReadLinesAsync(StreamReader reader, Action<string> onLine, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
            onLine(line);
        return "";
    }

    private async Task StopAsync(Process process, string fileName)
    {
        // Failures here are logged, not thrown: the exception that ended the run is the one the caller needs.
        try
        {
            if (process.HasExited) return;
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to kill {FileName} after its run was abandoned", fileName);
        }

        try
        {
            using var timeout = new CancellationTokenSource(ExitWaitAfterKill);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{FileName} did not exit after it was killed", fileName);
        }
    }
}
