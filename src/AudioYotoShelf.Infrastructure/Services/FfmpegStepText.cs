using System.Globalization;
using AudioYotoShelf.Core.Interfaces;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>The words for what a running ffmpeg is doing, shown on the Transfers page.</summary>
public static class FfmpegStepText
{
    // A live message goes out each time the words change, so the percent moves in steps rather than per update.
    private const int PercentStep = 5;

    /// <summary>
    /// <paramref name="copying"/> or <paramref name="reencoding"/>, by what the run does, followed by how far
    /// it got when that is known: "Re-encoding track 2/23 (35%)".
    /// </summary>
    public static string Describe(string copying, string reencoding, FfmpegProgress progress)
    {
        var words = progress.Reencoding ? reencoding : copying;
        if (progress.Fraction is not { } fraction) return words;

        var percent = (int)Math.Clamp(fraction * 100, 0, 100) / PercentStep * PercentStep;
        return string.Create(CultureInfo.InvariantCulture, $"{words} ({percent}%)");
    }
}
