namespace AudioYotoShelf.Core.Configuration;

/// <summary>
/// Bounds on the slow steps of a transfer, so a stalled download, a hung ffmpeg or a job that
/// stopped reporting ends as Failed instead of holding a Hangfire worker for good (#184).
/// Bound from the "Transfer" configuration section; values are TimeSpans such as "00:02:00".
/// </summary>
public class TransferTimeouts
{
    public const string SectionName = "Transfer";

    /// <summary>An Audiobookshelf download that receives no bytes for this long fails.</summary>
    public TimeSpan DownloadIdleTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The least time any ffmpeg or ffprobe run gets, however short its audio.</summary>
    public TimeSpan FfmpegTimeoutFloor { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Time an ffmpeg run that copies the audio gets per hour of audio it reads, when that is more than
    /// the floor. A copy takes seconds per hour of audio; this is a hang bound.
    /// </summary>
    public TimeSpan FfmpegTimeoutPerAudioHour { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Time an ffmpeg run that re-encodes gets per hour of audio, when that is more than the floor.
    /// Audio .m4a can't hold, such as E-AC-3, is re-encoded to AAC (#234), which runs at tens of times
    /// real time on a small server rather than the thousands a copy does; this is a hang bound.
    /// </summary>
    public TimeSpan FfmpegReencodeTimeoutPerAudioHour { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>An active transfer or card send with no progress for this long is marked Failed.</summary>
    public TimeSpan StalledAfter { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The least time between two writes of a run's last-progress time. Progress arrives many times
    /// a second during an upload, and each write is a database round trip.
    /// </summary>
    public TimeSpan ProgressWriteInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The time ffmpeg gets for <paramref name="audioSeconds"/> of audio: the per-hour allowance for a copy,
    /// or for a re-encode when <paramref name="reencode"/>, at least the floor.
    /// </summary>
    public TimeSpan FfmpegTimeoutFor(double audioSeconds, bool reencode = false)
    {
        var perHour = reencode ? FfmpegReencodeTimeoutPerAudioHour : FfmpegTimeoutPerAudioHour;
        var scaled = double.IsFinite(audioSeconds) && audioSeconds > 0
            ? perHour * (audioSeconds / 3600)
            : TimeSpan.Zero;
        return scaled > FfmpegTimeoutFloor ? scaled : FfmpegTimeoutFloor;
    }

    /// <summary>
    /// Fails startup on values that would switch a guard off or fail every transfer: a zero timeout
    /// fails every download, and a stall limit no longer than the write interval fails healthy runs.
    /// </summary>
    public void Validate()
    {
        var problems = new List<string>();
        void Positive(string name, TimeSpan value)
        {
            if (value <= TimeSpan.Zero)
                problems.Add($"Transfer:{name} must be greater than zero (got {value}).");
        }

        Positive(nameof(DownloadIdleTimeout), DownloadIdleTimeout);
        Positive(nameof(FfmpegTimeoutFloor), FfmpegTimeoutFloor);
        Positive(nameof(FfmpegTimeoutPerAudioHour), FfmpegTimeoutPerAudioHour);
        Positive(nameof(FfmpegReencodeTimeoutPerAudioHour), FfmpegReencodeTimeoutPerAudioHour);
        Positive(nameof(StalledAfter), StalledAfter);
        Positive(nameof(ProgressWriteInterval), ProgressWriteInterval);
        if (StalledAfter <= ProgressWriteInterval)
            problems.Add($"Transfer:{nameof(StalledAfter)} ({StalledAfter}) must be longer than " +
                         $"Transfer:{nameof(ProgressWriteInterval)} ({ProgressWriteInterval}).");

        if (problems.Count > 0)
            throw new InvalidOperationException("Invalid transfer timeouts: " + string.Join(" ", problems));
    }
}
