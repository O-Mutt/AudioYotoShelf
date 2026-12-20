namespace AudioYotoShelf.Core.Services;

/// <summary>One piece of a track cut to the per-track limits: which piece it is, and its span of the source in seconds.</summary>
public readonly record struct TrackPieceSpan(int Part, int Count, double Start, double End);

/// <summary>How a track over the per-track limits is cut and what its pieces are called, for every kind of transfer.</summary>
public static class TrackPieces
{
    /// <summary>
    /// The shortest piece "Split and retry" cuts a failed track into. Yoto transcoded a 22-minute track in about
    /// a minute, so pieces of a few minutes are far below anything it has stalled on; going shorter only
    /// multiplies tracks (and the card's 100-track limit) for no gain.
    /// </summary>
    public const double MinimumRetryPieceSeconds = 5 * 60;

    /// <summary>
    /// Whether a track of this length can be cut into more than one piece without any being shorter than
    /// <see cref="MinimumRetryPieceSeconds"/>. A length of 0 (a file Audiobookshelf never scanned) has nothing to divide.
    /// </summary>
    public static bool CanSplitFurther(double lengthSeconds) => lengthSeconds >= 2 * MinimumRetryPieceSeconds;

    public static string Title(string title, int part, int count) => $"{title} - Part {part} of {count}";

    /// <summary>
    /// Cuts <paramref name="start"/> to <paramref name="end"/> into <paramref name="count"/> equal spans. The
    /// boundaries come from one formula, so the same track always gives the same spans: a retry recognises a
    /// piece that reached Yoto in an earlier attempt by its span.
    /// </summary>
    public static IReadOnlyList<TrackPieceSpan> Spans(double start, double end, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var length = end - start;
        double Boundary(int k) => k == count ? end : start + length * k / count;
        return Enumerable.Range(0, count)
            .Select(k => new TrackPieceSpan(k + 1, count, Boundary(k), Boundary(k + 1)))
            .ToList();
    }
}
