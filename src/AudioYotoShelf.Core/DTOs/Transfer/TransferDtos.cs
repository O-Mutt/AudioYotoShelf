using AudioYotoShelf.Core.DTOs.Playlist;
using AudioYotoShelf.Core.Enums;

namespace AudioYotoShelf.Core.DTOs.Transfer;

// --- Transfer Requests ---

/// <param name="AllowOversized">
/// Send the book as one card even when it is over the card limits. The limits are conservative (Yoto
/// accepted a 566 MB card), and a book outside a series has no other way onto Yoto.
/// </param>
public record CreateTransferRequest(
    string AbsLibraryItemId,
    YotoCategory Category = YotoCategory.Stories,
    PlaybackType PlaybackType = PlaybackType.Linear,
    int? OverrideMinAge = null,
    int? OverrideMaxAge = null,
    bool AllowOversized = false
);

public record CreateSeriesTransferRequest(
    string AbsSeriesId,
    string AbsLibraryId,
    YotoCategory Category = YotoCategory.Stories,
    bool OneCardPerBook = true,
    int? OverrideMinAge = null,
    int? OverrideMaxAge = null
);

public record BatchTransferRequest(
    string[] AbsLibraryItemIds,
    YotoCategory Category = YotoCategory.Stories,
    PlaybackType PlaybackType = PlaybackType.Linear,
    int? OverrideMinAge = null,
    int? OverrideMaxAge = null
);

public record BatchTransferResponse(
    string BatchId,
    int TotalBooks,
    int Queued,
    string[] JobIds
);

// --- Settings ---

public record UpdateSettingsRequest(
    string? DefaultLibraryId = null,
    int? DefaultMinAge = null,
    int? DefaultMaxAge = null
);

// --- Transfer Responses ---

/// <param name="CurrentStep">What a running transfer last said it is doing; stored at most every 30 seconds.</param>
/// <param name="LastProgressAt">When a running transfer last made progress; stored at most every 30 seconds.</param>
public record TransferResponse(
    Guid Id,
    string AbsLibraryItemId,
    string BookTitle,
    string? BookAuthor,
    string? SeriesName,
    float? SeriesSequence,
    TransferStatus Status,
    int ProgressPercent,
    string? ErrorMessage,
    AgeRangeResponse AgeRange,
    string? YotoCardId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    TrackMappingResponse[] Tracks,
    string? AbsSeriesId = null,
    string? AbsLibraryId = null,
    string? CurrentStep = null,
    DateTimeOffset? LastProgressAt = null,
    FailedTrackResponse? FailedTrack = null
);

/// <summary>The track that failed a transfer, and what the person can do about it.</summary>
/// <param name="TrackNumber">1-based, as the error message counts it.</param>
/// <param name="Actions">The actions offered for this track; an action not listed is refused.</param>
public record FailedTrackResponse(
    Guid TrackId,
    int TrackNumber,
    string Title,
    double Duration,
    long SizeBytes,
    FailedTrackAction[] Actions
);

public record ResolveFailedTrackRequest(FailedTrackAction Action);

public record AgeRangeResponse(
    int SuggestedMin,
    int SuggestedMax,
    string SuggestionReason,
    AgeRangeSource SuggestionSource,
    int? OverrideMin,
    int? OverrideMax,
    int EffectiveMin,
    int EffectiveMax
);

public record TrackMappingResponse(
    Guid Id,
    string ChapterTitle,
    int ChapterIndex,
    double Duration,
    bool IsUploaded,
    string? IconUrl,
    bool Skipped = false,
    bool TranscodeFailed = false,
    string? IconSource = null,
    Guid? IconId = null
);

/// <summary>Why a book can't go to Yoto as one card: the message to show, and the projected usage behind it.</summary>
public record CapacityRefusal(string Message, CapacitySummary Capacity);

// --- Progress ---

/// <param name="TrackId">The track this update is about, when it is about one; null for the transfer as a whole.</param>
/// <param name="TrackPhase">Which stage that track is at.</param>
/// <param name="TrackPercent">How far Yoto's transcode of that track has got, 0-100, while it is transcoding.</param>
public record TransferProgressUpdate(
    Guid TransferId,
    TransferStatus Status,
    int ProgressPercent,
    string? CurrentStep,
    string? ErrorMessage,
    Guid? TrackId = null,
    TrackPhase? TrackPhase = null,
    int? TrackPercent = null
);

// --- Age Suggestion ---

public record AgeSuggestionResponse(
    int SuggestedMinAge,
    int SuggestedMaxAge,
    string Reason,
    AgeRangeSource Source,
    AgeSuggestionDetail[] Signals
);

public record AgeSuggestionDetail(
    string Signal,
    string Value,
    int Weight
);

/// <summary>A track of a book that a single-book transfer will cut into <paramref name="Parts"/> pieces for the per-track limits.</summary>
public record TrackSplitNotice(int TrackNumber, double DurationSeconds, int Parts);
