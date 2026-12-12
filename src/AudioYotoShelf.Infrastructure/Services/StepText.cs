namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>The stored "what is it doing now" text of a transfer or card send.</summary>
public static class StepText
{
    public const int MaxLength = 256;

    /// <summary>Cuts a step to the column's length, so a long one never fails the progress write.</summary>
    public static string? Fit(string? step) =>
        step is null || step.Length <= MaxLength ? step : step[..MaxLength];
}
