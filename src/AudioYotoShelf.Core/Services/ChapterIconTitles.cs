using System.Text.RegularExpressions;

namespace AudioYotoShelf.Core.Services;

/// <summary>
/// Tells chapter titles that name something ("The Dragon's Lair") from ones that only number or
/// label a track ("Chapter 7", "Disc 1 - 03"). A numbering title says nothing an icon could show, so
/// asking for one icon per such chapter is paying for random pictures: those chapters share one
/// icon for the whole book instead.
/// </summary>
public static partial class ChapterIconTitles
{
    private static readonly HashSet<string> LabelWords =
    [
        "chapter", "chap", "ch", "track", "trk", "part", "pt", "section", "disc", "disk", "cd",
        "book", "volume", "vol", "episode", "ep", "act", "scene", "lesson", "page", "segment", "file", "story",
        // The chapter and part words of the languages books are most often numbered in besides English.
        "kapitel", "teil", "chapitre", "partie", "capítulo", "capitulo", "parte", "capitolo", "hoofdstuk", "deel",
        "глава", "часть",
    ];

    private static readonly HashSet<string> NumberWords =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
        "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety", "hundred",
        "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth",
    ];

    private static readonly HashSet<string> CreditsTitles =
        ["credits", "opening credits", "end credits", "closing credits"];

    private static readonly HashSet<string> StopWords =
    [
        "a", "an", "and", "the", "of", "to", "in", "on", "at", "for", "with", "from", "by", "into", "onto",
        "is", "are", "was", "were", "be", "been", "it", "its", "his", "her", "hers", "their", "our", "my", "your",
        "you", "we", "he", "she", "they", "them", "that", "this", "these", "those", "as", "or", "but", "not",
        "no", "so", "if", "then", "than", "out", "up", "down", "over", "under", "about", "after", "before",
        "again", "all", "who", "what", "when", "where", "how", "why", "will", "can", "has", "have", "had",
    ];

    /// <summary>
    /// True when <paramref name="title"/> has nothing to draw: blank, a bare number, a credits title, or
    /// only label words, numbers (digits, number words, roman numerals) and "of" ("Part 2 of 3").
    /// Anything with another word in it is a real title, so "Chapter 7: The Dragon's Lair" is not generic.
    /// When <paramref name="bookTitle"/> is given, its words are first removed from the start or the end
    /// of the title, so "The Hobbit - 01" is judged as "01". A title that is the book's name alone is
    /// generic too: a one-track book is titled after itself, and takes the icon a playlist stores for it.
    /// </summary>
    public static bool IsGeneric(string? title, string? bookTitle = null)
    {
        var tokens = WithoutBookTitle(Tokenize(title), Tokenize(bookTitle));
        if (tokens.Count == 0) return true;
        if (CreditsTitles.Contains(string.Join(' ', tokens))) return true;
        if (tokens.All(t => IsDigits(t) || NumberWords.Contains(t))) return true;

        // Roman numerals and single letters look like words ("mix", "I"), so they only count beside a label.
        if (!tokens.Any(LabelWords.Contains)) return false;
        return tokens.All(t =>
            LabelWords.Contains(t) || NumberWords.Contains(t) || t == "of"
            || NumberedPart().IsMatch(t) || RomanNumeral().IsMatch(t) || t.Length == 1);
    }

    private static List<string> WithoutBookTitle(List<string> tokens, List<string> book)
    {
        if (book.Count == 0 || tokens.Count < book.Count) return tokens;
        if (tokens.Take(book.Count).SequenceEqual(book)) return tokens[book.Count..];
        if (tokens.Skip(tokens.Count - book.Count).SequenceEqual(book)) return tokens[..^book.Count];
        return tokens;
    }

    /// <summary>
    /// The words of a title worth matching an icon on: lower-case, no stop words, label words, numbers or
    /// tokens under three letters, each reduced to a crude stem so "dragons" finds "dragon".
    /// </summary>
    public static IReadOnlyList<string> Keywords(string? title) =>
        Tokenize(title)
            .Where(t => t.Length >= 3 && !StopWords.Contains(t) && !LabelWords.Contains(t) && !NumberWords.Contains(t)
                        && !NumberedPart().IsMatch(t))
            .Select(Stem)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Splits any text into lower-case alphanumeric words, stemmed, for comparing against keywords.</summary>
    public static IReadOnlyList<string> StemmedWords(string? text) => Tokenize(text).Select(Stem).ToList();

    private static List<string> Tokenize(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : NonAlphanumeric().Split(AudioExtension().Replace(text.ToLowerInvariant(), "")).Where(t => t.Length > 0).ToList();

    private static string Stem(string word) =>
        word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) ? word[..^1] : word;

    private static bool IsDigits(string token) => token.All(char.IsAsciiDigit);

    // Any script's letters: with only a-z, a title such as "Дракон" has no words left and counts as blank.
    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")]
    private static partial Regex NonAlphanumeric();

    // ChapterTitleResolver falls back to the file's name, extension included.
    [GeneratedRegex(@"\.(mp3|m4a|m4b|mp4|aac|flac|ogg|oga|opus|wav|wma)\s*$")]
    private static partial Regex AudioExtension();

    // "7", "03", "1a": a number with at most one trailing letter.
    [GeneratedRegex("^[0-9]+[a-z]?$")]
    private static partial Regex NumberedPart();

    [GeneratedRegex("^(?=[ivxlcdm])m{0,3}(cm|cd|d?c{0,3})(xc|xl|l?x{0,3})(ix|iv|v?i{0,3})$")]
    private static partial Regex RomanNumeral();
}
