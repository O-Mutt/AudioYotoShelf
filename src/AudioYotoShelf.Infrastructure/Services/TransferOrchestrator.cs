using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.DTOs.Audiobookshelf;
using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using AudioYotoShelf.Infrastructure.Data;
using AudioYotoShelf.Infrastructure.Observability;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services;

public class TransferOrchestrator(
    AudioYotoShelfDbContext db,
    IAudiobookshelfService absService,
    IYotoService yotoService,
    IIconGenerationService iconService,
    IPublicIconCatalog publicIconCatalog,
    IAgeSuggestionService ageService,
    IChapterExtractor chapterExtractor,
    ITrackSplitter splitter,
    ITrackPlanner planner,
    ICardCapacityCalculator calculator,
    ITransferProgressNotifier notifier,
    IConfiguration configuration,
    TransferMetrics metrics,
    TransferRuns runs,
    IProgressHeartbeat heartbeat,
    TransferTimeouts timeouts,
    TimeProvider clock,
    ILogger<TransferOrchestrator> logger) : ITransferOrchestrator
{
    // The ErrorMessage column is bounded; a longer message is cut rather than failing the save.
    private const int MaxStoredErrorLength = 4000;

    // Where the bar stands as each early phase starts. A single-file book is downloaded whole and
    // then cut into chapters, which can take many minutes, so both move the bar.
    private const int DownloadPhaseStart = 5;
    private const int CutPhaseStart = 12;
    private const int UploadPhaseStart = 20;

    // The last step told to the browser, stored with each heartbeat so a page opened between live
    // messages can show it.
    private string? _lastStep;

    private string TempDir => configuration.GetValue("Transfer:TempDirectory", "/app/temp")!;

    // Scopes temp files to this run so an overlapping run of the same transfer (e.g. a Hangfire
    // re-dispatch) can't delete or overwrite files this run is still reading.
    private readonly string _runId = Guid.NewGuid().ToString("N");

    private string TempFilePrefix(Guid transferId) => $"{transferId}_{_runId}";

    public async Task<TransferResponse> TransferBookAsync(
        Guid userConnectionId, CreateTransferRequest request, Guid? transferId = null, CancellationToken ct = default)
    {
        var user = await db.UserConnections.FindAsync([userConnectionId], ct)
            ?? throw new InvalidOperationException("User connection not found");

        EnsureValidConnections(user, clock.GetUtcNow());

        // Refresh the stored ABS access token up front so every download in this job uses a fresh
        // token (mutates user.AudiobookshelfToken in place; no-op for legacy/opaque tokens).
        await AbsTokens.EnsureValidAsync(db, absService, user, logger, ct);

        logger.LogInformation("Starting transfer for item {ItemId}, user {UserId}",
            request.AbsLibraryItemId, userConnectionId);

        // Create (or load, on Hangfire retry) the transfer record up front so that a failure
        // while fetching the item is still recorded as Failed and visible in the user's history.
        CardTransfer? transfer = transferId.HasValue
            ? await db.CardTransfers.FirstOrDefaultAsync(t => t.Id == transferId.Value, ct)
            : null;

        if (transfer is not null)
        {
            if (!await ClaimForRunAsync(transfer, request, ct))
            {
                logger.LogInformation("Transfer {TransferId} is {Status}; this run leaves it as it is",
                    transfer.Id, transfer.Status);
                return MapToResponse(transfer);
            }
        }
        else
        {
            // Title/age are placeholders until the item metadata is fetched below.
            transfer = new CardTransfer
            {
                Id = transferId ?? Guid.NewGuid(),
                UserConnectionId = userConnectionId,
                AbsLibraryItemId = request.AbsLibraryItemId,
                BookTitle = "(pending)",
                Category = request.Category,
                PlaybackType = request.PlaybackType,
                AgeSuggestionReason = "(pending)",
                OverrideMinAge = request.OverrideMinAge,
                OverrideMaxAge = request.OverrideMaxAge,
                AllowOversized = request.AllowOversized,
                Status = TransferStatus.Pending,
                LastProgressAt = clock.GetUtcNow()
            };
            db.CardTransfers.Add(transfer);
            await db.SaveChangesAsync(ct);
        }

        _lastStep = null;

        // From here every step uses the run's token, which Cancel and the watchdog can fire while a
        // download or ffmpeg is in progress, not just between steps.
        using var run = runs.Start(transfer.Id, ct);
        ct = run.Token;

        IEnumerable<string> extractedChapterFiles = [];
        try
        {
            var item = await absService.GetLibraryItemAsync(
                user.AudiobookshelfUrl, user.AudiobookshelfToken!, request.AbsLibraryItemId, ct);

            var media = item.Media ?? throw new InvalidOperationException("Item has no media");
            var metadata = media.Metadata;

            var ageSuggestion = ageService.SuggestAgeRange(metadata, media.Duration, media.NumChapters);

            // Enrich the record now that metadata is available
            transfer.BookTitle = metadata.Title ?? "Unknown";
            transfer.BookAuthor = metadata.Authors?.FirstOrDefault()?.Name;
            var series = metadata.Series?.FirstOrDefault();
            transfer.SeriesName = series?.Name;
            transfer.SeriesSequence = ParseSequence(series?.Sequence);
            // The series converter yields an empty ID when Audiobookshelf omits it; store null so the UI shows plain text.
            transfer.AbsSeriesId = string.IsNullOrEmpty(series?.Id) ? null : series.Id;
            transfer.AbsLibraryId = string.IsNullOrEmpty(item.LibraryId) ? null : item.LibraryId;
            transfer.SuggestedMinAge = ageSuggestion.SuggestedMinAge;
            transfer.SuggestedMaxAge = ageSuggestion.SuggestedMaxAge;
            transfer.AgeSuggestionReason = ageSuggestion.Reason;
            transfer.AgeSuggestionSource = ageSuggestion.Source;
            await db.SaveChangesAsync(ct);

            // The book endpoint checks this before queueing; checked again here because the book may
            // have changed in Audiobookshelf since, and series, batch and retry transfers reach this unchecked.
            if (!request.AllowOversized && BookCapacity.Check(item, planner, calculator) is { } refusal)
                throw new CardCapacityExceededException(refusal);

            await UpdateStatus(transfer, TransferStatus.DownloadingAudio, DownloadPhaseStart, ct);
            var (trackMappings, chapterPaths) = await BuildTrackMappingsAsync(user, item, transfer, ct);
            extractedChapterFiles = chapterPaths.Values;

            await UpdateStatus(transfer, TransferStatus.UploadingToYoto, UploadPhaseStart, ct);
            var yotoAccessToken = await EnsureYotoTokenAsync(user, ct);
            await UploadTracksAsync(yotoAccessToken, trackMappings, chapterPaths, transfer, ct);

            var cardTracks = trackMappings.Where(tm => !tm.Skipped).ToList();
            if (cardTracks.Count == 0)
                throw new InvalidOperationException("Every track of this book is skipped, so there is nothing to put on the card");

            await UpdateStatus(transfer, TransferStatus.GeneratingIcons, 70, ct);
            // Again before each Yoto step: the upload can outlast the token, and a disconnect
            // during it has to stop the run here rather than create the card.
            yotoAccessToken = await EnsureYotoTokenAsync(user, ct);
            var chapterIcons = await GenerateIconsAsync(yotoAccessToken, user, media, cardTracks, ct);

            string? coverUrl = null;
            try
            {
                var coverStream = await absService.GetCoverImageAsync(
                    user.AudiobookshelfUrl, user.AudiobookshelfToken!,
                    request.AbsLibraryItemId, ct);
                if (coverStream is not null)
                {
                    await using (coverStream)
                        coverUrl = await yotoService.UploadCoverImageAsync(yotoAccessToken, coverStream, ct);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to upload cover art for {ItemId}", request.AbsLibraryItemId);
            }

            await UpdateStatus(transfer, TransferStatus.CreatingCard, 85, ct);
            yotoAccessToken = await EnsureYotoTokenAsync(user, ct);
            var cardId = await CreateYotoCardAsync(
                yotoAccessToken, transfer, metadata, cardTracks, chapterIcons, coverUrl, ct);

            transfer.YotoCardId = cardId;
            transfer.Status = TransferStatus.Completed;
            transfer.ProgressPercent = 100;
            transfer.ErrorMessage = null; // clear any error from a prior failed attempt
            transfer.CurrentStep = null;
            transfer.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            logger.LogInformation("Transfer completed: {TransferId} → Card {CardId}", transfer.Id, cardId);
            metrics.RecordCompleted();
            await NotifyAsync(transfer, StepLabel(TransferStatus.Completed), CancellationToken.None);
            return MapToResponse(transfer);
        }
        catch (CardCapacityExceededException ex)
        {
            // A refusal is the check doing its job, not a broken transfer: kept out of the failure
            // metric and logged without a stack trace.
            logger.LogWarning("Transfer {TransferId} refused: {Reason}", transfer.Id, ex.Message);
            if (!await EndRunAsync(transfer, TransferStatus.Failed, ex.Message))
                throw await EndedElsewhereAsync(transfer);
            await NotifyAsync(transfer, StepLabel(TransferStatus.Failed), CancellationToken.None);
            throw new CardCapacityExceededException(ex.Refusal, MapToResponse(transfer));
        }
        catch (OperationCanceledException) when (run.ServerStopping)
        {
            // The status is left as it is so Hangfire's re-run at the next start carries the transfer
            // on. Marking it Cancelled made that re-run stop at once, and the job then said Completed.
            logger.LogInformation("Transfer {TransferId} stopped by server shutdown; Hangfire resumes it", transfer.Id);
            throw;
        }
        catch (Exception ex) when (StalledReason(run, ex) is { } reason)
        {
            logger.LogWarning("Transfer {TransferId} stopped by the watchdog: {Reason}", transfer.Id, reason);
            metrics.RecordFailed();
            // The watchdog's own Failed may already be saved, and then stands; the outcome is the same.
            await EndRunAsync(transfer, TransferStatus.Failed, reason);
            await NotifyAsync(transfer, StepLabel(transfer.Status), CancellationToken.None);
            throw new TransferStalledException(reason);
        }
        catch (OperationCanceledException ex) when (ex is TransferCancelledException || run.Cancelled)
        {
            await EndRunAsync(transfer, TransferStatus.Cancelled, null);
            await NotifyAsync(transfer, StepLabel(transfer.Status), CancellationToken.None);
            throw;
        }
        catch (TrackTranscodeFailedException ex)
        {
            if (!await EndRunAsync(transfer, TransferStatus.Failed, ex.Message))
                throw await EndedElsewhereAsync(transfer);
            logger.LogWarning(ex.InnerException, "Transfer {TransferId} stopped on a track: {Reason}", transfer.Id, ex.Message);
            metrics.RecordFailed();
            await NotifyAsync(transfer, StepLabel(TransferStatus.Failed), CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            // Also an OperationCanceledException nobody asked for, such as an HttpClient timeout:
            // marked Cancelled, it would never be retried. A DbUpdateConcurrencyException lands here
            // too: Cancel or the watchdog wrote the row mid-run, and EndRunAsync keeps what they wrote.
            if (!await EndRunAsync(transfer, TransferStatus.Failed, ex.Message, canAutoRetry: true))
                throw await EndedElsewhereAsync(transfer);
            logger.LogError(ex, "Transfer failed: {TransferId}", transfer.Id);
            metrics.RecordFailed();
            await NotifyAsync(transfer, StepLabel(TransferStatus.Failed), CancellationToken.None);
            throw;
        }
        finally
        {
            CleanupTempFiles(transfer.Id);
            DeleteFiles(extractedChapterFiles);
        }
    }

    public async Task<TransferResponse[]> TransferSeriesAsync(
        Guid userConnectionId, CreateSeriesTransferRequest request, CancellationToken ct = default)
    {
        var user = await db.UserConnections.FindAsync([userConnectionId], ct)
            ?? throw new InvalidOperationException("User connection not found");

        EnsureValidConnections(user, clock.GetUtcNow());

        await AbsTokens.EnsureValidAsync(db, absService, user, logger, ct);

        var seriesDetail = await absService.GetSeriesDetailAsync(
            user.AudiobookshelfUrl, user.AudiobookshelfToken!, request.AbsLibraryId, request.AbsSeriesId, ct);

        var results = new List<TransferResponse>();
        var orderedBooks = seriesDetail.Books
            .OrderBy(b => ParseSequence(b.Sequence) ?? 999f)
            .ToArray();

        logger.LogInformation("Transferring series '{SeriesName}' with {BookCount} books",
            seriesDetail.Name, orderedBooks.Length);

        foreach (var book in orderedBooks)
        {
            try
            {
                var bookRequest = new CreateTransferRequest(
                    AbsLibraryItemId: book.Id,
                    Category: request.Category,
                    OverrideMinAge: request.OverrideMinAge,
                    OverrideMaxAge: request.OverrideMaxAge
                );
                var result = await TransferBookAsync(userConnectionId, bookRequest, ct: ct);
                results.Add(result);
            }
            catch (CardCapacityExceededException ex)
            {
                // The book was not sent, which is an outcome to report alongside the books that were,
                // not an error to drop: its failed transfer carries the reason. Nothing here may throw,
                // or the remaining books are never sent.
                logger.LogWarning("Book {BookId} in series {SeriesName} is larger than one card; not sent",
                    book.Id, seriesDetail.Name);
                if (ex.Transfer is { } notSent)
                    results.Add(notSent);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The server is stopping: the books left are for Hangfire's re-run, not to be tried now.
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to transfer book {BookId} in series {SeriesName}",
                    book.Id, seriesDetail.Name);
            }
        }

        return results.ToArray();
    }

    public async Task<CapacityRefusal?> CheckBookCapacityAsync(
        Guid userConnectionId, string absLibraryItemId, CancellationToken ct = default)
    {
        var user = await db.UserConnections.FindAsync([userConnectionId], ct)
            ?? throw new InvalidOperationException("User connection not found");
        if (!user.HasValidAbsConnection)
            throw new InvalidOperationException("No valid Audiobookshelf connection");

        await AbsTokens.EnsureValidAsync(db, absService, user, logger, ct);
        var item = await absService.GetLibraryItemAsync(
            user.AudiobookshelfUrl, user.AudiobookshelfToken!, absLibraryItemId, ct);
        return BookCapacity.Check(item, planner, calculator);
    }

    public async Task<TransferResponse> RetryTransferAsync(Guid transferId, CancellationToken ct = default)
    {
        var transfer = await db.CardTransfers
            .Include(t => t.TrackMappings)
            .FirstOrDefaultAsync(t => t.Id == transferId, ct)
            ?? throw new InvalidOperationException("Transfer not found");

        // Not reopened here: this job also runs again after a restart, and then a Failed row is the
        // watchdog's verdict, not the person's Retry. PrepareRetryAsync reopens it when they ask.
        var request = new CreateTransferRequest(
            AbsLibraryItemId: transfer.AbsLibraryItemId,
            Category: transfer.Category,
            PlaybackType: transfer.PlaybackType,
            OverrideMinAge: transfer.OverrideMinAge,
            OverrideMaxAge: transfer.OverrideMaxAge,
            AllowOversized: transfer.AllowOversized
        );

        return await TransferBookAsync(transfer.UserConnectionId, request, transfer.Id, ct);
    }

    public async Task<bool> PrepareRetryAsync(Guid transferId, CancellationToken ct = default)
    {
        var transfer = await db.CardTransfers.FindAsync([transferId], ct)
            ?? throw new InvalidOperationException("Transfer not found");
        if (transfer.Status is not (TransferStatus.Failed or TransferStatus.Cancelled)) return false;

        Reopen(transfer);
        return await SaveIfStatusUnchangedAsync(ct);
    }

    public async Task<FailedTrackOutcome> ResolveFailedTrackAsync(
        Guid transferId, FailedTrackAction action, CancellationToken ct = default)
    {
        var transfer = await db.CardTransfers
            .Include(t => t.TrackMappings)
            .FirstOrDefaultAsync(t => t.Id == transferId, ct)
            ?? throw new InvalidOperationException("Transfer not found");

        var failed = FailedTracks.Describe(transfer);
        if (failed is null) return FailedTrackOutcome.NoFailedTrack;
        if (!failed.Actions.Contains(action)) return FailedTrackOutcome.NotOffered;

        var track = transfer.TrackMappings.Single(tm => tm.Id == failed.TrackId);
        switch (action)
        {
            case FailedTrackAction.Skip:
                track.Skipped = true;
                track.TranscodeFailed = false;
                break;
            case FailedTrackAction.Split:
                SplitFailedTrack(transfer, track);
                break;
            default:
                return FailedTrackOutcome.NotOffered;
        }

        Reopen(transfer);
        return await SaveIfStatusUnchangedAsync(ct) ? FailedTrackOutcome.Reopened : FailedTrackOutcome.NoFailedTrack;
    }

    /// <summary>
    /// Replaces the failed track with one row per shorter piece. A track that was already a piece of a
    /// split chapter is cut again inside its own span, and the chapter's pieces are numbered 1..N again,
    /// so "Part k of N" stays true for the whole chapter. Siblings keep their spans (which is how a retry
    /// matches what is already on Yoto) and everything else about them.
    /// </summary>
    private void SplitFailedTrack(CardTransfer transfer, TrackMapping failed)
    {
        // The limits still decide when they ask for more pieces than a halving gives, as for a track
        // saved before the splitter existed.
        var count = Math.Max(2, splitter.Plan(failed.StartTime, failed.EndTime).Count);
        var pieces = TrackPieces.Spans(failed.StartTime, failed.EndTime, count)
            .Select(span => new TrackMapping
            {
                CardTransferId = failed.CardTransferId,
                AbsFileIno = failed.AbsFileIno,
                ChapterTitle = failed.ChapterTitle,
                ChapterIndex = failed.ChapterIndex,
                StartTime = span.Start,
                EndTime = span.End,
                FileSizeBytes = failed.FileSizeBytes / count
            })
            .ToList();

        var siblings = failed.PartNumber is null
            ? []
            : transfer.TrackMappings.Where(tm =>
                tm != failed && tm.PartNumber is not null &&
                tm.AbsFileIno == failed.AbsFileIno && tm.ChapterIndex == failed.ChapterIndex).ToList();
        var chapter = siblings.Concat(pieces).OrderBy(tm => tm.StartTime).ToList();
        for (var k = 0; k < chapter.Count; k++)
            (chapter[k].PartNumber, chapter[k].PartCount) = (k + 1, chapter.Count);

        db.TrackMappings.Remove(failed);
        db.TrackMappings.AddRange(pieces);
    }

    /// <summary>Back to Pending for a run the person asked for.</summary>
    private void Reopen(CardTransfer transfer)
    {
        transfer.Status = TransferStatus.Pending;
        transfer.ErrorMessage = null;
        transfer.ProgressPercent = 0;
        transfer.CompletedAt = null;
        transfer.CanAutoRetry = false;
        transfer.CurrentStep = null;
        transfer.LastProgressAt = clock.GetUtcNow();
    }

    /// <summary>False, with nothing saved, when someone else changed the status since it was read.</summary>
    private async Task<bool> SaveIfStatusUnchangedAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task CancelTransferAsync(Guid transferId, CancellationToken ct = default)
    {
        var transfer = await db.CardTransfers.FindAsync([transferId], ct)
            ?? throw new InvalidOperationException("Transfer not found");

        while (true)
        {
            transfer.Status = TransferStatus.Cancelled;
            try
            {
                await db.SaveChangesAsync(ct);
                break;
            }
            catch (DbUpdateConcurrencyException)
            {
                // The run moved to its next step after the read; Cancel still wins.
                var entry = db.Entry(transfer);
                await entry.ReloadAsync(ct);
                if (entry.State == EntityState.Detached) throw new InvalidOperationException("Transfer not found");
            }
        }

        // The status alone is read only between steps. Firing the run's token also stops a download
        // or ffmpeg in progress, so the job ends now and frees its Hangfire worker.
        runs.Cancel(transferId);
        // Don't clean up temp files here — the running job's finally block handles cleanup.
        // Deleting files while a background job is still writing causes FileNotFoundException.
    }

    public async Task<TransferResponse> GetTransferStatusAsync(Guid transferId, CancellationToken ct = default)
    {
        var transfer = await db.CardTransfers
            .Include(t => t.TrackMappings)
                .ThenInclude(tm => tm.GeneratedIcon)
            .FirstOrDefaultAsync(t => t.Id == transferId, ct)
            ?? throw new InvalidOperationException("Transfer not found");

        return MapToResponse(transfer);
    }

    public async Task<TransferResponse[]> GetUserTransfersAsync(
        Guid userConnectionId, int page = 0, int limit = 20, CancellationToken ct = default)
    {
        var transfers = await db.CardTransfers
            .Where(t => t.UserConnectionId == userConnectionId)
            .Include(t => t.TrackMappings)
                .ThenInclude(tm => tm.GeneratedIcon)
            .OrderByDescending(t => t.CreatedAt)
            .Skip(page * limit)
            .Take(limit)
            .ToArrayAsync(ct);

        return transfers.Select(MapToResponse).ToArray();
    }

    // =========================================================================
    // Private pipeline methods
    // =========================================================================

    /// <summary>
    /// Builds the tracks for a transfer. Extracted chapter files are named by ffmpeg, not by the transfer,
    /// so <see cref="CleanupTempFiles"/> cannot find them: they are deleted here if building fails, and by
    /// the caller once the transfer ends.
    /// </summary>
    internal async Task<(List<TrackMapping> Mappings, Dictionary<int, string> ChapterPaths)> BuildTrackMappingsAsync(
        UserConnection user, AbsLibraryItem item, CardTransfer transfer, CancellationToken ct)
    {
        var chapterPaths = new Dictionary<int, string>();
        try
        {
            var mappings = await CreateTrackMappingsAsync(user, item, transfer, chapterPaths, ct);
            return (mappings, chapterPaths);
        }
        catch
        {
            DeleteFiles(chapterPaths.Values);
            throw;
        }
    }

    private async Task<List<TrackMapping>> CreateTrackMappingsAsync(
        UserConnection user, AbsLibraryItem item, CardTransfer transfer,
        Dictionary<int, string> chapterPaths, CancellationToken ct)
    {
        var media = item.Media!;
        var mappings = new List<TrackMapping>();

        if (media.AudioFiles.Length == 0)
            throw new InvalidOperationException("Item has no audio files to transfer");

        // A retried transfer still has the mappings of its earlier attempt. A track that already
        // reached Yoto keeps its row (and its SHA), so the retry neither re-extracts nor re-uploads
        // it, and so does a track the person chose to skip; everything else from the earlier attempt
        // is dropped below. A row without a format counts as unfinished: rows saved before formats
        // were recorded have none, and the card would then declare "aac" for what may be opus,
        // which breaks playback.
        var earlierAttempt = await db.TrackMappings
            .Where(tm => tm.CardTransferId == transfer.Id)
            .ToListAsync(ct);
        static bool Settled(TrackMapping tm) =>
            tm.Skipped || (tm.YotoTranscodedSha256 is not null && tm.TranscodedFormat is not null);
        db.TrackMappings.RemoveRange(earlierAttempt.Where(tm => !Settled(tm)));
        var previous = earlierAttempt.Where(Settled).ToList();
        var kept = new HashSet<Guid>();

        TrackMapping? FinishedEarlier(string fileIno, double start, double end)
        {
            var match = previous.FirstOrDefault(tm =>
                !kept.Contains(tm.Id) &&
                tm.AbsFileIno == fileIno && tm.StartTime == start && tm.EndTime == end);
            if (match is not null) kept.Add(match.Id);
            return match;
        }

        TrackMapping Track(TrackMapping fresh)
        {
            var earlier = FinishedEarlier(fresh.AbsFileIno, fresh.StartTime, fresh.EndTime);
            if (earlier is null)
            {
                db.TrackMappings.Add(fresh);
                return fresh;
            }
            earlier.ChapterTitle = fresh.ChapterTitle;
            earlier.ChapterIndex = fresh.ChapterIndex;
            earlier.FileSizeBytes = fresh.FileSizeBytes;
            (earlier.PartNumber, earlier.PartCount) = (fresh.PartNumber, fresh.PartCount);
            return earlier;
        }

        // The pieces a track is cut into. A person's Split and retry can leave a track in more, unequal
        // pieces than the limits ask for; the earlier attempt's rows are that choice, so they win when
        // they cover the track exactly, and the plan applies otherwise.
        IReadOnlyList<TrackPieceSpan> PieceSpans(TrackMapping whole)
        {
            var planned = splitter.Plan(whole.StartTime, whole.EndTime);
            var earlierPieces = earlierAttempt
                .Where(tm => tm.PartNumber is not null && tm.AbsFileIno == whole.AbsFileIno && tm.ChapterIndex == whole.ChapterIndex)
                .OrderBy(tm => tm.StartTime)
                .ToList();
            var coversTrack = earlierPieces.Count > planned.Count &&
                earlierPieces[0].StartTime == whole.StartTime && earlierPieces[^1].EndTime == whole.EndTime &&
                earlierPieces.Zip(earlierPieces.Skip(1)).All(pair => pair.First.EndTime == pair.Second.StartTime);
            return coversTrack
                ? earlierPieces.Select((tm, k) => new TrackPieceSpan(k + 1, earlierPieces.Count, tm.StartTime, tm.EndTime)).ToList()
                : planned;
        }

        // A track over the per-track limits becomes one mapping per piece now, before anything is
        // downloaded, so each piece that reaches Yoto is saved as it goes and a retry skips it.
        List<TrackMapping> Pieces(TrackMapping whole)
        {
            var spans = PieceSpans(whole);
            if (spans.Count == 1) return [whole];
            return spans.Select(span => new TrackMapping
            {
                CardTransferId = whole.CardTransferId,
                AbsFileIno = whole.AbsFileIno,
                ChapterTitle = whole.ChapterTitle,
                ChapterIndex = whole.ChapterIndex,
                StartTime = span.Start,
                EndTime = span.End,
                FileSizeBytes = whole.FileSizeBytes / span.Count,
                PartNumber = span.Part,
                PartCount = span.Count
            }).ToList();
        }

        if (media.NumAudioFiles > 1)
        {
            // Multi-file book: each audio file = one track
            foreach (var audioFile in media.AudioFiles.OrderBy(f => f.Index))
            {
                var chapterTitle = ChapterTitleResolver.ForFile(media.Chapters, audioFile);

                var mapping = new TrackMapping
                {
                    CardTransferId = transfer.Id,
                    AbsFileIno = audioFile.Ino,
                    ChapterTitle = chapterTitle,
                    ChapterIndex = audioFile.Index,
                    StartTime = 0,
                    EndTime = audioFile.Duration,
                    FileSizeBytes = audioFile.Size
                };

                mappings.AddRange(Pieces(mapping).Select(Track));
            }
        }
        else if (media.Chapters.Length > 0 && media.AudioFiles.Length == 1)
        {
            // Single-file book: extract chapters via FFmpeg
            var singleFile = media.AudioFiles[0];

            // Downloaded only when a chapter still has to be cut: a retry whose chapters are all
            // on Yoto must not wait on (or fail over) hundreds of MB it will not use.
            var tempInputPath = Path.Combine(TempDir, $"{TempFilePrefix(transfer.Id)}_input{Path.GetExtension(singleFile.Metadata.Filename)}");
            var downloaded = false;

            for (int i = 0; i < media.Chapters.Length; i++)
            {
                var chapter = media.Chapters[i];
                var planned = Pieces(new TrackMapping
                {
                    CardTransferId = transfer.Id,
                    AbsFileIno = $"{singleFile.Ino}:ch{i}",
                    ChapterTitle = chapter.Title,
                    ChapterIndex = i,
                    StartTime = chapter.Start,
                    EndTime = chapter.End
                });
                var finished = planned.Select(p => FinishedEarlier(p.AbsFileIno, p.StartTime, p.EndTime)).ToList();
                for (var k = 0; k < planned.Count; k++)
                {
                    if (finished[k] is not { } done) continue;
                    done.ChapterTitle = chapter.Title;
                    done.ChapterIndex = i;
                    (done.PartNumber, done.PartCount) = (planned[k].PartNumber, planned[k].PartCount);
                }
                if (finished.All(f => f is not null))
                {
                    mappings.AddRange(finished!);
                    continue;
                }

                if (!downloaded)
                {
                    var reportDownload = WholeFileDownloadReporter(transfer);
                    await DownloadToFileAsync(user, item.Id, singleFile.Ino, tempInputPath, transfer, reportDownload, ct);
                    downloaded = true;
                }

                transfer.ProgressPercent = CutPhaseStart + (UploadPhaseStart - CutPhaseStart) * i / media.Chapters.Length;
                await NotifyAsync(transfer, $"Cutting chapter {i + 1} of {media.Chapters.Length}", ct);

                // A chapter over the per-track limits is cut whole here and split into its pieces when
                // they are uploaded, the same way as a long file.
                var cutStep = $"chapter {i + 1} of {media.Chapters.Length}";
                var chapterPath = await chapterExtractor.ExtractChapterAsync(
                    tempInputPath, chapter.Start, chapter.End, "m4a",
                    FfmpegSteps(transfer, $"Cutting {cutStep}", $"Re-encoding {cutStep}"), ct);

                chapterPaths[i] = chapterPath;
                var chapterBytes = new FileInfo(chapterPath).Length;

                for (var k = 0; k < planned.Count; k++)
                {
                    if (finished[k] is { } done)
                    {
                        mappings.Add(done);
                        continue;
                    }
                    var piece = planned[k];
                    piece.FileSizeBytes = chapterBytes / planned.Count;
                    db.TrackMappings.Add(piece);
                    mappings.Add(piece);
                }
            }
        }
        else
        {
            // Single file, no chapters: treat as single track
            var singleFile = media.AudioFiles[0];
            var mapping = new TrackMapping
            {
                CardTransferId = transfer.Id,
                AbsFileIno = singleFile.Ino,
                ChapterTitle = media.Metadata.Title ?? "Track 1",
                ChapterIndex = 0,
                StartTime = 0,
                EndTime = singleFile.Duration,
                FileSizeBytes = singleFile.Size
            };
            mappings.AddRange(Pieces(mapping).Select(Track));
        }

        db.TrackMappings.RemoveRange(previous.Where(tm => !kept.Contains(tm.Id)));
        await db.SaveChangesAsync(ct);
        return mappings;
    }

    internal async Task UploadTracksAsync(
        string yotoAccessToken, List<TrackMapping> mappings, Dictionary<int, string> chapterPaths,
        CardTransfer transfer, CancellationToken ct)
    {
        // The pieces of each split source, keyed by source: cut in one pass when the first of them is needed.
        var pieceFiles = new Dictionary<(string FileIno, int ChapterIndex), IReadOnlyList<string>>();
        try
        {
            await UploadEachTrackAsync(yotoAccessToken, mappings, chapterPaths, pieceFiles, transfer, ct);
        }
        finally
        {
            DeleteFiles(pieceFiles.Values.SelectMany(p => p));
        }
    }

    private async Task UploadEachTrackAsync(
        string yotoAccessToken, List<TrackMapping> mappings, Dictionary<int, string> chapterPaths,
        Dictionary<(string FileIno, int ChapterIndex), IReadOnlyList<string>> pieceFiles,
        CardTransfer transfer, CancellationToken ct)
    {
        var user = await db.UserConnections.FindAsync([transfer.UserConnectionId], ct)!;
        TrackMapping mapping = null!;
        TrackUpdate? lastReported = null;

        // Says what is happening to the current track. A repeat of the last thing said is dropped,
        // because every update is a live message to the browser.
        void ReportTrack(TrackPhase phase, int? percent, string step)
        {
            var update = new TrackUpdate(mapping.Id, phase, percent);
            if (update == lastReported) return;
            lastReported = update;
            _ = NotifyAsync(transfer, step, CancellationToken.None, update);
        }

        async Task<string> PieceFileAsync(int index)
        {
            var key = (mapping.AbsFileIno, mapping.ChapterIndex);
            if (!pieceFiles.TryGetValue(key, out var pieces))
            {
                string source;
                if (chapterPaths.TryGetValue(mapping.ChapterIndex, out var chapterPath) && File.Exists(chapterPath))
                {
                    source = chapterPath;
                }
                else
                {
                    source = Path.Combine(TempDir, $"{TempFilePrefix(transfer.Id)}_track{index}.tmp");
                    ReportTrack(TrackPhase.Downloading, null, $"Downloading track {index + 1}/{mappings.Count} from Audiobookshelf…");
                    await DownloadToFileAsync(user!, transfer.AbsLibraryItemId, mapping.AbsFileIno, source, transfer, null, ct);
                }

                // Siblings need not be equal: a piece split again leaves its neighbours as they were.
                var siblings = mappings
                    .Where(m => (m.AbsFileIno, m.ChapterIndex) == key && m.PartCount == mapping.PartCount)
                    .OrderBy(m => m.PartNumber).ToList();
                var origin = siblings.Min(m => m.StartTime);
                var spans = siblings
                    .Select(m => new TrackPieceSpan(m.PartNumber!.Value, m.PartCount!.Value, m.StartTime - origin, m.EndTime - origin))
                    .ToList();
                ReportTrack(TrackPhase.Downloading, null, $"Splitting track {index + 1}/{mappings.Count} into {mapping.PartCount} parts…");
                var splitStep = $"track {index + 1}/{mappings.Count}";
                var splitting = new TrackUpdate(mapping.Id, TrackPhase.Downloading, null);
                var split = await splitter.SplitAtSpansAsync(source, spans, mapping.ChapterTitle,
                    FfmpegSteps(transfer, $"Splitting {splitStep} into {mapping.PartCount} parts", $"Re-encoding {splitStep} into {mapping.PartCount} parts", splitting), ct);
                pieces = split.Select(p => p.Path).ToList();
                pieceFiles[key] = pieces;
                DeleteFiles([source]);
            }
            return pieces[mapping.PartNumber!.Value - 1];
        }

        for (int i = 0; i < mappings.Count; i++)
        {
            // Cancel only sets a flag; without looking for it here a cancelled book keeps going
            // through every remaining track (about three minutes each at Yoto).
            await ThrowIfCancelledAsync(transfer, ct);
            mapping = mappings[i];

            if (mapping.Skipped)
            {
                logger.LogInformation("Track {Track}/{Total} is skipped at the person's request", i + 1, mappings.Count);
                transfer.ProgressPercent = UploadPhaseProgress(i + 1, mappings.Count);
                ReportTrack(TrackPhase.Skipped, null, $"Track {i + 1}/{mappings.Count} is skipped");
                continue;
            }

            if (mapping.YotoTranscodedSha256 is not null)
            {
                logger.LogInformation("Track {Track}/{Total} reached Yoto in an earlier attempt; not uploading it again",
                    i + 1, mappings.Count);
                transfer.ProgressPercent = UploadPhaseProgress(i + 1, mappings.Count);
                ReportTrack(TrackPhase.Reused, null, $"Track {i + 1}/{mappings.Count} is already on Yoto");
                continue;
            }

            // Check for existing SHA256 deduplication.
            // Scoped to the same user connection: Yoto media (yoto:#sha) is account-scoped and
            // AbsFileIno (inode) can collide across different Audiobookshelf servers.
            // The span matters too: every piece of a split file shares the file's inode.
            var existing = await db.TrackMappings
                .Where(tm => tm.AbsFileIno == mapping.AbsFileIno &&
                             tm.StartTime == mapping.StartTime &&
                             tm.EndTime == mapping.EndTime &&
                             tm.YotoTranscodedSha256 != null &&
                             tm.Id != mapping.Id &&
                             tm.CardTransfer.UserConnectionId == transfer.UserConnectionId)
                .Select(tm => new { tm.YotoTranscodedSha256, tm.TranscodedFormat, tm.TranscodedDuration, tm.TranscodedFileSize })
                .FirstOrDefaultAsync(ct);

            if (existing is not null)
            {
                logger.LogInformation("Reusing existing SHA256 for track {FileIno}", mapping.AbsFileIno);
                mapping.YotoTranscodedSha256 = existing.YotoTranscodedSha256;
                mapping.YotoTrackUrl = $"yoto:#{existing.YotoTranscodedSha256}";
                // Carried from the row this was matched against — Format especially, since a wrong
                // declared Format (not what Yoto actually transcoded) is what breaks playback.
                mapping.TranscodedFormat = existing.TranscodedFormat;
                mapping.TranscodedDuration = existing.TranscodedDuration;
                mapping.TranscodedFileSize = existing.TranscodedFileSize;
                transfer.ProgressPercent = UploadPhaseProgress(i + 1, mappings.Count);
                ReportTrack(TrackPhase.Reused, null, $"Track {i + 1}/{mappings.Count} is already on Yoto");
                continue;
            }

            // Determine source: extracted chapter file or direct download from ABS
            Stream audioStream;
            long contentLength;
            string contentType;

            if (mapping.PartNumber is not null)
            {
                var piecePath = await PieceFileAsync(i);
                audioStream = File.OpenRead(piecePath);
                contentLength = new FileInfo(piecePath).Length;
                contentType = "audio/mp4";
            }
            else if (chapterPaths.TryGetValue(mapping.ChapterIndex, out var chapterPath) && File.Exists(chapterPath))
            {
                audioStream = File.OpenRead(chapterPath);
                contentLength = new FileInfo(chapterPath).Length;
                contentType = "audio/mp4";
            }
            else
            {
                // Direct download from ABS — need to buffer to temp file for content-length
                var tempPath = Path.Combine(TempDir, $"{TempFilePrefix(transfer.Id)}_track{i}.tmp");
                ReportTrack(TrackPhase.Downloading, null, $"Downloading track {i + 1}/{mappings.Count} from Audiobookshelf…");
                contentType = await DownloadToFileAsync(user!, transfer.AbsLibraryItemId, mapping.AbsFileIno, tempPath, transfer, null, ct);
                audioStream = File.OpenRead(tempPath);
                contentLength = new FileInfo(tempPath).Length;
            }

            try
            {
                // Each track takes minutes at Yoto, so a disconnect is noticed before the next one.
                await YotoTokens.ThrowIfDisconnectedAsync(db, transfer.UserConnectionId, ct);
                var wait = new YotoTranscodeWait(
                    timeouts.TranscodeTimeoutFor(mapping.EndTime - mapping.StartTime),
                    new InlineProgress<YotoTranscodePoll>(poll =>
                        ReportStepWords(transfer, DescribeTranscodeWait(poll, i + 1, mappings.Count), lastReported)));
                YotoTranscodeResult result;
                try
                {
                    result = await yotoService.UploadAndTranscodeAsync(
                        yotoAccessToken, audioStream, contentLength, contentType,
                        new InlineProgress<int>(p =>
                        {
                            var overallProgress = 20 + (int)((i + p / 100.0) / mappings.Count * 50);
                            transfer.ProgressPercent = Math.Min(overallProgress, 70);
                            var (phase, percent) = DescribeTrackProgress(p);
                            // Best-effort live update; no DB write from the progress callback.
                            ReportTrack(phase, percent, DescribeUploadStep(p, i + 1, mappings.Count));
                        }),
                        wait, ct);
                }
                catch (YotoTranscodeTimeoutException ex)
                {
                    mapping.TranscodeFailed = true;
                    throw new TrackTranscodeFailedException(
                        FailedTracks.TranscodeTimeoutMessage(
                            i + 1, mapping, ex.Waited, FailedTracks.ActionsFor(mapping, mappings)), ex);
                }

                mapping.YotoTranscodedSha256 = result.Sha256;
                mapping.YotoTrackUrl = $"yoto:#{result.Sha256}";
                mapping.TranscodedFormat = result.Format;
                mapping.TranscodedDuration = result.Duration;
                mapping.TranscodedFileSize = result.FileSize;
                await db.SaveChangesAsync(ct);
                ReportTrack(TrackPhase.Uploaded, null, $"Track {i + 1}/{mappings.Count} is on Yoto");
            }
            finally
            {
                await audioStream.DisposeAsync();
            }
        }
    }

    /// <summary>The words for an ffmpeg run, told to <see cref="ReportStepWords"/> each time its output time advances (#241).</summary>
    private InlineProgress<FfmpegProgress> FfmpegSteps(
        CardTransfer transfer, string copying, string reencoding, TrackUpdate? track = null) =>
        new(progress => ReportStepWords(transfer, FfmpegStepText.Describe(copying, reencoding, progress), track));

    /// <summary>
    /// Every poll Yoto answers is progress for the watchdog, even when it carries no percentage: a
    /// slow transcode that is still being polled must not be failed as stalled (#233). An ffmpeg run's
    /// output time advancing counts the same way. A live message goes out only when the words change.
    /// </summary>
    private void ReportStepWords(CardTransfer transfer, string step, TrackUpdate? track)
    {
        if (step == _lastStep)
        {
            _ = heartbeat.TransferProgressedAsync(transfer.Id, step);
            return;
        }
        _ = NotifyAsync(transfer, step, CancellationToken.None, track);
    }

    /// <summary>
    /// The words while Yoto transcodes. With a percentage they are the same as the progress line's,
    /// so the two never take turns on the page; without one they say how long it has been.
    /// </summary>
    internal static string DescribeTranscodeWait(YotoTranscodePoll poll, int trackNumber, int trackCount)
    {
        if (poll.Percent is { } percent)
            return DescribeUploadStep(YotoUploadProgress.FromTranscodePercent(percent), trackNumber, trackCount);
        if (poll.Waited < TimeSpan.FromMinutes(1))
            return DescribeUploadStep(YotoUploadProgress.TranscodeStart, trackNumber, trackCount);
        return $"Waiting for Yoto to transcode track {trackNumber}/{trackCount} ({DurationText.Short(poll.Waited)})";
    }

    private static int UploadPhaseProgress(int tracksDone, int trackCount) => UploadPhaseStart + tracksDone * 50 / trackCount;

    private readonly record struct TrackUpdate(Guid TrackId, TrackPhase Phase, int? Percent);

    /// <summary>The stage a track is at, and Yoto's percentage once it is transcoding, from the track's 0-100 progress.</summary>
    internal static (TrackPhase Phase, int? Percent) DescribeTrackProgress(int trackProgress) =>
        trackProgress < YotoUploadProgress.TranscodeStart
            ? (TrackPhase.Uploading, null)
            : (TrackPhase.Transcoding, YotoUploadProgress.ToTranscodePercent(trackProgress));

    /// <summary>What to tell the person about a track: the upload is quick, so most of the time it is Yoto's transcode.</summary>
    internal static string DescribeUploadStep(int trackProgress, int trackNumber, int trackCount)
    {
        if (trackProgress < YotoUploadProgress.TranscodeStart)
            return $"Uploading track {trackNumber}/{trackCount}…";

        var transcoding = $"Transcoding track {trackNumber}/{trackCount} on Yoto…";
        return trackProgress == YotoUploadProgress.TranscodeStart
            ? transcoding
            : $"{transcoding} {YotoUploadProgress.ToTranscodePercent(trackProgress)}%";
    }

    // After this many Gemini failures in a row (not counting the daily cap, which stops generation at
    // once) the rest of the run stops asking, so a key that is out of money or a Gemini outage does not
    // cost one slow failing request per chapter.
    private const int GeminiFailuresBeforeGivingUp = 3;

    /// <summary>
    /// Finds an icon for each chapter, cheapest first: one already made for the same prompt (this run, or
    /// stored from an earlier transfer), then a good match in Yoto's public library, and only then a
    /// Gemini image. Chapters titled only by a number share one icon for the book. Each icon is saved as it
    /// is found, so a transfer that stalls or restarts keeps what it already paid for.
    /// </summary>
    internal async Task<Dictionary<int, string>> GenerateIconsAsync(
        string yotoAccessToken, UserConnection user,
        AbsBookMedia media, List<TrackMapping> mappings, CancellationToken ct)
    {
        var chapterIcons = new Dictionary<int, string>();
        var primaryGenre = media.Metadata.Genres?.FirstOrDefault();
        var bookTitle = media.Metadata.Title ?? "Unknown";

        // Reuse identical icons generated earlier in this same run — a DB query can't see
        // entities added but not yet saved, so we also track them in memory here.
        var iconsByHash = new Dictionary<string, GeneratedIcon>();
        IReadOnlyList<YotoPublicIcon>? publicIcons = null;
        var consecutiveGeminiFailures = 0;
        var geminiStopped = false;

        async Task<IReadOnlyList<YotoPublicIcon>> PublicIconsAsync() =>
            publicIcons ??= await publicIconCatalog.GetAsync(yotoAccessToken, ct);

        async Task<GeneratedIcon?> KnownIconAsync(string contentHash)
        {
            if (iconsByHash.TryGetValue(contentHash, out var inRun)) return inRun;

            // An icon stored by an earlier transfer — avoids burning Gemini quota.
            var stored = await db.GeneratedIcons
                .FirstOrDefaultAsync(g => g.UserConnectionId == user.Id &&
                                          g.ContentHash == contentHash &&
                                          g.YotoMediaId != null, ct);
            if (stored is not null) iconsByHash[contentHash] = stored;
            return stored;
        }

        GeneratedIcon PublicMatch(YotoPublicIcon match, string prompt, string contextTitle, string? contentHash) => new()
        {
            UserConnectionId = user.Id,
            Prompt = prompt,
            ContextTitle = contextTitle,
            Source = IconSource.YotoPublicLibrary,
            PublicIconId = match.MediaId,
            YotoMediaId = match.MediaId,
            YotoIconUrl = match.Url,
            ContentHash = contentHash,
            TimesUsed = 1
        };

        for (int i = 0; i < mappings.Count; i++)
        {
            var mapping = mappings[i];
            // Icons for a long book can take many minutes with no live message; the watchdog is told per icon.
            await heartbeat.TransferProgressedAsync(mapping.CardTransferId, _lastStep);

            // A chapter that is only a number has nothing to draw, so it takes the book's icon.
            var generic = ChapterIconTitles.IsGeneric(mapping.ChapterTitle);
            var subject = generic ? bookTitle : mapping.ChapterTitle;
            var prompt = generic
                ? iconService.BuildBookIconPrompt(bookTitle, primaryGenre)
                : iconService.BuildChapterIconPrompt(mapping.ChapterTitle, bookTitle, primaryGenre);
            var contentHash = ComputeContentHash(prompt);
            var contextTitle = generic ? bookTitle : $"{bookTitle} - {mapping.ChapterTitle}";

            GeneratedIcon? icon = null;
            var askedGemini = false;
            try
            {
                icon = await KnownIconAsync(contentHash);
                if (icon is not null)
                {
                    icon.TimesUsed++;
                }
                else
                {
                    var match = PublicIconMatcher.FindStrict(subject, await PublicIconsAsync());
                    if (match is not null)
                    {
                        icon = PublicMatch(match, prompt, contextTitle, contentHash);
                        db.GeneratedIcons.Add(icon);
                    }
                    else if (!geminiStopped)
                    {
                        askedGemini = true;
                        var iconBytes = generic
                            ? await iconService.GenerateBookIconAsync(bookTitle, primaryGenre, ct)
                            : await iconService.GenerateChapterIconAsync(mapping.ChapterTitle, bookTitle, primaryGenre, ct);

                        var fileName = generic
                            ? $"book_{bookTitle[..Math.Min(20, bookTitle.Length)]}.png"
                            : $"ch{i}_{mapping.ChapterTitle[..Math.Min(20, mapping.ChapterTitle.Length)]}.png";
                        var iconUpload = await yotoService.UploadCustomIconAsync(yotoAccessToken, iconBytes, fileName, ct);

                        icon = new GeneratedIcon
                        {
                            UserConnectionId = user.Id,
                            Prompt = prompt,
                            ContextTitle = contextTitle,
                            Source = IconSource.GeminiGenerated,
                            YotoMediaId = iconUpload.MediaId,
                            YotoIconUrl = iconUpload.Url,
                            ContentHash = contentHash,
                            TimesUsed = 1
                        };
                        db.GeneratedIcons.Add(icon);
                        consecutiveGeminiFailures = 0;
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Icon generation failed for chapter {Index}: {Title}", i, mapping.ChapterTitle);
                if (ex is IconQuotaExceededException
                    || (askedGemini && ++consecutiveGeminiFailures >= GeminiFailuresBeforeGivingUp))
                {
                    geminiStopped = true;
                }
            }

            icon ??= await FallbackIconAsync();
            if (icon is not null)
            {
                mapping.GeneratedIconId = icon.Id;
                chapterIcons[i] = $"yoto:#{icon.YotoMediaId}";
                // A loose match (no hash) stands in for this chapter only while Gemini may still answer; otherwise
                // one failed call would give every numbered chapter of the book the loose match.
                if (icon.ContentHash is not null || geminiStopped) iconsByHash.TryAdd(contentHash, icon);
                // Kept outside the try above: a failed save is a real error, not a chapter without an icon.
                await db.SaveChangesAsync(ct);
            }
            // else: leave the chapter without a custom icon — Yoto rejects any icon16x16 that isn't
            // a valid yoto:#{mediaId} reference, so a placeholder URL would fail the whole card.

            // When nothing could be made: the nearest public icon, however loose, then the book's own icon
            // if this run or an earlier transfer made one. A loose match is stored without a hash, so a
            // later transfer with Gemini available still generates the proper icon.
            async Task<GeneratedIcon?> FallbackIconAsync()
            {
                var loose = PublicIconMatcher.FindRelaxed(subject, await PublicIconsAsync());
                if (loose is not null)
                {
                    var fallback = PublicMatch(loose, prompt, contextTitle, contentHash: null);
                    db.GeneratedIcons.Add(fallback);
                    return fallback;
                }

                if (generic) return null;
                var bookIcon = await KnownIconAsync(ComputeContentHash(iconService.BuildBookIconPrompt(bookTitle, primaryGenre)));
                if (bookIcon is not null) bookIcon.TimesUsed++;
                return bookIcon;
            }
        }

        return chapterIcons;
    }

    internal async Task<string> CreateYotoCardAsync(
        string yotoAccessToken, CardTransfer transfer, AbsBookMetadata metadata,
        List<TrackMapping> mappings, Dictionary<int, string> chapterIcons, string? coverUrl,
        CancellationToken ct)
    {
        var chapters = new List<YotoChapter>();

        for (int i = 0; i < mappings.Count; i++)
        {
            var mapping = mappings[i];
            // Only set a display icon when we have a valid yoto:#{mediaId} reference.
            var iconRef = chapterIcons.GetValueOrDefault(i);
            var display = iconRef is not null ? new YotoDisplay(iconRef) : null;

            chapters.Add(new YotoChapter(
                Key: (i + 1).ToString("D2"),
                Title: mapping.DisplayTitle,
                Tracks:
                [
                    new YotoTrack(
                        Key: $"{(i + 1):D2}01",
                        Title: mapping.DisplayTitle,
                        TrackUrl: mapping.YotoTrackUrl ?? "",
                        // What Yoto actually transcoded to, not what we declared on upload — a mismatch
                        // (declaring "aac" for audio Yoto kept as opus) plays for a couple of seconds
                        // then fails on the device. "aac" is the fallback for a row from before this was
                        // tracked; it matches the extracted-chapter path, which historically was the only one.
                        Format: mapping.TranscodedFormat ?? "aac",
                        Type: "audio",
                        Duration: mapping.TranscodedDuration ?? (mapping.EndTime - mapping.StartTime),
                        FileSize: mapping.TranscodedFileSize ?? mapping.FileSizeBytes,
                        Channels: "stereo",
                        Display: display
                    )
                ],
                Display: display
            ));
        }

        var content = new YotoCardContent(
            Chapters: chapters.ToArray(),
            Config: new YotoCardConfig(AllowSkip: true, AllowFastForward: true, AllowRewind: true),
            PlaybackType: transfer.PlaybackType == PlaybackType.Linear ? "linear" : "interactive",
            Version: "1"
        );

        var cardTitle = metadata.Title ?? transfer.BookTitle;
        var language = MapYotoLanguage(metadata.Language);
        var cardMetadata = new YotoCardMetadata(
            Author: metadata.Authors?.FirstOrDefault()?.Name,
            Category: transfer.Category.ToString().ToLowerInvariant(),
            Description: metadata.Description ?? metadata.Subtitle ?? cardTitle,
            Genre: metadata.Genres,
            Languages: language is not null ? [language] : null,
            MinAge: transfer.EffectiveMinAge,
            MaxAge: transfer.EffectiveMaxAge,
            ReadBy: metadata.Narrators?.FirstOrDefault(),
            Cover: coverUrl is not null ? new YotoCover(coverUrl) : null
        );

        // Check if updating existing card
        var existingCardId = transfer.YotoCardId;
        if (existingCardId is null)
        {
            var existingTransfer = await db.CardTransfers
                .Where(t => t.AbsLibraryItemId == transfer.AbsLibraryItemId &&
                            t.YotoCardId != null &&
                            t.Id != transfer.Id)
                .OrderByDescending(t => t.CreatedAt)
                .FirstOrDefaultAsync(ct);

            existingCardId = existingTransfer?.YotoCardId;
        }

        return await yotoService.CreateOrUpdateCardAsync(
            yotoAccessToken, content, cardMetadata, title: cardTitle, existingCardId: existingCardId, ct: ct);
    }

    // =========================================================================
    // Helper methods
    // =========================================================================

    private static void EnsureValidConnections(UserConnection user, DateTimeOffset now)
    {
        if (!user.HasValidAbsConnection)
            throw new InvalidOperationException("No valid Audiobookshelf connection");
        if (!user.IsYotoConnected(now))
            throw new YotoNotConnectedException();
    }

    private Task<string> EnsureYotoTokenAsync(UserConnection user, CancellationToken ct) =>
        YotoTokens.EnsureValidAsync(db, yotoService, user, clock, logger, ct);

    /// <summary>
    /// Downloads the source file and returns the content type Audiobookshelf served it as, so the
    /// caller can tell Yoto the truth. It matters: ABS audiobooks are commonly m4b/m4a, ogg/opus or
    /// mp3, and Yoto's transcoder is told what it is receiving, not shown it — a wrong declared type
    /// (e.g. an ogg/opus file sent as "audio/mpeg") produced a card that Yoto played for about a
    /// second per track before moving on, because it decoded the bytes as the wrong format.
    /// </summary>
    /// <param name="progress">
    /// Called after each chunk with the bytes so far and the size Audiobookshelf announced (-1 when
    /// it gave none). Without one, each chunk only tells the watchdog.
    /// </param>
    private async Task<string> DownloadToFileAsync(
        UserConnection user, string itemId, string fileIno, string outputPath, CardTransfer transfer,
        Action<long, long>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var (sourceStream, contentLength, contentType) = await absService.DownloadAudioFileWithMetadataAsync(
            user.AudiobookshelfUrl, user.AudiobookshelfToken!, itemId, fileIno, ct);
        await using (sourceStream)
        await using (var fileStream = File.Create(outputPath))
            await IdleTimeoutCopy.CopyAsync(
                sourceStream, fileStream, timeouts.DownloadIdleTimeout, clock,
                bytes =>
                {
                    if (progress is not null) progress(bytes, contentLength);
                    else _ = heartbeat.TransferProgressedAsync(transfer.Id, _lastStep);
                }, ct);

        var fileSize = new FileInfo(outputPath).Length;
        logger.LogInformation("Downloaded {FileIno} to {Path} ({Size} bytes, {ContentType})",
            fileIno, outputPath, fileSize, contentType);
        return contentType;
    }

    /// <summary>
    /// Reports the download of a single-file book, which is fetched whole before any chapter is cut:
    /// the bar moves from <see cref="DownloadPhaseStart"/> to <see cref="CutPhaseStart"/> by bytes,
    /// and a live message goes out only when the words change, not for every chunk.
    /// </summary>
    private Action<long, long> WholeFileDownloadReporter(CardTransfer transfer) => (bytes, total) =>
    {
        var step = DescribeDownload(bytes, total);
        if (step == _lastStep)
        {
            _ = heartbeat.TransferProgressedAsync(transfer.Id, _lastStep);
            return;
        }

        if (total > 0)
            transfer.ProgressPercent = DownloadPhaseStart + (int)((CutPhaseStart - DownloadPhaseStart) * Math.Min(1.0, (double)bytes / total));
        _ = NotifyAsync(transfer, step, CancellationToken.None);
    };

    /// <summary>
    /// "Downloading audio… 45%", or the megabytes so far in tens when the size is unknown, so the
    /// words, and with them the live messages, change at most a hundred times or once per 10 MB.
    /// </summary>
    internal static string DescribeDownload(long bytes, long total)
    {
        const string downloading = "Downloading audio from Audiobookshelf…";
        if (total > 0)
            return $"{downloading} {(int)(Math.Min(1.0, (double)bytes / total) * 100)}%";
        var tens = bytes / 10_000_000 * 10;
        return tens > 0 ? $"{downloading} {tens} MB" : downloading;
    }

    /// <summary>
    /// Re-reads the transfer from the database, because Cancel and the watchdog are writes made
    /// elsewhere: another request, or another process whose token cannot reach this run.
    /// </summary>
    private async Task ThrowIfCancelledAsync(CardTransfer transfer, CancellationToken ct)
    {
        await db.Entry(transfer).ReloadAsync(ct);
        if (transfer.Status == TransferStatus.Cancelled)
            throw new TransferCancelledException();
        // Failed is written only by this run's own catch blocks, or by the watchdog.
        if (transfer.Status == TransferStatus.Failed)
            throw new TransferStalledException(transfer.ErrorMessage ?? "The transfer was stopped");
    }

    /// <summary>
    /// Resets an existing transfer for this run, unless it ended in a way only the person may undo:
    /// Completed, Cancelled, or Failed by the watchdog, a refusal or a track (#233). Hangfire runs a
    /// job again after a restart, and the watchdog may have failed the row in between. The status is
    /// the row's concurrency token, so the reset saves only if nobody wrote another status since the
    /// read; when someone did, the decision is made again on what they wrote.
    /// </summary>
    private async Task<bool> ClaimForRunAsync(CardTransfer transfer, CreateTransferRequest request, CancellationToken ct)
    {
        while (true)
        {
            if (!MayRun(transfer)) return false;

            // The track mappings stay: the ones already on Yoto are picked up again by
            // CreateTrackMappingsAsync, the rest are replaced there.
            transfer.Status = TransferStatus.Pending;
            transfer.ErrorMessage = null;
            transfer.ProgressPercent = 0;
            transfer.CompletedAt = null;
            transfer.CanAutoRetry = false;
            transfer.AllowOversized = request.AllowOversized;
            transfer.LastProgressAt = clock.GetUtcNow();
            transfer.CurrentStep = null;
            try
            {
                await db.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                var entry = db.Entry(transfer);
                await entry.ReloadAsync(ct);
                if (entry.State == EntityState.Detached) return false;
            }
        }
    }

    /// <summary>Whether a run of the job may start on the transfer as it stands.</summary>
    internal static bool MayRun(CardTransfer transfer) => transfer.Status switch
    {
        TransferStatus.Completed or TransferStatus.Cancelled => false,
        TransferStatus.Failed => transfer.CanAutoRetry,
        _ => true
    };

    /// <summary>
    /// Saves how this run ended, unless Cancel or the watchdog ended it first: their status stands,
    /// the row is reloaded with it, and this returns false.
    /// </summary>
    private async Task<bool> EndRunAsync(CardTransfer transfer, TransferStatus status, string? error, bool canAutoRetry = false)
    {
        while (true)
        {
            transfer.Status = status;
            if (error is not null) transfer.ErrorMessage = error[..Math.Min(error.Length, MaxStoredErrorLength)];
            transfer.CanAutoRetry = canAutoRetry;
            try
            {
                await db.SaveChangesAsync(CancellationToken.None);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                var entry = db.Entry(transfer);
                await entry.ReloadAsync(CancellationToken.None);
                if (entry.State == EntityState.Detached
                    || transfer.Status is TransferStatus.Failed or TransferStatus.Cancelled or TransferStatus.Completed)
                    return false;
            }
        }
    }

    /// <summary>
    /// Tells the page the status someone else ended the run with (Cancel writes it without a live
    /// message), and returns what the job is told: their Cancel or their Failed.
    /// </summary>
    private async Task<Exception> EndedElsewhereAsync(CardTransfer transfer)
    {
        logger.LogInformation("Transfer {TransferId} was ended elsewhere as {Status}", transfer.Id, transfer.Status);
        await NotifyAsync(transfer, StepLabel(transfer.Status), CancellationToken.None);
        return transfer.Status == TransferStatus.Cancelled
            ? new TransferCancelledException()
            : new TransferStalledException(transfer.ErrorMessage ?? "The transfer was stopped");
    }

    /// <summary>The watchdog's reason when it stopped this run, or null when something else ended it.</summary>
    private static string? StalledReason(TransferRuns.Run run, Exception ex) => ex switch
    {
        TransferStalledException stalled => stalled.Message,
        OperationCanceledException => run.FailureReason,
        _ => null
    };

    private async Task UpdateStatus(
        CardTransfer transfer, TransferStatus status, int progress, CancellationToken ct)
    {
        await ThrowIfCancelledAsync(transfer, ct);

        transfer.Status = status;
        transfer.ProgressPercent = progress;
        // Saved here rather than left to the heartbeat, which may skip a write made within its interval.
        transfer.CurrentStep = StepLabel(status);
        await db.SaveChangesAsync(ct);

        await NotifyAsync(transfer, StepLabel(status), ct);
    }

    private async Task NotifyAsync(CardTransfer transfer, string step, CancellationToken ct, TrackUpdate? track = null)
    {
        _lastStep = step;
        try
        {
            await notifier.SendProgressAsync(
                new TransferProgressUpdate(
                    transfer.Id, transfer.Status, transfer.ProgressPercent, step, transfer.ErrorMessage,
                    track?.TrackId, track?.Phase, track?.Percent),
                ct);
        }
        catch (Exception ex)
        {
            // Progress is best-effort; never fail a transfer because a notification didn't send.
            logger.LogDebug(ex, "Progress notification failed for transfer {TransferId}", transfer.Id);
        }

        // After the send, so a heartbeat write never reorders live messages sent without awaiting.
        // It writes at most once per interval and never throws. An ended run keeps no step.
        var ended = transfer.Status is TransferStatus.Completed or TransferStatus.Failed or TransferStatus.Cancelled;
        await heartbeat.TransferProgressedAsync(transfer.Id, ended ? null : step);
    }

    private static string StepLabel(TransferStatus status) => status switch
    {
        TransferStatus.DownloadingAudio => "Downloading audio",
        TransferStatus.UploadingToYoto => "Uploading & transcoding on Yoto",
        TransferStatus.GeneratingIcons => "Generating chapter icons",
        TransferStatus.CreatingCard => "Creating Yoto card",
        TransferStatus.Completed => "Transfer complete",
        TransferStatus.Failed => "Transfer failed",
        TransferStatus.Cancelled => "Transfer cancelled",
        _ => status.ToString()
    };

    private void CleanupTempFiles(Guid transferId)
    {
        try
        {
            // Stryker disable once Statement : without the guard GetFiles throws and the catch below logs a warning; nothing else differs
            if (!Directory.Exists(TempDir)) return;

            var files = Directory.GetFiles(TempDir, $"{TempFilePrefix(transferId)}*");
            foreach (var file in files)
            {
                File.Delete(file);
                logger.LogDebug("Cleaned up temp file: {File}", file);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to clean up temp files for transfer {TransferId}", transferId);
        }
    }

    private void DeleteFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete temp file {File}", path);
            }
        }
    }

    private static string ComputeContentHash(string input)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>
    /// Maps an Audiobookshelf language value to a Yoto-accepted code, or null to omit it.
    /// Yoto only accepts: en, en-gb, en-us, fr, fr-fr, es, es-es, es-419, de, it, zh_Hans.
    /// </summary>
    private static string? MapYotoLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return null;
        var lower = language.Trim().ToLowerInvariant();

        switch (lower)
        {
            case "en":
            case "en-gb":
            case "en-us":
            case "fr":
            case "fr-fr":
            case "es":
            case "es-es":
            case "es-419":
            case "de":
            case "it":
                return lower;
            case "zh_hans":
            case "zh-hans":
            case "zh":
                return "zh_Hans";
        }

        if (lower.StartsWith("en") || lower.Contains("english")) return "en";
        if (lower.StartsWith("fr") || lower.Contains("french")) return "fr";
        if (lower.StartsWith("es") || lower.StartsWith("spa") || lower.Contains("spanish")) return "es";
        if (lower.StartsWith("de") || lower.StartsWith("ger") || lower.StartsWith("deu") || lower.Contains("german")) return "de";
        if (lower.StartsWith("it") || lower.Contains("italian")) return "it";
        if (lower.StartsWith("zh") || lower.Contains("chinese")) return "zh_Hans";
        return null;
    }

    internal static float? ParseSequence(string? sequence)
    {
        if (string.IsNullOrEmpty(sequence)) return null;
        return float.TryParse(sequence, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var result) ? result : null;
    }

    private static TransferResponse MapToResponse(CardTransfer t) => TransferResponses.From(t);
}
