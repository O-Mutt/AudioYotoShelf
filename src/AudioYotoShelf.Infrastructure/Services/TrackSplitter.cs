using AudioYotoShelf.Core.DTOs.Playlist;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services;

public class TrackSplitter(
    IChapterExtractor chapterExtractor,
    ICardCapacityCalculator calculator,
    ILogger<TrackSplitter> logger) : ITrackSplitter
{
    // Every piece is our own ffmpeg output, like a cut chapter or a merged book.
    private const string PieceFormat = "m4a";

    public IReadOnlyList<TrackPieceSpan> Plan(double startSeconds, double endSeconds)
    {
        var duration = endSeconds - startSeconds;
        // With a length, the calculator weighs a track by the size Yoto stores, which follows from the
        // length alone; the source size would only count for a track without one, which can't be divided.
        var count = duration > 0 ? calculator.ProjectedTrackCount(new SourceTrack("", duration, 0)) : 1;
        return TrackPieces.Spans(startSeconds, endSeconds, count);
    }

    public async Task<IReadOnlyList<SplitPiece>> SplitIfNeededAsync(
        string path, double durationSeconds, string title, Action? splitting = null, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default)
    {
        // Audiobookshelf reports 0 for a file it hasn't scanned, and a split needs a length to divide.
        // The file is on disk now, so read its real length; if that fails, keep it whole rather than guess.
        if (durationSeconds <= 0)
        {
            var probed = await chapterExtractor.ProbeDurationAsync(path, ct);
            if (probed is null)
            {
                logger.LogWarning("Uploading '{Title}' unsplit: its length is unknown", title);
                return [new SplitPiece(path, 0, title)];
            }
            durationSeconds = probed.Value;
        }

        var count = Plan(0, durationSeconds).Count;
        if (count == 1) return [new SplitPiece(path, durationSeconds, title)];

        splitting?.Invoke();
        return await SplitAsync(path, durationSeconds, title, count, progress, ct);
    }

    public async Task<IReadOnlyList<SplitPiece>> SplitAsync(
        string path, double durationSeconds, string title, int pieces, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pieces, 1);
        if (pieces == 1) return [new SplitPiece(path, durationSeconds, title)];
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationSeconds);

        return await SplitAtSpansAsync(path, TrackPieces.Spans(0, durationSeconds, pieces), title, progress, ct);
    }

    public async Task<IReadOnlyList<SplitPiece>> SplitAtSpansAsync(
        string path, IReadOnlyList<TrackPieceSpan> spans, string title, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(spans.Count);
        if (spans.Count == 1) return [new SplitPiece(path, spans[0].End - spans[0].Start, title)];

        var durationSeconds = spans[^1].End;
        var pieces = spans.Count;
        var paths = await chapterExtractor.SplitAtAsync(path, spans.Skip(1).Select(s => s.Start).ToList(), PieceFormat, progress, ct);
        if (paths.Count != pieces)
        {
            // Fewer segments means the file is shorter than its reported length. The pieces' titles and
            // a retry's matching both rest on the planned count, so they can't be used.
            DeleteAll(paths);
            throw new InvalidOperationException(
                $"Splitting \"{title}\" into {pieces} parts gave {paths.Count}: the file is shorter than the " +
                $"{durationSeconds / 60:F0} minutes Audiobookshelf reports. Rescan the book in Audiobookshelf and try again.");
        }

        logger.LogInformation("Split '{Title}' ({Minutes:F0} min) into {Pieces} parts", title, durationSeconds / 60, pieces);
        return spans.Zip(paths, (span, piecePath) =>
                new SplitPiece(piecePath, span.End - span.Start, TrackPieces.Title(title, span.Part, span.Count)))
            .ToList();
    }

    public Task<IReadOnlyList<SplitPiece>> SplitByMaxDurationAsync(
        string path, double durationSeconds, string title, double maxPieceSeconds, IProgress<FfmpegProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(durationSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPieceSeconds);
        var pieces = Math.Max(1, (int)Math.Ceiling(durationSeconds / maxPieceSeconds));
        return SplitAsync(path, durationSeconds, title, pieces, progress, ct);
    }

    private void DeleteAll(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete split piece {File}", path);
            }
        }
    }
}
