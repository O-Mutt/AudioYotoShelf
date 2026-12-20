namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>Writes a configured limit the way a person reads it in an error message: "2 minutes", not "00:02:00".</summary>
internal static class DurationText
{
    public static string Describe(TimeSpan span)
    {
        if (span >= TimeSpan.FromHours(1) && span.Ticks % TimeSpan.TicksPerHour == 0)
            return Plural((long)span.TotalHours, "hour");
        if (span >= TimeSpan.FromMinutes(1) && span.Ticks % TimeSpan.TicksPerMinute == 0)
            return Plural((long)span.TotalMinutes, "minute");
        return Plural((long)Math.Max(1, Math.Round(span.TotalSeconds)), "second");
    }

    /// <summary>
    /// A length in the words of a progress line or a track's size: "29 h", "1 h 5 min", "22 min",
    /// "40 s". Cut to whole minutes from a minute up, so a line that shows it changes once a minute.
    /// </summary>
    public static string Short(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1)) return $"{(long)Math.Max(0, Math.Round(span.TotalSeconds))} s";
        var hours = (long)span.TotalHours;
        var minutes = span.Minutes;
        if (hours == 0) return $"{(long)span.TotalMinutes} min";
        return minutes == 0 ? $"{hours} h" : $"{hours} h {minutes} min";
    }

    private static string Plural(long count, string unit) => count == 1 ? $"1 {unit}" : $"{count} {unit}s";
}
