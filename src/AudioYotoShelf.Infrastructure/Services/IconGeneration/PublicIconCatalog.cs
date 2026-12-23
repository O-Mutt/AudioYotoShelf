using System.Text.Json;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services.IconGeneration;

/// <summary>
/// The public icon list is the same for everyone and changes rarely, so it is fetched once a day and
/// kept in the shared cache under the key <see cref="GeminiIconGenerationService.SearchPublicIconsAsync"/>
/// already reads. Nothing wrote that key before, so the search always came back empty.
/// </summary>
public class PublicIconCatalog(
    IYotoService yotoService,
    IDistributedCache cache,
    ILogger<PublicIconCatalog> logger) : IPublicIconCatalog
{
    internal static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    public async Task<IReadOnlyList<YotoPublicIcon>> GetAsync(string accessToken, CancellationToken ct = default)
    {
        try
        {
            var cached = await cache.GetStringAsync(CacheKeys.YotoPublicIcons, ct);
            if (cached is not null)
            {
                var icons = JsonSerializer.Deserialize<YotoPublicIcon[]>(cached);
                if (icons is { Length: > 0 }) return icons;
            }

            var fetched = await yotoService.GetPublicIconsAsync(accessToken, ct);
            if (fetched.Length > 0)
            {
                await cache.SetStringAsync(CacheKeys.YotoPublicIcons, JsonSerializer.Serialize(fetched),
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheTtl }, ct);
            }

            return fetched;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // A library that can't be read costs us the free matches, never the transfer.
            logger.LogWarning(ex, "Could not load Yoto's public icon library; icons will be generated instead");
            return [];
        }
    }
}
