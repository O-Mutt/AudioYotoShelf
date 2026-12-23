namespace AudioYotoShelf.Core.Services;

/// <summary>
/// The day's Gemini icon allowance is used up. The transfer carries on without generating: chapters
/// fall back to a public-library icon or the book's own icon.
/// </summary>
public sealed class IconQuotaExceededException(string message) : InvalidOperationException(message);
