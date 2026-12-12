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

    private static string Plural(long count, string unit) => count == 1 ? $"1 {unit}" : $"{count} {unit}s";
}
