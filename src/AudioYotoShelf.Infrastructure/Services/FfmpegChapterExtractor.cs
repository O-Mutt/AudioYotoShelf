using System.Globalization;
using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services;

public class FfmpegChapterExtractor(
    ILogger<FfmpegChapterExtractor> logger, IProcessRunner processRunner, TransferTimeouts timeouts) : IChapterExtractor
{
    /// <summary>
    /// The lowest bitrate an audiobook is likely to have, in bytes per second (32 kbps). A merge or a
    /// split is given no length, so its time limit assumes the longest audio its input size can hold.
    /// </summary>
    private const double LowestBytesPerSecond = 32_000 / 8.0;

    public async Task<string> ExtractChapterAsync(
        string inputFilePath, double startSeconds, double endSeconds,
        string outputFormat = "m4a", CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputFilePath, nameof(inputFilePath));
        if (!File.Exists(inputFilePath))
            throw new FileNotFoundException("Input audio file not found", inputFilePath);
        if (startSeconds < 0)
            throw new ArgumentException("Start time cannot be negative", nameof(startSeconds));
        if (endSeconds <= startSeconds)
            throw new ArgumentException("End time must be greater than start time", nameof(endSeconds));

        var outputPath = Path.Combine(
            Path.GetTempPath(),
            $"chapter_{Guid.NewGuid():N}.{outputFormat}");

        // ffmpeg parses a decimal point only; the current culture must not turn 12.500 into 12,500.
        var args = FormattableString.Invariant(
            $"-i \"{inputFilePath}\" -ss {startSeconds:F3} -to {endSeconds:F3} -c copy -y \"{outputPath}\"");

        // -ss after -i reads the input from its start, so the run reads endSeconds of audio, not the chapter's length.
        await RunFfmpegAsync(args, "chapter extraction", timeouts.FfmpegTimeoutFor(endSeconds), () => [outputPath], ct);

        logger.LogInformation("Chapter extracted to {OutputPath} ({Size} bytes)",
            outputPath, new FileInfo(outputPath).Length);

        return outputPath;
    }

    public async Task<string> ConcatenateAsync(
        IReadOnlyList<string> inputFilePaths, string outputFormat = "m4a", CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(inputFilePaths.Count, nameof(inputFilePaths));
        foreach (var path in inputFilePaths)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("Input audio file not found", path);
        }

        if (inputFilePaths.Count == 1)
            return inputFilePaths[0];

        var outputPath = TempPath(outputFormat);

        // ffmpeg concat demuxer needs a list file of the inputs.
        var listPath = Path.Combine(Path.GetTempPath(), $"concat_{Guid.NewGuid():N}.txt");
        var listContent = string.Join('\n', inputFilePaths.Select(p => $"file '{p.Replace("'", "'\\''")}'"));

        try
        {
            // Inside the try: a write that fails or is cancelled partway still leaves a file to delete.
            await File.WriteAllTextAsync(listPath, listContent, ct);

            var args = $"-f concat -safe 0 -i \"{listPath}\" -c copy -y \"{outputPath}\"";
            await RunFfmpegAsync(args, "concatenation", TimeoutForFiles(inputFilePaths), () => [outputPath], ct);
            return outputPath;
        }
        finally
        {
            DeleteBestEffort(() => [listPath]);
        }
    }

    public async Task<IReadOnlyList<string>> SplitAtAsync(
        string inputFilePath, IReadOnlyList<double> splitPoints, string outputFormat = "m4a", CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(inputFilePath, nameof(inputFilePath));
        if (!File.Exists(inputFilePath))
            throw new FileNotFoundException("Input audio file not found", inputFilePath);
        ArgumentNullException.ThrowIfNull(splitPoints);
        if (splitPoints.Count == 0)
            throw new ArgumentException("At least one split point is needed", nameof(splitPoints));
        if (splitPoints[0] <= 0 || splitPoints.Zip(splitPoints.Skip(1)).Any(p => p.Second <= p.First))
            throw new ArgumentException("Split points must be positive and ascending", nameof(splitPoints));

        var token = Guid.NewGuid().ToString("N");
        var pattern = Path.Combine(Path.GetTempPath(), $"segment_{token}_%03d.{outputFormat}");

        // Explicit times rather than one -segment_time: a fixed length adds a sliver of a segment
        // whenever the file runs a little past the length Audiobookshelf reported, and a transfer
        // needs exactly the pieces it planned.
        var times = string.Join(',', splitPoints.Select(p => p.ToString("F3", CultureInfo.InvariantCulture)));
        var args = $"-i \"{inputFilePath}\" -f segment -segment_times {times} " +
                   $"-c copy -reset_timestamps 1 -y \"{pattern}\"";
        await RunFfmpegAsync(args, "split", TimeoutForFiles([inputFilePath]),
            () => Directory.GetFiles(Path.GetTempPath(), $"segment_{token}_*"), ct);

        var segments = Directory
            .GetFiles(Path.GetTempPath(), $"segment_{token}_*.{outputFormat}")
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        if (segments.Count == 0)
            throw new InvalidOperationException("FFmpeg split produced no segments");

        return segments;
    }

    private static string TempPath(string outputFormat) =>
        Path.Combine(Path.GetTempPath(), $"audio_{Guid.NewGuid():N}.{outputFormat}");

    private TimeSpan TimeoutForFiles(IEnumerable<string> paths) =>
        timeouts.FfmpegTimeoutFor(paths.Sum(p => new FileInfo(p).Length) / LowestBytesPerSecond);

    private async Task RunFfmpegAsync(
        string args, string operation, TimeSpan timeout, Func<IEnumerable<string>> outputFiles, CancellationToken ct)
    {
        try
        {
            await RunFfmpegAsync(args, operation, timeout, ct);
        }
        catch
        {
            // Callers learn the output paths only on success, so a failed or cancelled run's partial
            // output (a merged book can be several GB) is ours to delete.
            DeleteBestEffort(outputFiles);
            throw;
        }
    }

    private void DeleteBestEffort(Func<IEnumerable<string>> files)
    {
        string[] paths;
        try
        {
            paths = files().ToArray();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to list ffmpeg's partial output for deletion");
            return;
        }

        foreach (var path in paths)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete ffmpeg's partial output {File}", path);
            }
        }
    }

    private async Task RunFfmpegAsync(string args, string operation, TimeSpan timeout, CancellationToken ct)
    {
        logger.LogInformation("ffmpeg {Operation} (limit {Timeout}): {Args}", operation, timeout, args);

        var result = await processRunner.RunAsync("ffmpeg", args, captureStandardError: true, timeout, ct);

        if (result.ExitCode != 0)
        {
            logger.LogError("FFmpeg {Operation} failed with exit code {ExitCode}: {Stderr}",
                operation, result.ExitCode, result.StandardError);
            throw new InvalidOperationException($"FFmpeg {operation} failed: {result.StandardError}");
        }
    }

    public async Task<double?> ProbeDurationAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath, nameof(filePath));
        try
        {
            var result = await processRunner.RunAsync(
                "ffprobe",
                $"-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"{filePath}\"",
                captureStandardError: true, timeouts.FfmpegTimeoutFloor, ct);

            // ffprobe prints "N/A" for a stream it can't time, which is as good as no answer here.
            if (result.ExitCode == 0 &&
                double.TryParse(result.StandardOutput.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var seconds) &&
                seconds > 0 && double.IsFinite(seconds))
                return seconds;

            logger.LogWarning("ffprobe could not read the duration of {File} (exit {ExitCode}): {Error}",
                filePath, result.ExitCode, result.StandardError.Trim());
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "ffprobe failed on {File}", filePath);
            return null;
        }
    }

    public async Task<bool> IsFfmpegAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            var result = await processRunner.RunAsync(
                "ffmpeg", "-version", captureStandardError: false, timeouts.FfmpegTimeoutFloor, ct);
            return result.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
