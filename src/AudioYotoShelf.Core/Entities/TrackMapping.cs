using AudioYotoShelf.Core.Services;

namespace AudioYotoShelf.Core.Entities;

/// <summary>
/// Maps an individual audio file or chapter from Audiobookshelf to a Yoto track.
/// Stores the Yoto SHA256 to avoid re-uploading identical content.
/// </summary>
public class TrackMapping : BaseEntity
{
    public Guid CardTransferId { get; set; }
    public CardTransfer CardTransfer { get; set; } = null!;

    // ABS source reference
    public required string AbsFileIno { get; set; }
    public required string ChapterTitle { get; set; }
    public int ChapterIndex { get; set; }
    public double StartTime { get; set; }
    public double EndTime { get; set; }
    public long FileSizeBytes { get; set; }

    /// <summary>
    /// Which piece of its source this is, when the source is over the per-track limits and is cut into
    /// <see cref="PartCount"/> pieces; null for a track uploaded whole. A piece's
    /// <see cref="StartTime"/>/<see cref="EndTime"/> are its own span of the source, which is how a retry
    /// tells the pieces apart.
    /// </summary>
    public int? PartNumber { get; set; }
    public int? PartCount { get; set; }

    // Yoto target reference
    public string? YotoUploadId { get; set; }
    public string? YotoTranscodedSha256 { get; set; }
    public string? YotoTrackUrl { get; set; }
    public double? TranscodedDuration { get; set; }
    public long? TranscodedFileSize { get; set; }
    /// <summary>What Yoto actually transcoded the audio to (e.g. "opus", "aac"), not what we declared
    /// on upload. The card's track <c>Format</c> must match this, or the Yoto player fails to decode
    /// the track after a couple of seconds. Null on a row from before this was tracked.</summary>
    public string? TranscodedFormat { get; set; }

    // Icon for this chapter
    public Guid? GeneratedIconId { get; set; }
    public GeneratedIcon? GeneratedIcon { get; set; }

    /// <summary>Yoto did not finish transcoding this track, which is what failed the transfer.</summary>
    public bool TranscodeFailed { get; set; }

    /// <summary>
    /// The person chose to finish the card without this track. A retry keeps the row, so the track is
    /// neither downloaded nor uploaded again, and leaves it off the card.
    /// </summary>
    public bool Skipped { get; set; }

    /// <summary>The title on the card: the chapter's own, or "Chapter - Part k of N" for a piece of one.</summary>
    public string DisplayTitle => PartNumber is { } part && PartCount is { } count
        ? TrackPieces.Title(ChapterTitle, part, count)
        : ChapterTitle;

    public bool IsUploaded => !string.IsNullOrEmpty(YotoTranscodedSha256);
}
