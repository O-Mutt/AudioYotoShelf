using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using AudioYotoShelf.Infrastructure.Caching;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services.IconGeneration;

/// <summary>
/// Decorator that wraps IIconGenerationService to count Gemini calls against a daily request cap.
/// OCP: GeminiIconGenerationService is unchanged; the cap is layered on via decoration.
/// LSP: Fully implements IIconGenerationService — consumers don't know about the wrapper.
///
/// Over the cap it throws <see cref="IconQuotaExceededException"/> and the caller falls back (a public
/// library icon, else the book's icon). The cap counts requests, not money: with a paid key it bounds
/// how many images a day can be bought, about $0.07 each, not what they cost.
/// </summary>
public class RateLimitedIconService(
    GeminiIconGenerationService inner,
    ICacheService cacheService,
    ILogger<RateLimitedIconService> logger) : IIconGenerationService
{
    /// <summary>
    /// Buffer of 10 below the 500/day free tier limit to avoid hitting it mid-batch.
    /// </summary>
    internal const int DailyLimit = 490;

    public async Task<byte[]> GenerateIconAsync(string prompt, CancellationToken ct = default)
    {
        await ThrowIfOverLimitAsync(ct);
        var result = await inner.GenerateIconAsync(prompt, ct);
        await IncrementCountAsync(ct);
        return result;
    }

    public async Task<byte[]> GenerateChapterIconAsync(
        string chapterTitle, string bookTitle, string? genre, CancellationToken ct = default)
    {
        await ThrowIfOverLimitAsync(ct);
        var result = await inner.GenerateChapterIconAsync(chapterTitle, bookTitle, genre, ct);
        await IncrementCountAsync(ct);
        return result;
    }

    public async Task<byte[]> GenerateBookIconAsync(string bookTitle, string? genre, CancellationToken ct = default)
    {
        await ThrowIfOverLimitAsync(ct);
        var result = await inner.GenerateBookIconAsync(bookTitle, genre, ct);
        await IncrementCountAsync(ct);
        return result;
    }

    private async Task ThrowIfOverLimitAsync(CancellationToken ct)
    {
        if (!await IsOverLimitAsync(ct)) return;

        logger.LogWarning("Gemini daily limit reached ({Limit}); the caller falls back to public or book icons", DailyLimit);
        throw new IconQuotaExceededException($"Gemini daily icon limit reached ({DailyLimit}).");
    }

    // Pass-through methods that don't count against Gemini quota

    public Task<byte[]> ConvertCoverToIconAsync(Stream coverImage, CancellationToken ct = default)
        => inner.ConvertCoverToIconAsync(coverImage, ct);

    public Task<YotoPublicIcon[]> SearchPublicIconsAsync(string query, int maxResults = 10, CancellationToken ct = default)
        => inner.SearchPublicIconsAsync(query, maxResults, ct);

    public string BuildChapterIconPrompt(string chapterTitle, string bookTitle, string? genre)
        => inner.BuildChapterIconPrompt(chapterTitle, bookTitle, genre);

    public string BuildBookIconPrompt(string bookTitle, string? genre)
        => inner.BuildBookIconPrompt(bookTitle, genre);

    // =========================================================================
    // Rate limit tracking via ICacheService
    // =========================================================================

    internal async Task<bool> IsOverLimitAsync(CancellationToken ct)
    {
        var count = await GetCurrentCountAsync(ct);
        return count >= DailyLimit;
    }

    internal async Task<int> GetCurrentCountAsync(CancellationToken ct)
    {
        var key = CacheKeys.GeminiDailyCount(DateOnly.FromDateTime(DateTime.UtcNow));
        var wrapper = await cacheService.GetAsync<CountWrapper>(key, ct);
        return wrapper?.Count ?? 0;
    }

    internal async Task IncrementCountAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var key = CacheKeys.GeminiDailyCount(today);
        var wrapper = await cacheService.GetAsync<CountWrapper>(key, ct);
        var newCount = (wrapper?.Count ?? 0) + 1;

        // TTL until end of day + 1 hour buffer
        var endOfDay = today.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var ttl = endOfDay - DateTime.UtcNow + TimeSpan.FromHours(1);

        await cacheService.SetAsync(key, new CountWrapper(newCount), ttl, ct);

        if (newCount >= DailyLimit - 20)
        {
            logger.LogWarning("Approaching Gemini daily limit: {Count}/{Limit}", newCount, DailyLimit);
        }
    }

    /// <summary>
    /// Wrapper class for serializing a simple int to the cache.
    /// ICacheService requires T : class.
    /// </summary>
    internal record CountWrapper(int Count);
}
