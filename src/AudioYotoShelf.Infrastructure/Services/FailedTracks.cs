using System.Globalization;
using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Services;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>
/// The track that failed a transfer, what the person may do about it, and the words that tell them.
/// The page and the endpoint that carries out a choice both read the offered actions from here, so a
/// button is never shown for an action the server refuses.
/// </summary>
public static class FailedTracks
{
    /// <summary>The failed track of a Failed transfer, or null when no single track failed it.</summary>
    public static FailedTrackResponse? Describe(CardTransfer transfer)
    {
        if (transfer.Status != TransferStatus.Failed) return null;

        var tracks = InPlayOrder(transfer.TrackMappings);
        var index = tracks.FindIndex(tm => tm.TranscodeFailed);
        if (index < 0) return null;

        var failed = tracks[index];
        return new FailedTrackResponse(
            failed.Id, index + 1, failed.DisplayTitle, failed.EndTime - failed.StartTime, failed.FileSizeBytes,
            ActionsFor(failed, tracks));
    }

    /// <summary>
    /// Skip needs another track to put on the card. Split needs a length to divide into pieces of at least
    /// <see cref="TrackPieces.MinimumRetryPieceSeconds"/>: a track that is already that short, or whose length
    /// Audiobookshelf never scanned (#240), gets no Split, because the retry could not cut it.
    /// </summary>
    internal static FailedTrackAction[] ActionsFor(TrackMapping failed, IReadOnlyCollection<TrackMapping> tracks)
    {
        var actions = new List<FailedTrackAction>();
        if (tracks.Any(tm => tm.Id != failed.Id && !tm.Skipped))
            actions.Add(FailedTrackAction.Skip);
        if (TrackPieces.CanSplitFurther(failed.EndTime - failed.StartTime))
            actions.Add(FailedTrackAction.Split);
        return actions.ToArray();
    }

    /// <summary>The order the run sends tracks in, which is how the error message numbers them.</summary>
    public static List<TrackMapping> InPlayOrder(IEnumerable<TrackMapping> tracks) =>
        tracks.OrderBy(tm => tm.ChapterIndex).ThenBy(tm => tm.StartTime).ToList();

    /// <summary>
    /// "Yoto did not transcode track 2 'Pt(2)' (29 h, 1.69 GB) within 2 h. ..." with what the person
    /// can do next.
    /// </summary>
    public static string TranscodeTimeoutMessage(
        int trackNumber, TrackMapping track, TimeSpan waited, FailedTrackAction[] actions)
    {
        var length = DurationText.Short(TimeSpan.FromSeconds(Math.Max(0, track.EndTime - track.StartTime)));
        var what = $"Yoto did not transcode track {trackNumber} '{track.DisplayTitle}' " +
                   $"({length}, {SizeText(track.FileSizeBytes)}) within {DurationText.Short(waited)}.";
        var canSkip = actions.Contains(FailedTrackAction.Skip);
        var canSplit = actions.Contains(FailedTrackAction.Split);
        var next = (canSkip, canSplit) switch
        {
            (true, true) => " Split and retry to cut it into shorter pieces, or skip this track to finish the card " +
                            "without it. Tracks already on Yoto are kept.",
            (false, true) => " Split and retry to cut it into shorter pieces. Tracks already on Yoto are kept.",
            (true, false) => " Skip this track to finish the card without it, or split the file into shorter parts in " +
                             "Audiobookshelf and send the book again. Tracks already on Yoto are kept.",
            _ => " Split the file into shorter parts in Audiobookshelf and send the book again."
        };
        return what + next;
    }

    /// <summary>"1.69 GB", "512 MB": the size a person compares with what their file manager shows.</summary>
    internal static string SizeText(long bytes)
    {
        const double mb = 1_000_000, gb = 1_000_000_000;
        return bytes >= gb
            ? (bytes / gb).ToString("0.##", CultureInfo.InvariantCulture) + " GB"
            : Math.Max(0, Math.Round(bytes / mb)).ToString("0", CultureInfo.InvariantCulture) + " MB";
    }
}
