using AudioYotoShelf.Core.DTOs.Yoto;

namespace AudioYotoShelf.Core.Services;

/// <summary>
/// Picks an icon from Yoto's public library for a chapter or book title, so a good match costs nothing
/// instead of a Gemini image. Two named rules: <see cref="FindStrict"/> is what we accept in place of
/// generating; <see cref="FindRelaxed"/> is the best-effort pick used only when generating is not possible.
/// </summary>
public static class PublicIconMatcher
{
    // A title word found in the icon's title is strong evidence (the icon is named for it); a word found
    // only in its tags is weak, so strict wants two of those.
    private const int TitleHitScore = 2;
    private const int TagHitScore = 1;

    public const int StrictMinimumScore = 2;
    public const int RelaxedMinimumScore = 1;

    /// <summary>
    /// Strict also needs the icon to cover at least this share of the title's keywords, so "The Dragon's
    /// Lair" takes a dragon icon (1 of 2) but "Mr Dursley's Bad Day" does not take one called "Day" (1 of 3).
    /// </summary>
    public const double StrictMinimumCoverage = 0.5;

    // Yoto rejects the whole card when an icon16x16 is not "yoto:#" plus a media id of exactly this length,
    // so an icon without a well-formed id is never offered.
    public const int YotoMediaIdLength = 43;

    public static YotoPublicIcon? FindStrict(string? title, IReadOnlyList<YotoPublicIcon> icons) =>
        Find(title, icons, StrictMinimumScore, StrictMinimumCoverage);

    public static YotoPublicIcon? FindRelaxed(string? title, IReadOnlyList<YotoPublicIcon> icons) =>
        Find(title, icons, RelaxedMinimumScore, 0);

    private static YotoPublicIcon? Find(
        string? title, IReadOnlyList<YotoPublicIcon> icons, int minimumScore, double minimumCoverage)
    {
        var keywords = ChapterIconTitles.Keywords(title);
        if (keywords.Count == 0) return null;

        YotoPublicIcon? best = null;
        var bestScore = 0;
        var bestTitleWords = int.MaxValue;
        foreach (var icon in icons)
        {
            if (icon.MediaId is not { Length: YotoMediaIdLength }) continue;

            var titleWords = ChapterIconTitles.StemmedWords(icon.Title);
            var tagWords = (icon.PublicTags ?? []).SelectMany(t => ChapterIconTitles.StemmedWords(t)).ToHashSet(StringComparer.Ordinal);

            var score = 0;
            var covered = 0;
            foreach (var keyword in keywords)
            {
                if (titleWords.Contains(keyword)) { score += TitleHitScore; covered++; }
                else if (tagWords.Contains(keyword)) { score += TagHitScore; covered++; }
            }

            if (score < minimumScore || (double)covered / keywords.Count < minimumCoverage) continue;

            // Highest score wins; among equals the icon with the shorter title, the more specific one.
            if (score > bestScore || (score == bestScore && titleWords.Count < bestTitleWords))
            {
                best = icon;
                bestScore = score;
                bestTitleWords = titleWords.Count;
            }
        }

        return best;
    }
}
