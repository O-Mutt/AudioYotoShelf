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

    /// <summary>
    /// Stereo AAC at 128 kbps. Yoto stores audio at about 65 to 96 kbps and its players are stereo, so
    /// a 5.1 or Atmos source loses nothing audible.
    /// </summary>
    private const string StereoAac = "-c:a aac -b:a 128k";

    /// <summary>The ffmpeg codec options for one input, and whether they re-encode, which is far slower than a copy.</summary>
    private sealed record AudioCodecOptions(string Arguments, bool Reencodes, double? DurationSeconds = null);

    /// <summary>What ffprobe reports about a file: its length and its first audio stream.</summary>
    private sealed record AudioProbe(double? DurationSeconds, string? Codec, int? Channels);

    public async Task<string> ExtractChapterAsync(
        string inputFilePath, double startSeconds, double endSeconds,
        string outputFormat = "m4a", IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default)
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

        var codec = await CodecOptionsAsync(inputFilePath, outputFormat, ct);

        // ffmpeg parses a decimal point only; the current culture must not turn 12.500 into 12,500.
        // A copy seeks after -i, reading the input from its start, so it reads endSeconds of audio. A
        // re-encode would decode all of that too, once per chapter, so it seeks before -i and decodes
        // only the chapter.
        var (args, audioRead) = codec.Reencodes
            ? (FormattableString.Invariant(
                $"-ss {startSeconds:F3} -i \"{inputFilePath}\" -t {endSeconds - startSeconds:F3} {codec.Arguments} -y \"{outputPath}\""),
               endSeconds - startSeconds)
            : (FormattableString.Invariant(
                $"-i \"{inputFilePath}\" -ss {startSeconds:F3} -to {endSeconds:F3} {codec.Arguments} -y \"{outputPath}\""),
               endSeconds);

        await RunFfmpegAsync(args, "chapter extraction", timeouts.FfmpegTimeoutFor(audioRead, codec.Reencodes),
            () => [outputPath], new RunProgress(progress, endSeconds - startSeconds, codec.Reencodes), ct);

        logger.LogInformation("Chapter extracted to {OutputPath} ({Size} bytes)",
            outputPath, new FileInfo(outputPath).Length);

        return outputPath;
    }

    public async Task<string> ConcatenateAsync(
        IReadOnlyList<string> inputFilePaths, string outputFormat = "m4a",
        IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default)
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

            // The concat demuxer needs every input in the same codec, so the first one stands for all.
            var codec = await CodecOptionsAsync(inputFilePaths[0], outputFormat, ct);
            var args = $"-f concat -safe 0 -i \"{listPath}\" {codec.Arguments} -y \"{outputPath}\"";
            // The output is as long as the inputs together. Probing them costs one short ffprobe each, so only a
            // caller that listens pays for it.
            var total = progress is null ? null : await SumDurationsAsync(inputFilePaths, ct);
            await RunFfmpegAsync(args, "concatenation", TimeoutForFiles(inputFilePaths, codec.Reencodes), () => [outputPath],
                new RunProgress(progress, total, codec.Reencodes), ct);
            return outputPath;
        }
        finally
        {
            DeleteBestEffort(() => [listPath]);
        }
    }

    public async Task<IReadOnlyList<string>> SplitAtAsync(
        string inputFilePath, IReadOnlyList<double> splitPoints, string outputFormat = "m4a",
        IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default)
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
        var codec = await CodecOptionsAsync(inputFilePath, outputFormat, ct);
        var args = $"-i \"{inputFilePath}\" {codec.Arguments} -f segment -segment_times {times} " +
                   $"-reset_timestamps 1 -y \"{pattern}\"";
        await RunFfmpegAsync(args, "split", TimeoutForFiles([inputFilePath], codec.Reencodes),
            () => Directory.GetFiles(Path.GetTempPath(), $"segment_{token}_*"),
            new RunProgress(progress, codec.DurationSeconds, codec.Reencodes), ct);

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

    private TimeSpan TimeoutForFiles(IEnumerable<string> paths, bool reencode) =>
        timeouts.FfmpegTimeoutFor(paths.Sum(p => new FileInfo(p).Length) / LowestBytesPerSecond, reencode);

    /// <summary>
    /// Only the first audio stream is kept, so cover art and data tracks never reach the output. It is
    /// copied when the output can hold its codec. ffmpeg writes .m4a, .m4b and .mp4 with muxers that hold
    /// AAC and ALAC but not E-AC-3 (Dolby Atmos), MP3 or Opus, so any other codec, or one ffprobe can't
    /// name, is re-encoded to stereo AAC (#234).
    /// </summary>
    private async Task<AudioCodecOptions> CodecOptionsAsync(string inputFilePath, string outputFormat, CancellationToken ct)
    {
        if (outputFormat.ToLowerInvariant() is not ("m4a" or "m4b" or "mp4"))
            return new AudioCodecOptions("-map 0:a:0 -c copy", Reencodes: false);

        var probe = await ProbeAsync(inputFilePath, ct);
        if (probe?.Codec is "aac" or "alac")
            return new AudioCodecOptions("-map 0:a:0 -c copy", Reencodes: false, probe.DurationSeconds);

        logger.LogInformation("Re-encoding {File} to stereo AAC: .{Format} can't hold its {Codec} audio",
            inputFilePath, outputFormat, probe?.Codec ?? "unknown");
        // Mono stays mono; only more channels than the players have are folded down.
        var downmix = probe?.Channels is null or > 2 ? " -ac 2" : "";
        return new AudioCodecOptions($"-map 0:a:0 {StereoAac}{downmix}", Reencodes: true, probe?.DurationSeconds);
    }

    private async Task<double?> SumDurationsAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        var total = 0.0;
        foreach (var path in paths)
        {
            if ((await ProbeAsync(path, ct))?.DurationSeconds is not { } seconds) return null;
            total += seconds;
        }
        return total;
    }

    private async Task RunFfmpegAsync(
        string args, string operation, TimeSpan timeout, Func<IEnumerable<string>> outputFiles, RunProgress progress,
        CancellationToken ct)
    {
        try
        {
            await RunFfmpegAsync(args, operation, timeout, progress, ct);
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

    /// <summary>Who hears about a run, the length its output will have when known, and whether it re-encodes.</summary>
    private sealed record RunProgress(IProgress<FfmpegProgress>? Listener, double? TotalSeconds, bool Reencodes);

    private async Task RunFfmpegAsync(string args, string operation, TimeSpan timeout, RunProgress progress, CancellationToken ct)
    {
        // -progress is a global option and -nostats stops the stats line that would fill stderr, which only
        // carries what a failed run reports.
        args = $"-progress pipe:1 -nostats {args}";
        logger.LogInformation("ffmpeg {Operation} (limit {Timeout}): {Args}", operation, timeout, args);

        // The output time ffmpeg last reported. Only a later time is progress: a hung ffmpeg that keeps
        // printing the same one must not look alive to the watchdog.
        var reached = 0.0;
        var result = await processRunner.RunAsync("ffmpeg", args, captureStandardError: true, timeout, ct,
            progress.Listener is null ? null : line => ReportOutputTime(line, progress, ref reached));

        if (result.ExitCode != 0)
        {
            logger.LogError("FFmpeg {Operation} failed with exit code {ExitCode}: {Stderr}",
                operation, result.ExitCode, result.StandardError);
            throw new InvalidOperationException($"FFmpeg {operation} failed: {result.StandardError}");
        }
    }

    private void ReportOutputTime(string line, RunProgress progress, ref double reached)
    {
        if (!TryParseOutputSeconds(line, out var seconds) || seconds <= reached) return;
        reached = seconds;

        double? fraction = progress.TotalSeconds is > 0 ? Math.Min(1, seconds / progress.TotalSeconds.Value) : null;
        try
        {
            progress.Listener!.Report(new FfmpegProgress(fraction, progress.Reencodes));
        }
        catch (Exception ex)
        {
            // A listener that fails must not stop the reader: ffmpeg would block on a full pipe.
            logger.LogWarning(ex, "A listener of ffmpeg's progress failed");
        }
    }

    /// <summary>
    /// ffmpeg's <c>-progress</c> output is lines of <c>key=value</c>. <c>out_time_ms</c> is in microseconds
    /// despite its name, like <c>out_time_us</c>; either is "N/A" before the first frame is written.
    /// </summary>
    private static bool TryParseOutputSeconds(string line, out double seconds)
    {
        seconds = 0;
        var value = line.StartsWith("out_time_us=", StringComparison.Ordinal) ? line["out_time_us=".Length..]
            : line.StartsWith("out_time_ms=", StringComparison.Ordinal) ? line["out_time_ms=".Length..]
            : null;
        if (value is null || !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds))
            return false;

        seconds = microseconds / 1_000_000.0;
        return true;
    }

    public async Task<double?> ProbeDurationAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath, nameof(filePath));
        return (await ProbeAsync(filePath, ct))?.DurationSeconds;
    }

    /// <summary>
    /// One ffprobe run for a file's length and its first audio stream's codec and channels, or null when
    /// ffprobe can't read the file. A value ffprobe can't give ("N/A") is null.
    /// </summary>
    private async Task<AudioProbe?> ProbeAsync(string filePath, CancellationToken ct)
    {
        try
        {
            var result = await processRunner.RunAsync(
                "ffprobe",
                "-v error -select_streams a:0 -show_entries stream=codec_name,channels:format=duration " +
                $"-of default=noprint_wrappers=1 \"{filePath}\"",
                captureStandardError: true, timeouts.FfmpegTimeoutFloor, ct);

            if (result.ExitCode != 0)
            {
                logger.LogWarning("ffprobe could not read {File} (exit {ExitCode}): {Error}",
                    filePath, result.ExitCode, result.StandardError.Trim());
                return null;
            }

            var values = result.StandardOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('=', 2))
                .Where(pair => pair.Length == 2)
                .GroupBy(pair => pair[0])
                .ToDictionary(g => g.Key, g => g.First()[1]);

            double? duration = values.TryGetValue("duration", out var d) &&
                               double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                               seconds > 0 && double.IsFinite(seconds)
                ? seconds
                : null;
            int? channels = values.TryGetValue("channels", out var c) && int.TryParse(c, CultureInfo.InvariantCulture, out var n)
                ? n
                : null;
            var codec = values.TryGetValue("codec_name", out var name) && name is not ("" or "N/A") ? name : null;

            if (duration is null)
                logger.LogWarning("ffprobe could not read the duration of {File}", filePath);
            return new AudioProbe(duration, codec, channels);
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
