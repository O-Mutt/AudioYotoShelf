using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Entities;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>A transfer as the API returns it, the same from the job, the list and the detail endpoints.</summary>
public static class TransferResponses
{
    public static TransferResponse From(CardTransfer t) => new(
        t.Id,
        t.AbsLibraryItemId,
        t.BookTitle,
        t.BookAuthor,
        t.SeriesName,
        t.SeriesSequence,
        t.Status,
        t.ProgressPercent,
        t.ErrorMessage,
        new AgeRangeResponse(
            t.SuggestedMinAge, t.SuggestedMaxAge,
            t.AgeSuggestionReason, t.AgeSuggestionSource,
            t.OverrideMinAge, t.OverrideMaxAge,
            t.EffectiveMinAge, t.EffectiveMaxAge),
        t.YotoCardId,
        t.CreatedAt,
        t.CompletedAt,
        t.TrackMappings.Select(tm => new TrackMappingResponse(
            tm.Id, tm.ChapterTitle, tm.ChapterIndex,
            tm.EndTime - tm.StartTime, tm.IsUploaded,
            tm.GeneratedIcon?.YotoIconUrl, tm.Skipped, tm.TranscodeFailed)).ToArray(),
        t.AbsSeriesId,
        t.AbsLibraryId,
        t.CurrentStep,
        t.LastProgressAt,
        FailedTracks.Describe(t)
    );
}
