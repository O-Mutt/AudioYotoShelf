namespace AudioYotoShelf.Core.DTOs.Yoto;

/// <summary>How long to wait for Yoto to transcode one upload, and who hears about each status poll.</summary>
/// <param name="Timeout">Polling gives up after about this long.</param>
/// <param name="Polled">
/// Told after every poll Yoto answered without a result, whether or not its percentage moved. Yoto
/// often reports no percentage at all, so a caller that waited for one heard nothing for the whole
/// transcode, and the watchdog failed transcodes that were still going (#233).
/// </param>
public sealed record YotoTranscodeWait(TimeSpan Timeout, IProgress<YotoTranscodePoll>? Polled = null);

/// <summary>One status poll Yoto answered while it was still transcoding.</summary>
/// <param name="Waited">Time spent waiting so far, counted in poll intervals.</param>
/// <param name="Timeout">The time the wait gives up after.</param>
/// <param name="Phase">Yoto's own stage, when it gave one.</param>
/// <param name="Percent">Yoto's 0-100 percentage, when it gave one.</param>
public readonly record struct YotoTranscodePoll(TimeSpan Waited, TimeSpan Timeout, string? Phase, int? Percent);

/// <summary>Yoto accepted an upload but did not finish transcoding it within the wait's timeout.</summary>
public sealed class YotoTranscodeTimeoutException(string uploadId, TimeSpan waited)
    : TimeoutException($"Yoto did not finish transcoding upload {uploadId} within {waited.TotalMinutes:F0} min")
{
    public string UploadId { get; } = uploadId;

    /// <summary>How long it was waited for, which is the wait's timeout rounded up to whole polls.</summary>
    public TimeSpan Waited { get; } = waited;
}
