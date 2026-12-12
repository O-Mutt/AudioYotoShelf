using System.Buffers;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>
/// Copies an Audiobookshelf download to disk, failing when no bytes arrive for a set time. The
/// HttpClient timeout covers only the response headers (the body is read with ResponseHeadersRead),
/// so without this a socket that stops sending holds the transfer and its Hangfire worker for good.
/// </summary>
internal static class IdleTimeoutCopy
{
    private const int BufferSize = 81920;

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="destination"/>. Calls <paramref name="copied"/>
    /// with the running byte count after each chunk.
    /// </summary>
    /// <exception cref="TimeoutException">No bytes arrived for <paramref name="idleTimeout"/>.</exception>
    public static async Task CopyAsync(
        Stream source, Stream destination, TimeSpan idleTimeout, TimeProvider clock,
        Action<long>? copied, CancellationToken ct)
    {
        using var idle = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(ct, idle.Token);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long total = 0;
            while (true)
            {
                idle.CancelAfter(idleTimeout);
                int count;
                try
                {
                    count = await source.ReadAsync(buffer.AsMemory(0, BufferSize), read.Token);
                }
                catch (OperationCanceledException) when (idle.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"The Audiobookshelf download stalled: no data arrived for {DurationText.Describe(idleTimeout)}.");
                }

                // Only the source is timed: a slow disk is not a stalled download.
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0) return;

                await destination.WriteAsync(buffer.AsMemory(0, count), ct);
                total += count;
                copied?.Invoke(total);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
