using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services.BackgroundJobs;

/// <summary>
/// Hangfire job definitions for audio transfer processing.
/// Each method is designed to be called by Hangfire's background job infrastructure.
/// </summary>
public interface ITransferJobService
{
    [Queue("transfers")]
    [AutomaticRetry(Attempts = 1, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    Task ExecuteBookTransferAsync(Guid userConnectionId, CreateTransferRequest request, Guid? transferId, CancellationToken ct);

    [Queue("transfers")]
    [AutomaticRetry(Attempts = 1, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    Task ExecuteSeriesTransferAsync(Guid userConnectionId, CreateSeriesTransferRequest request, CancellationToken ct);

    [Queue("transfers")]
    [AutomaticRetry(Attempts = 2, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    Task ExecuteRetryTransferAsync(Guid transferId, CancellationToken ct);
}

public class TransferJobService(
        ITransferOrchestrator orchestrator,
        ITransferProgressNotifier notifier,
        ILogger<TransferJobService> logger) : ITransferJobService
{
    public async Task ExecuteBookTransferAsync(
            Guid userConnectionId, CreateTransferRequest request, Guid? transferId, CancellationToken ct)
    {
        logger.LogInformation("Hangfire: Starting book transfer job for item {ItemId}",
                request.AbsLibraryItemId);

        try
        {
            var result = await orchestrator.TransferBookAsync(userConnectionId, request, transferId, ct);

            // A run can return without finishing: a transfer cancelled before this run started is
            // returned as it is. Saying Completed for it showed a cancelled transfer as done.
            if (result.Status == TransferStatus.Completed)
                await notifier.SendProgressAsync(new TransferProgressUpdate(
                        result.Id,
                        TransferStatus.Completed,
                        100,
                        "Transfer complete",
                        null
                ), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The server is stopping. Rethrown so Hangfire re-runs the job at the next start; the
            // transfer keeps its status and carries on then.
            logger.LogInformation("Hangfire: Book transfer for item {ItemId} interrupted by shutdown", request.AbsLibraryItemId);
            throw;
        }
        catch (TransferStalledException ex)
        {
            // The watchdog failed it and the row says why. A retry would reset it to Pending and hide that.
            logger.LogWarning("Hangfire: Book transfer for item {ItemId} stalled: {Reason}", request.AbsLibraryItemId, ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The person pressed Cancel, which is the transfer ending as asked. Rethrowing would make
            // Hangfire count a failure and retry it, restarting what they just cancelled. A cancelled
            // token is different (the server is stopping) and does propagate, so the job is requeued.
            logger.LogInformation("Hangfire: Book transfer for item {ItemId} was cancelled", request.AbsLibraryItemId);
        }
        catch (CardCapacityExceededException ex)
        {
            // The transfer is already marked Failed with the reason. A Hangfire retry would fetch the
            // same book and refuse it again.
            logger.LogWarning("Hangfire: Book transfer for item {ItemId} refused: {Reason}",
                    request.AbsLibraryItemId, ex.Message);
        }
        catch (TrackTranscodeFailedException ex)
        {
            // The row names the track and waits for the person to skip it or cancel. A retry would
            // upload the same track and wait as long again.
            logger.LogWarning("Hangfire: Book transfer for item {ItemId} stopped on a track: {Reason}",
                    request.AbsLibraryItemId, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Hangfire: Book transfer failed for item {ItemId}",
                    request.AbsLibraryItemId);
            throw;
        }
    }

    public async Task ExecuteSeriesTransferAsync(
            Guid userConnectionId, CreateSeriesTransferRequest request, CancellationToken ct)
    {
        logger.LogInformation("Hangfire: Starting series transfer job for series {SeriesId}",
                request.AbsSeriesId);

        try
        {
            var results = await orchestrator.TransferSeriesAsync(userConnectionId, request, ct);

            foreach (var result in results)
            {
                await notifier.SendProgressAsync(new TransferProgressUpdate(
                        result.Id,
                        result.Status,
                        result.ProgressPercent,
                        result.Status == TransferStatus.Failed ? "Not sent" : "Series transfer complete",
                        result.ErrorMessage
                ), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Hangfire: Series transfer for {SeriesId} interrupted by shutdown", request.AbsSeriesId);
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation("Hangfire: Series transfer for {SeriesId} was cancelled", request.AbsSeriesId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Hangfire: Series transfer failed for {SeriesId}",
                    request.AbsSeriesId);
            throw;
        }
    }

    public async Task ExecuteRetryTransferAsync(Guid transferId, CancellationToken ct)
    {
        logger.LogInformation("Hangfire: Retrying transfer {TransferId}", transferId);

        try
        {
            var result = await orchestrator.RetryTransferAsync(transferId, ct);

            if (result.Status == TransferStatus.Completed)
                await notifier.SendProgressAsync(new TransferProgressUpdate(
                        result.Id,
                        TransferStatus.Completed,
                        100,
                        "Retry complete",
                        null
                ), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("Hangfire: Retry of transfer {TransferId} interrupted by shutdown", transferId);
            throw;
        }
        catch (TransferStalledException ex)
        {
            logger.LogWarning("Hangfire: Retry of transfer {TransferId} stalled: {Reason}", transferId, ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation("Hangfire: Retry of transfer {TransferId} was cancelled", transferId);
        }
        catch (CardCapacityExceededException ex)
        {
            logger.LogWarning("Hangfire: Retry of transfer {TransferId} refused: {Reason}", transferId, ex.Message);
        }
        catch (TrackTranscodeFailedException ex)
        {
            logger.LogWarning("Hangfire: Retry of transfer {TransferId} stopped on a track: {Reason}", transferId, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Hangfire: Retry failed for transfer {TransferId}", transferId);
            throw;
        }
    }
}

/// <summary>
/// Hangfire job for transferring an entire playlist to a single Yoto card.
/// </summary>
public interface IPlaylistJobService
{
    [Queue("transfers")]
    [AutomaticRetry(Attempts = 1, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    Task ExecutePlaylistTransferAsync(Guid playlistId, CancellationToken ct);
}

public class PlaylistJobService(
        IPlaylistTransferOrchestrator orchestrator,
        ILogger<PlaylistJobService> logger) : IPlaylistJobService
{
    public async Task ExecutePlaylistTransferAsync(Guid playlistId, CancellationToken ct)
    {
        logger.LogInformation("Hangfire: Starting playlist transfer {PlaylistId}", playlistId);
        try
        {
            await orchestrator.TransferPlaylistAsync(playlistId, ct);
        }
        catch (TransferStalledException ex)
        {
            // The card is marked Failed with the reason; a retry would send it again unasked.
            logger.LogWarning("Hangfire: Playlist transfer {PlaylistId} stalled: {Reason}", playlistId, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Hangfire: Playlist transfer failed {PlaylistId}", playlistId);
            throw;
        }
    }
}

/// <summary>
/// Extension methods for registering Hangfire jobs in Program.cs.
/// </summary>
public static class HangfireJobRegistration
{
    public static IServiceCollection AddTransferJobs(this IServiceCollection services)
    {
        services.AddScoped<ITransferJobService, TransferJobService>();
        services.AddScoped<IPlaylistJobService, PlaylistJobService>();
        services.AddScoped<ICardSetJobService, CardSetJobService>();
        services.AddScoped<ITransferWatchdog, TransferWatchdog>();
        return services;
    }
}
