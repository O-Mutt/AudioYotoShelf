namespace AudioYotoShelf.Core.Interfaces;

/// <summary>
/// One step of an ffmpeg run's real progress: the output time advanced. <paramref name="Fraction"/> is how far
/// it got, 0 to 1, or null when the length of the output isn't known. <paramref name="Reencoding"/> is true
/// when the run decodes and encodes the audio instead of copying it.
/// </summary>
public readonly record struct FfmpegProgress(double? Fraction, bool Reencoding);

/// <summary>
/// Extracts individual chapter audio segments from a single audiobook file
/// using FFmpeg. Required for books stored as a single M4B/MP3 with chapter markers.
/// </summary>
public interface IChapterExtractor
{
    /// <summary>
    /// Extract a chapter segment from an audio file by start/end time.
    /// Returns a path to the extracted temp file. <paramref name="progress"/> is told each time ffmpeg's
    /// output time advances, and never while ffmpeg is stuck.
    /// </summary>
    Task<string> ExtractChapterAsync(string inputFilePath, double startSeconds, double endSeconds, string outputFormat = "m4a", IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// Concatenate multiple audio files (in order) into a single output file.
    /// Used to merge a multi-file book into one track. Returns the output temp path.
    /// </summary>
    Task<string> ConcatenateAsync(IReadOnlyList<string> inputFilePaths, string outputFormat = "m4a", IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// Split an audio file at the given times (seconds, ascending), so N points give N + 1 segments.
    /// Returns the segment paths in order. A file shorter than the last point gives fewer segments.
    /// </summary>
    Task<IReadOnlyList<string>> SplitAtAsync(string inputFilePath, IReadOnlyList<double> splitPoints, string outputFormat = "m4a", IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// Reads an audio file's length in seconds with ffprobe, or null when it can't be read. Used for
    /// a file Audiobookshelf hasn't scanned yet, whose reported duration is 0.
    /// </summary>
    Task<double?> ProbeDurationAsync(string filePath, CancellationToken ct = default);

    /// <summary>
    /// Check if FFmpeg is available on the system.
    /// </summary>
    Task<bool> IsFfmpegAvailableAsync(CancellationToken ct = default);
}
