using AudioYotoShelf.Core.Enums;

namespace AudioYotoShelf.Core.Entities;

/// <summary>
/// Tracks the transfer of an audiobook from Audiobookshelf to a Yoto MYO card.
/// Preserves both suggested and overridden age ranges for audit/improvement.
/// </summary>
public class CardTransfer : BaseEntity
{
    public Guid UserConnectionId { get; set; }
    public UserConnection UserConnection { get; set; } = null!;

    // Audiobookshelf source
    public required string AbsLibraryItemId { get; set; }
    public required string BookTitle { get; set; }
    public string? BookAuthor { get; set; }
    public string? SeriesName { get; set; }
    public float? SeriesSequence { get; set; }

    /// <summary>Null on transfers made before the ID was stored, and for a book with no series.</summary>
    public string? AbsSeriesId { get; set; }
    public string? AbsLibraryId { get; set; }

    // Yoto target
    public string? YotoCardId { get; set; }
    public YotoCategory Category { get; set; } = YotoCategory.Stories;
    public PlaybackType PlaybackType { get; set; } = PlaybackType.Linear;

    // Age range - suggested by system
    public int SuggestedMinAge { get; set; }
    public int SuggestedMaxAge { get; set; }
    public required string AgeSuggestionReason { get; set; }
    public AgeRangeSource AgeSuggestionSource { get; set; }

    // Age range - user override (null = accepted suggestion)
    public int? OverrideMinAge { get; set; }
    public int? OverrideMaxAge { get; set; }

    /// <summary>The person chose to send the book although it is over the card limits; a retry keeps that choice.</summary>
    public bool AllowOversized { get; set; }

    public int EffectiveMinAge => OverrideMinAge ?? SuggestedMinAge;
    public int EffectiveMaxAge => OverrideMaxAge ?? SuggestedMaxAge;

    // Transfer state
    public TransferStatus Status { get; set; } = TransferStatus.Pending;
    public int ProgressPercent { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// When the running transfer last reported progress, written at most every
    /// <see cref="Configuration.TransferTimeouts.ProgressWriteInterval"/>. The watchdog fails an active
    /// transfer whose value is older than <see cref="Configuration.TransferTimeouts.StalledAfter"/>.
    /// Null on transfers that never ran after the column was added.
    /// </summary>
    public DateTimeOffset? LastProgressAt { get; set; }

    /// <summary>
    /// What the running transfer last said it is doing, e.g. "Cutting chapter 12 of 39", so a page
    /// opened between live messages can show it. Stored with <see cref="LastProgressAt"/>, so it can
    /// be up to one write interval behind the live message.
    /// </summary>
    public string? CurrentStep { get; set; }

    // Navigation
    public ICollection<TrackMapping> TrackMappings { get; set; } = [];
}
