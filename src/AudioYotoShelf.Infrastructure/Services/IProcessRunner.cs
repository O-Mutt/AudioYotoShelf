namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>
/// Exit code of a finished process, its standard error when the caller asked for it, and its
/// standard output.
/// </summary>
public sealed record ProcessResult(int ExitCode, string StandardError, string StandardOutput = "");

/// <summary>
/// Starts an external program and waits for it to exit. Exists so code that shells out (ffmpeg) can be
/// tested against a fake instead of a real binary.
/// </summary>
public interface IProcessRunner
{
    /// <summary>
    /// Runs <paramref name="fileName"/> with <paramref name="arguments"/> and waits for it to exit.
    /// Throws if the program cannot be started (for example, it is not installed).
    /// When <paramref name="captureStandardError"/> is false, <see cref="ProcessResult.StandardError"/> is empty.
    /// With <paramref name="onStandardOutputLine"/>, each line of standard output goes to it as it arrives, on a
    /// pool thread, and <see cref="ProcessResult.StandardOutput"/> is empty. It must not throw.
    /// </summary>
    /// <exception cref="TimeoutException">The process ran longer than <paramref name="timeout"/>; it was killed.</exception>
    Task<ProcessResult> RunAsync(
        string fileName, string arguments, bool captureStandardError, TimeSpan timeout, CancellationToken ct,
        Action<string>? onStandardOutputLine = null);
}
