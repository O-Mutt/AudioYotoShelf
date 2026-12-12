using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Data;
using AudioYotoShelf.Infrastructure.Services.BackgroundJobs;
using Hangfire;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AudioYotoShelf.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class TransfersController(
    AudioYotoShelfDbContext db,
    ITransferOrchestrator orchestrator,
    IBackgroundJobClient backgroundJobs,
    ITransferProgressNotifier notifier,
    ILogger<TransfersController> logger) : AppControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetTransfers(
        [FromQuery] int page = 0, [FromQuery] int limit = 20,
        [FromQuery] TransferStatus? status = null,
        CancellationToken ct = default)
    {
        var userConnectionId = CurrentUserConnectionId;
        var query = db.CardTransfers
            .Where(t => t.UserConnectionId == userConnectionId)
            .Include(t => t.TrackMappings)
                .ThenInclude(tm => tm.GeneratedIcon)
            .OrderByDescending(t => t.CreatedAt)
            .AsQueryable();

        if (status.HasValue)
            query = query.Where(t => t.Status == status.Value);

        var total = await query.CountAsync(ct);
        var transfers = await query.Skip(page * limit).Take(limit).ToArrayAsync(ct);

        return Ok(new
        {
            Results = transfers.Select(MapToResponse).ToArray(),
            Total = total,
            Page = page,
            Limit = limit
        });
    }

    [HttpGet("detail/{transferId:guid}")]
    public async Task<IActionResult> GetTransfer(Guid transferId, CancellationToken ct)
    {
        var transfer = await db.CardTransfers
            .Include(t => t.TrackMappings)
                .ThenInclude(tm => tm.GeneratedIcon)
            .FirstOrDefaultAsync(t => t.Id == transferId, ct);

        // Treat "not yours" as "not found" so a transfer id can't be probed across accounts.
        if (transfer is null || transfer.UserConnectionId != CurrentUserConnectionId)
            return NotFound();
        return Ok(MapToResponse(transfer));
    }

    [HttpPost("book")]
    public async Task<IActionResult> TransferBook(
        [FromBody] CreateTransferRequest request,
        CancellationToken ct)
    {
        var userConnectionId = CurrentUserConnectionId;

        // Before the duplicate check, not after: the transfer row only appears when the job starts, so
        // a slow Audiobookshelf round trip between the check and the enqueue would let a second click through.
        if (!request.AllowOversized &&
            await CheckCapacityAsync(userConnectionId, request.AbsLibraryItemId, ct) is { } refusal)
            return Conflict(new { refusal.Message, refusal.Capacity });

        // Guard against duplicate transfers for the same item
        var hasActive = await db.CardTransfers.AnyAsync(
            t => t.UserConnectionId == userConnectionId
                 && t.AbsLibraryItemId == request.AbsLibraryItemId
                 && (t.Status == Core.Enums.TransferStatus.Pending
                     || t.Status == Core.Enums.TransferStatus.DownloadingAudio
                     || t.Status == Core.Enums.TransferStatus.UploadingToYoto
                     || t.Status == Core.Enums.TransferStatus.AwaitingTranscode
                     || t.Status == Core.Enums.TransferStatus.GeneratingIcons
                     || t.Status == Core.Enums.TransferStatus.CreatingCard), ct);

        if (hasActive)
            return Conflict(new { Message = "A transfer is already in progress for this book" });

        var transferId = Guid.NewGuid();
        var jobId = backgroundJobs.Enqueue<ITransferJobService>(
            svc => svc.ExecuteBookTransferAsync(userConnectionId, request, transferId, CancellationToken.None));

        logger.LogInformation("Book transfer queued: {ItemId} → Transfer {TransferId}, Job {JobId}",
            request.AbsLibraryItemId, transferId, jobId);

        await notifier.NotifyListChangedAsync(ct);
        return Accepted(new { TransferId = transferId, JobId = jobId, Message = "Transfer queued" });
    }

    [HttpPost("series")]
    public async Task<IActionResult> TransferSeries(
        [FromBody] CreateSeriesTransferRequest request,
        CancellationToken ct)
    {
        var jobId = backgroundJobs.Enqueue<ITransferJobService>(
            svc => svc.ExecuteSeriesTransferAsync(CurrentUserConnectionId, request, CancellationToken.None));

        logger.LogInformation("Series transfer queued: {SeriesId} → Job {JobId}",
            request.AbsSeriesId, jobId);

        await notifier.NotifyListChangedAsync(ct);
        // Each book is checked against the card limits by the job, not here: that needs every book's full
        // media from Audiobookshelf, and the books that fit are sent either way.
        return Accepted(new
        {
            JobId = jobId,
            Message = "Series transfer queued. A book larger than one Yoto card is not sent; " +
                      "it shows on the Transfers page as failed, with the reason."
        });
    }

    /// <summary>
    /// Phase 2: Batch transfer — enqueues one Hangfire job per book, returns batch summary.
    /// ISP: BatchTransferRequest is its own DTO, not overloading CreateTransferRequest.
    /// </summary>
    [HttpPost("batch")]
    public async Task<IActionResult> TransferBatch(
        [FromBody] BatchTransferRequest request,
        CancellationToken ct)
    {
        var userConnectionId = CurrentUserConnectionId;
        var jobIds = new List<string>();
        foreach (var itemId in request.AbsLibraryItemIds)
        {
            var bookRequest = new CreateTransferRequest(
                AbsLibraryItemId: itemId,
                Category: request.Category,
                PlaybackType: request.PlaybackType,
                OverrideMinAge: request.OverrideMinAge,
                OverrideMaxAge: request.OverrideMaxAge
            );
            var transferId = Guid.NewGuid();
            var jobId = backgroundJobs.Enqueue<ITransferJobService>(
                svc => svc.ExecuteBookTransferAsync(userConnectionId, bookRequest, transferId, CancellationToken.None));
            jobIds.Add(jobId);
        }

        logger.LogInformation("Batch transfer queued: {Count} books → {JobCount} jobs",
            request.AbsLibraryItemIds.Length, jobIds.Count);

        var batchId = Guid.NewGuid().ToString("N")[..12];
        await notifier.NotifyListChangedAsync(ct);
        return Accepted(new BatchTransferResponse(batchId, request.AbsLibraryItemIds.Length, jobIds.Count, jobIds.ToArray()));
    }

    [HttpPost("retry/{transferId:guid}")]
    public async Task<IActionResult> RetryTransfer(Guid transferId, CancellationToken ct)
    {
        if (!await OwnsTransferAsync(transferId, ct)) return NotFound();

        var jobId = backgroundJobs.Enqueue<ITransferJobService>(
            svc => svc.ExecuteRetryTransferAsync(transferId, CancellationToken.None));

        return Accepted(new { JobId = jobId, Message = "Retry queued" });
    }

    [HttpPost("cancel/{transferId:guid}")]
    public async Task<IActionResult> CancelTransfer(Guid transferId, CancellationToken ct)
    {
        if (!await OwnsTransferAsync(transferId, ct)) return NotFound();

        await orchestrator.CancelTransferAsync(transferId, ct);
        return Ok(new { Message = "Transfer cancelled" });
    }

    [HttpDelete("{transferId:guid}")]
    public async Task<IActionResult> DeleteTransfer(Guid transferId, CancellationToken ct)
    {
        var transfer = await db.CardTransfers
            .Include(t => t.TrackMappings)
            .FirstOrDefaultAsync(t => t.Id == transferId, ct);

        if (transfer is null || transfer.UserConnectionId != CurrentUserConnectionId)
            return NotFound();

        if (transfer.Status is not (Core.Enums.TransferStatus.Completed
            or Core.Enums.TransferStatus.Failed
            or Core.Enums.TransferStatus.Cancelled))
            return Conflict(new { Message = "Can only delete completed, failed, or cancelled transfers" });

        db.TrackMappings.RemoveRange(transfer.TrackMappings);
        db.CardTransfers.Remove(transfer);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Deleted transfer {TransferId} ({BookTitle})", transferId, transfer.BookTitle);
        return Ok(new { Message = "Transfer deleted" });
    }

    /// <summary>Clears (removes the records for) all completed transfers for a user. Yoto cards are untouched.</summary>
    [HttpDelete("completed")]
    public async Task<IActionResult> ClearCompleted(CancellationToken ct)
    {
        var userConnectionId = CurrentUserConnectionId;
        var completed = await db.CardTransfers
            .Where(t => t.UserConnectionId == userConnectionId && t.Status == Core.Enums.TransferStatus.Completed)
            .Include(t => t.TrackMappings)
            .ToListAsync(ct);

        foreach (var transfer in completed)
            db.TrackMappings.RemoveRange(transfer.TrackMappings);
        db.CardTransfers.RemoveRange(completed);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Cleared {Count} completed transfers for user {UserId}", completed.Count, userConnectionId);
        return Ok(new { Cleared = completed.Count });
    }

    /// <summary>
    /// How long the pre-queue check may wait on Audiobookshelf. Its HTTP client allows minutes (for
    /// downloads), which would hold the request open; past this the job does the check instead.
    /// </summary>
    internal TimeSpan CapacityCheckTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Why the book can't go on one card, or null when it fits or could not be checked. A failed or
    /// slow check still queues the transfer: the job checks again before downloading, and records the
    /// failure if Audiobookshelf is unreachable there too.
    /// </summary>
    private async Task<CapacityRefusal?> CheckCapacityAsync(Guid userConnectionId, string itemId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(CapacityCheckTimeout);
        try
        {
            return await orchestrator.CheckBookCapacityAsync(userConnectionId, itemId, timeout.Token);
        }
        // An HttpClient timeout is an OperationCanceledException too; only the caller going away propagates.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not check card capacity for {ItemId} before queueing", itemId);
            return null;
        }
    }

    /// <summary>True when the transfer exists and belongs to the authenticated connection.</summary>
    private async Task<bool> OwnsTransferAsync(Guid transferId, CancellationToken ct)
    {
        var owner = await db.CardTransfers
            .Where(t => t.Id == transferId)
            .Select(t => (Guid?)t.UserConnectionId)
            .FirstOrDefaultAsync(ct);
        return owner is not null && owner == CurrentUserConnectionId;
    }

    private static TransferResponse MapToResponse(Core.Entities.CardTransfer t) => new(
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
            tm.GeneratedIcon?.YotoIconUrl)).ToArray(),
        t.AbsSeriesId,
        t.AbsLibraryId,
        t.CurrentStep,
        t.LastProgressAt
    );
}
