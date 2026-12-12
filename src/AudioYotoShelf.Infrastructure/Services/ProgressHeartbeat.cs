using System.Collections.Concurrent;
using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>Records that a running transfer or card send made progress, for the watchdog to read.</summary>
public interface IProgressHeartbeat
{
    /// <summary>
    /// Stores now as the transfer's <c>LastProgressAt</c>, and <paramref name="step"/> as its
    /// <c>CurrentStep</c> when given, unless they were stored less than the write interval ago.
    /// </summary>
    Task TransferProgressedAsync(Guid transferId, string? step);

    /// <summary>
    /// Stores now as the playlist's <c>LastProgressAt</c>, and <paramref name="step"/> as its
    /// <c>CurrentStep</c> when given, unless they were stored less than the write interval ago.
    /// </summary>
    Task PlaylistProgressedAsync(Guid playlistId, string? step);
}

/// <summary>
/// Writes <c>LastProgressAt</c> through a database context of its own. Progress is reported from
/// upload callbacks that are not awaited, while the job's own context may be mid-query; two
/// operations at once on one context throw.
/// </summary>
public sealed class ProgressHeartbeat(
    IServiceScopeFactory scopes,
    TransferTimeouts timeouts,
    TimeProvider clock,
    ILogger<ProgressHeartbeat> logger) : IProgressHeartbeat
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastWritten = new();

    public Task TransferProgressedAsync(Guid transferId, string? step) =>
        WriteIfDueAsync(transferId, async (db, now) =>
        {
            var transfer = await db.CardTransfers.FindAsync(transferId);
            if (transfer is null) return;
            transfer.LastProgressAt = now;
            if (step is not null) transfer.CurrentStep = StepText.Fit(step);
            await db.SaveChangesAsync();
        });

    public Task PlaylistProgressedAsync(Guid playlistId, string? step) =>
        WriteIfDueAsync(playlistId, async (db, now) =>
        {
            var playlist = await db.Playlists.FindAsync(playlistId);
            if (playlist is null) return;
            playlist.LastProgressAt = now;
            if (step is not null) playlist.CurrentStep = StepText.Fit(step);
            await db.SaveChangesAsync();
        });

    private async Task WriteIfDueAsync(Guid id, Func<AudioYotoShelfDbContext, DateTimeOffset, Task> write)
    {
        var now = clock.GetUtcNow();
        if (!Claim(id, now)) return;

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await write(scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>(), now);
        }
        catch (Exception ex)
        {
            // Best effort, like the live progress message: a missed write only brings the watchdog
            // closer, and the next progress tries again.
            _lastWritten.TryRemove(new KeyValuePair<Guid, DateTimeOffset>(id, now));
            logger.LogWarning(ex, "Could not record progress for {Id}", id);
        }
    }

    /// <summary>Takes the write slot for <paramref name="id"/> when the last write is older than the interval.</summary>
    private bool Claim(Guid id, DateTimeOffset now)
    {
        while (true)
        {
            if (!_lastWritten.TryGetValue(id, out var last))
            {
                if (_lastWritten.TryAdd(id, now))
                {
                    Prune(now);
                    return true;
                }
                continue;
            }

            if (now - last < timeouts.ProgressWriteInterval) return false;
            if (_lastWritten.TryUpdate(id, now, last)) return true;
        }
    }

    /// <summary>Forgets runs long past the stall limit, so a long-lived process does not keep one entry per transfer ever run.</summary>
    private void Prune(DateTimeOffset now)
    {
        foreach (var (id, last) in _lastWritten)
        {
            if (now - last > timeouts.StalledAfter)
                _lastWritten.TryRemove(new KeyValuePair<Guid, DateTimeOffset>(id, last));
        }
    }
}
