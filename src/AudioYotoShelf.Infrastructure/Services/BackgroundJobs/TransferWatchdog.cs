using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.DTOs.CardSet;
using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Data;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services.BackgroundJobs;

/// <summary>
/// Fails transfers and card sends that stopped making progress. Without it a job that hangs, or
/// whose process died without Hangfire running it again, stays "Downloading" or "Sending" for good.
/// </summary>
public interface ITransferWatchdog
{
    /// <summary>The recurring job's ID, so it is registered once and can be found in the dashboard.</summary>
    const string RecurringJobId = "transfer-watchdog";

    /// <summary>
    /// The queue only the maintenance server works. The two transfer workers can both be held by
    /// hung transfers, which is exactly when this job has to run.
    /// </summary>
    const string Queue = "maintenance";

    /// <summary>
    /// Marks every active transfer and card send whose last progress is older than
    /// <see cref="TransferTimeouts.StalledAfter"/> as Failed, and interrupts its run if it is in this
    /// process. Returns how many it failed.
    /// </summary>
    [Queue(Queue)]
    [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    Task<int> FailStalledAsync(CancellationToken ct);
}

public class TransferWatchdog(
    AudioYotoShelfDbContext db,
    TransferRuns runs,
    TransferTimeouts timeouts,
    TimeProvider clock,
    ITransferProgressNotifier transferNotifier,
    ICardSetProgressNotifier cardSetNotifier,
    ILogger<TransferWatchdog> logger) : ITransferWatchdog
{
    /// <summary>Statuses of a transfer a worker is running. Pending is left out: it may be waiting its turn in the queue.</summary>
    internal static readonly TransferStatus[] ActiveTransferStatuses =
    [
        TransferStatus.DownloadingAudio,
        TransferStatus.UploadingToYoto,
        TransferStatus.AwaitingTranscode,
        TransferStatus.GeneratingIcons,
        TransferStatus.CreatingCard,
    ];

    public async Task<int> FailStalledAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow() - timeouts.StalledAfter;
        var reason = $"No progress for {DurationText.Describe(timeouts.StalledAfter)}";

        // A row from before LastProgressAt existed has none; its last write is the best guess.
        var transfers = await db.CardTransfers
            .Where(t => ActiveTransferStatuses.Contains(t.Status) && (t.LastProgressAt ?? t.UpdatedAt) < cutoff)
            .ToListAsync(ct);
        var cards = await db.Playlists
            .Where(p => p.Status == PlaylistStatus.Transferring
                        && (p.LastProgressAt ?? p.StatusChangedAt ?? p.UpdatedAt) < cutoff)
            .ToListAsync(ct);

        if (transfers.Count == 0 && cards.Count == 0) return 0;

        // One save per transfer: the status is the row's concurrency token, and a run that moved on
        // after the query read its row is not stalled; only that row's save is refused.
        var failedTransfers = new List<CardTransfer>();
        foreach (var transfer in transfers)
        {
            transfer.Status = TransferStatus.Failed;
            transfer.ErrorMessage = reason;
            transfer.CanAutoRetry = false;
            try
            {
                await db.SaveChangesAsync(ct);
                failedTransfers.Add(transfer);
            }
            catch (DbUpdateConcurrencyException)
            {
                await db.Entry(transfer).ReloadAsync(ct);
            }
        }
        foreach (var card in cards)
        {
            card.Status = PlaylistStatus.Failed;
            card.ErrorMessage = reason;
        }
        await db.SaveChangesAsync(ct);

        // After the save: an interrupted run must find its row already Failed with the reason.
        foreach (var transfer in failedTransfers)
        {
            logger.LogWarning("Watchdog: transfer {TransferId} ({Title}) failed: {Reason}", transfer.Id, transfer.BookTitle, reason);
            runs.Fail(transfer.Id, reason);
            await NotifyAsync(() => transferNotifier.SendProgressAsync(new TransferProgressUpdate(
                transfer.Id, TransferStatus.Failed, transfer.ProgressPercent, "Transfer failed", reason), CancellationToken.None));
        }
        foreach (var card in cards)
        {
            logger.LogWarning("Watchdog: card send {PlaylistId} ({Name}) failed: {Reason}", card.Id, card.Name, reason);
            runs.Fail(card.Id, reason);
            if (card.CardSetId is { } cardSetId)
                await NotifyAsync(() => cardSetNotifier.CardChangedAsync(new CardSetProgressUpdate(
                    cardSetId, card.Id, card.SetIndex, PlaylistStatus.Failed, reason)));
        }
        if (cards.Count > 0)
            await NotifyAsync(() => cardSetNotifier.SendsChangedAsync(CancellationToken.None));

        return failedTransfers.Count + cards.Count;
    }

    /// <summary>Best effort: a page that misses the message still reads the Failed row on its next load.</summary>
    private async Task NotifyAsync(Func<Task> send)
    {
        try
        {
            await send();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Watchdog: could not push a status change");
        }
    }
}
