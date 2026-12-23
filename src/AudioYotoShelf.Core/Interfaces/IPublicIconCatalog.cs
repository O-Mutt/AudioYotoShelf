using AudioYotoShelf.Core.DTOs.Yoto;

namespace AudioYotoShelf.Core.Interfaces;

/// <summary>Yoto's public icon library, fetched once and kept for a day.</summary>
public interface IPublicIconCatalog
{
    /// <summary>
    /// Every public icon, or an empty list when the library cannot be read. A failure is never thrown:
    /// the caller simply has no public icons to match and generates instead.
    /// </summary>
    Task<IReadOnlyList<YotoPublicIcon>> GetAsync(string accessToken, CancellationToken ct = default);
}
