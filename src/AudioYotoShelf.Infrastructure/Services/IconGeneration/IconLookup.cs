using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using AudioYotoShelf.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>
/// Finds the icon for a chapter or a whole book, cheapest first: one already made for the same prompt
/// (this run, or stored from an earlier transfer), then a good match in Yoto's public library, and only
/// then a Gemini image. See docs/specs/chapter-icons.md. Both transfer orchestrators use it, so a book
/// sent alone and in a playlist shares one stored icon.
/// </summary>
public class IconLookup
{
    private readonly AudioYotoShelfDbContext _db;
    private readonly IIconGenerationService _iconService;
    private readonly IYotoService _yotoService;
    private readonly IPublicIconCatalog _publicIconCatalog;
    private readonly ILogger<IconLookup> _logger;

    public IconLookup(
        AudioYotoShelfDbContext db,
        IIconGenerationService iconService,
        IYotoService yotoService,
        IPublicIconCatalog publicIconCatalog,
        ILogger<IconLookup> logger)
    {
        _db = db;
        _iconService = iconService;
        _yotoService = yotoService;
        _publicIconCatalog = publicIconCatalog;
        _logger = logger;
    }

    // After this many Gemini failures in a row (not counting the daily cap, which stops generation at
    // once) the rest of the run stops asking, so a key that is out of money or a Gemini outage does not
    // cost one slow failing request per chapter.
    private const int GeminiFailuresBeforeGivingUp = 3;

    /// <summary>
    /// Starts the lookups of one send. The run remembers what it made and whether Gemini has stopped
    /// answering, so use one for one card and not for the whole scope.
    /// </summary>
    public IconLookupRun StartRun(UserConnection user) => new(this, user);

    internal static string ComputeContentHash(string input)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    public sealed class IconLookupRun
    {
        private readonly IconLookup _owner;
        private readonly UserConnection _user;

        // A DB query can't see entities added but not yet saved, so icons made in this run are also kept here.
        private readonly Dictionary<string, GeneratedIcon> _iconsByHash = [];
        private IReadOnlyList<YotoPublicIcon>? _publicIcons;
        private int _consecutiveGeminiFailures;
        private bool _geminiStopped;

        internal IconLookupRun(IconLookup owner, UserConnection user)
        {
            _owner = owner;
            _user = user;
        }

        /// <summary>
        /// The icon for one chapter. A chapter that is only a number, or the book's name and a number, has
        /// nothing to draw, so it takes the book's icon. The icon is saved before this returns; a failed save
        /// throws. Null when nothing could be found or made.
        /// </summary>
        public Task<GeneratedIcon?> ForChapterAsync(
            string yotoAccessToken, string? bookTitle, string? genre, string chapterTitle, int chapterIndex,
            CancellationToken ct)
        {
            var book = bookTitle ?? "Unknown";
            return ChapterIconTitles.IsGeneric(chapterTitle, bookTitle)
                ? ForBookAsync(yotoAccessToken, book, genre, ct)
                : FindAsync(yotoAccessToken, new Request(
                    Generic: false, Subject: chapterTitle, BookTitle: book, Genre: genre,
                    Prompt: _owner._iconService.BuildChapterIconPrompt(chapterTitle, book, genre),
                    ContextTitle: $"{book} - {chapterTitle}",
                    FileName: $"ch{chapterIndex}_{chapterTitle[..Math.Min(20, chapterTitle.Length)]}.png"), ct);
        }

        /// <summary>The icon for a whole book, asked for from the title and genre alone.</summary>
        public Task<GeneratedIcon?> ForBookAsync(string yotoAccessToken, string bookTitle, string? genre, CancellationToken ct) =>
            FindAsync(yotoAccessToken, new Request(
                Generic: true, Subject: bookTitle, BookTitle: bookTitle, Genre: genre,
                Prompt: _owner._iconService.BuildBookIconPrompt(bookTitle, genre),
                ContextTitle: bookTitle,
                FileName: $"book_{bookTitle[..Math.Min(20, bookTitle.Length)]}.png"), ct);

        private sealed record Request(
            bool Generic, string Subject, string BookTitle, string? Genre, string Prompt, string ContextTitle, string FileName);

        private async Task<GeneratedIcon?> FindAsync(string token, Request request, CancellationToken ct)
        {
            var contentHash = ComputeContentHash(request.Prompt);

            GeneratedIcon? icon = null;
            var askedGemini = false;
            try
            {
                icon = await KnownIconAsync(contentHash, ct);
                if (icon is not null)
                {
                    icon.TimesUsed++;
                }
                else
                {
                    var match = PublicIconMatcher.FindStrict(request.Subject, await PublicIconsAsync(token, ct));
                    if (match is not null)
                    {
                        icon = PublicMatch(match, request.Prompt, request.ContextTitle, contentHash);
                        _owner._db.GeneratedIcons.Add(icon);
                    }
                    else if (!_geminiStopped)
                    {
                        askedGemini = true;
                        var iconBytes = request.Generic
                            ? await _owner._iconService.GenerateBookIconAsync(request.BookTitle, request.Genre, ct)
                            : await _owner._iconService.GenerateChapterIconAsync(request.Subject, request.BookTitle, request.Genre, ct);
                        var upload = await _owner._yotoService.UploadCustomIconAsync(token, iconBytes, request.FileName, ct);

                        icon = new GeneratedIcon
                        {
                            UserConnectionId = _user.Id,
                            Prompt = request.Prompt,
                            ContextTitle = request.ContextTitle,
                            Source = IconSource.GeminiGenerated,
                            YotoMediaId = upload.MediaId,
                            YotoIconUrl = upload.Url,
                            ContentHash = contentHash,
                            TimesUsed = 1
                        };
                        _owner._db.GeneratedIcons.Add(icon);
                        _consecutiveGeminiFailures = 0;
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _owner._logger.LogWarning(ex, "Icon generation failed for {Title}", request.ContextTitle);
                if (ex is IconQuotaExceededException
                    || (askedGemini && ++_consecutiveGeminiFailures >= GeminiFailuresBeforeGivingUp))
                {
                    _geminiStopped = true;
                }
            }

            icon ??= await FallbackIconAsync(token, request, contentHash, ct);
            if (icon is null) return null;

            // A loose match (no hash) stands in for this chapter only while Gemini may still answer; otherwise
            // one failed call would give every numbered chapter of the book the loose match.
            if (icon.ContentHash is not null || _geminiStopped) _iconsByHash.TryAdd(contentHash, icon);
            // Outside the try above: a failed save is a real error, not a chapter without an icon.
            await _owner._db.SaveChangesAsync(ct);
            return icon;
        }

        // When nothing could be made: the nearest public icon, however loose, then the book's own icon
        // if this run or an earlier transfer made one. A loose match is stored without a hash, so a
        // later transfer with Gemini available still generates the proper icon.
        private async Task<GeneratedIcon?> FallbackIconAsync(string token, Request request, string contentHash, CancellationToken ct)
        {
            var loose = PublicIconMatcher.FindRelaxed(request.Subject, await PublicIconsAsync(token, ct));
            if (loose is not null)
            {
                var fallback = PublicMatch(loose, request.Prompt, request.ContextTitle, contentHash: null);
                _owner._db.GeneratedIcons.Add(fallback);
                return fallback;
            }

            if (request.Generic) return null;
            var bookIcon = await KnownIconAsync(
                ComputeContentHash(_owner._iconService.BuildBookIconPrompt(request.BookTitle, request.Genre)), ct);
            if (bookIcon is not null) bookIcon.TimesUsed++;
            return bookIcon;
        }

        private async Task<IReadOnlyList<YotoPublicIcon>> PublicIconsAsync(string token, CancellationToken ct) =>
            _publicIcons ??= await _owner._publicIconCatalog.GetAsync(token, ct);

        private async Task<GeneratedIcon?> KnownIconAsync(string contentHash, CancellationToken ct)
        {
            if (_iconsByHash.TryGetValue(contentHash, out var inRun)) return inRun;

            // An icon stored by an earlier transfer — avoids burning Gemini quota.
            var stored = await _owner._db.GeneratedIcons
                .FirstOrDefaultAsync(g => g.UserConnectionId == _user.Id &&
                                          g.ContentHash == contentHash &&
                                          g.YotoMediaId != null, ct);
            if (stored is not null) _iconsByHash[contentHash] = stored;
            return stored;
        }

        private GeneratedIcon PublicMatch(YotoPublicIcon match, string prompt, string contextTitle, string? contentHash) => new()
        {
            UserConnectionId = _user.Id,
            Prompt = prompt,
            ContextTitle = contextTitle,
            Source = IconSource.YotoPublicLibrary,
            PublicIconId = match.MediaId,
            YotoMediaId = match.MediaId,
            YotoIconUrl = match.Url,
            ContentHash = contentHash,
            TimesUsed = 1
        };
    }
}
