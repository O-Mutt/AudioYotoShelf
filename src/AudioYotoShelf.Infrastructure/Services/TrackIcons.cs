using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>What the API says about a track's icon, worked out from the stored row so it needs no migration.</summary>
public static class TrackIcons
{
    public const string BookIcon = "BookIcon";
    public const string YotoLibraryLoose = "YotoLibraryLoose";

    /// <summary>
    /// The <see cref="IconSource"/> name, except two cases the enum cannot tell apart: a loose public-library
    /// match (stored without a content hash, only when no icon could be made) and the book's own icon (made
    /// for the book title, not for "book - chapter").
    /// </summary>
    public static string? SourceOf(GeneratedIcon? icon, string bookTitle)
    {
        if (icon is null) return null;
        if (icon.Source == IconSource.YotoPublicLibrary && icon.ContentHash is null) return YotoLibraryLoose;
        if (icon.ContextTitle == bookTitle) return BookIcon;
        return icon.Source.ToString();
    }
}
