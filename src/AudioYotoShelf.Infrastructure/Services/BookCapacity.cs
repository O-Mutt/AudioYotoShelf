using AudioYotoShelf.Core.DTOs.Audiobookshelf;
using AudioYotoShelf.Core.DTOs.Playlist;
using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>
/// Checks one book against the card limits as the single-book transfer will upload it. Shared by
/// the book endpoint (refuse before queueing) and <see cref="TransferOrchestrator"/> (guard in the
/// job) so both reach the same verdict.
/// </summary>
public static class BookCapacity
{
    private const string SendAnyway =
        "\"Send anyway\" on the book page tries it as one card, which Yoto may refuse or not play to the end.";

    public static CapacityRefusal? Check(AbsLibraryItem item, ITrackPlanner planner, ICardCapacityCalculator calculator)
    {
        if (item.Media is not { } media) return null;

        // Chapters grouping is the track list TransferOrchestrator builds: one track per file, per
        // chapter of a single file, or the whole file. It splits any of them over the per-track
        // limits, so the projection counts the pieces.
        var title = media.Metadata.Title ?? "Unknown";
        var plan = new BookTrackPlan(item.Id, title, planner.Plan(media, TrackGrouping.Chapters));
        var result = calculator.Calculate([plan]);
        if (result.WithinLimits) return null;

        return new CapacityRefusal(
            RefusalMessage(title, media.Metadata.Series?.FirstOrDefault()?.Name, result),
            PlaylistCapacity.ToSummary(result));
    }

    /// <summary>
    /// The tracks a single-book transfer will split, numbered as the book's tracks before splitting, so the
    /// book page can say so before anything is sent.
    /// </summary>
    public static IReadOnlyList<TrackSplitNotice> Splits(AbsBookMedia media, ITrackPlanner planner, ITrackSplitter splitter) =>
        planner.Plan(media, TrackGrouping.Chapters)
            .Select((track, i) => new TrackSplitNotice(i + 1, track.DurationSeconds, splitter.Plan(0, track.DurationSeconds).Count))
            .Where(notice => notice.Parts > 1)
            .ToList();

    private static string RefusalMessage(string title, string? seriesName, CapacityResult result)
    {
        var why = string.Join(" ", result.Messages);
        var next = seriesName is not null
            ? $"It is in the series \"{seriesName}\": the card plan on that series page can split it across cards. {SendAnyway}"
            : SendAnyway;
        return $"\"{title}\" is larger than one Yoto card, so it was not sent. {why} {next}";
    }
}
