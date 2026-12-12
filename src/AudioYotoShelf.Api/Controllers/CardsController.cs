using System.Net;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Data;
using AudioYotoShelf.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AudioYotoShelf.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class CardsController(
    IYotoService yotoService,
    AudioYotoShelfDbContext db,
    TimeProvider clock,
    ILogger<CardsController> logger) : AppControllerBase
{
    /// <summary>
    /// List user's Yoto MYO cards.
    /// Tries the Yoto family library endpoint first; if it returns 403 (scope/permission
    /// mismatch is common), falls back to fetching individual card details for each card
    /// we transferred via this app.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetCards(CancellationToken ct)
    {
        var user = await db.UserConnections.FindAsync([CurrentUserConnectionId], ct);

        if (user is null)
            return Unauthorized("No valid Yoto connection");

        var (accessToken, refusal) = await TryGetYotoTokenAsync(user, ct);
        if (refusal is not null) return refusal;

        // Load our transfer records regardless — used for enrichment and as fallback
        var knownCards = await db.CardTransfers
            .Where(t => t.UserConnectionId == user.Id && t.YotoCardId != null)
            .Select(t => new { t.YotoCardId, t.BookTitle, t.BookAuthor })
            .ToListAsync(ct);

        var knownLookup = knownCards
            .DistinctBy(t => t.YotoCardId)
            .ToDictionary(t => t.YotoCardId!);

        // Attempt 1: full Yoto family library list
        YotoCard[]? allCards = null;
        try
        {
            allCards = await yotoService.GetUserCardsAsync(accessToken, ct);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            logger.LogWarning(
                "Yoto family library returned {Status} for user {Username} — falling back to per-card fetch",
                ex.StatusCode, user.Username);
        }

        if (allCards is not null)
        {
            var enriched = allCards.Select(card => new
            {
                card.CardId,
                card.Title,
                card.Metadata,
                ChapterCount = card.Content?.Chapters?.Length ?? 0,
                TrackCount = card.Content?.Chapters?.Sum(ch => ch.Tracks?.Length ?? 0) ?? 0,
                FromAudioYotoShelf = knownLookup.ContainsKey(card.CardId),
                SourceBookTitle = knownLookup.TryGetValue(card.CardId, out var tx) ? tx.BookTitle : null,
                SourceBookAuthor = knownLookup.TryGetValue(card.CardId, out var tx2) ? tx2.BookAuthor : null,
            }).ToArray();

            return Ok(enriched);
        }

        // Fallback: fetch individual card details for each card we created
        var fallback = new List<object>();
        foreach (var entry in knownLookup.Values)
        {
            try
            {
                var card = await yotoService.GetCardContentAsync(accessToken, entry.YotoCardId!, ct);
                fallback.Add(new
                {
                    card.CardId,
                    card.Title,
                    card.Metadata,
                    ChapterCount = card.Content?.Chapters?.Length ?? 0,
                    TrackCount = card.Content?.Chapters?.Sum(ch => ch.Tracks?.Length ?? 0) ?? 0,
                    FromAudioYotoShelf = true,
                    SourceBookTitle = entry.BookTitle,
                    SourceBookAuthor = entry.BookAuthor,
                });
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not fetch details for Yoto card {CardId}", entry.YotoCardId);
            }
        }

        logger.LogInformation(
            "Cards fallback: returned {Count} cards from transfer history for user {Username}",
            fallback.Count, user.Username);

        return Ok(fallback.ToArray());
    }

    /// <summary>
    /// Get full card content including chapters and tracks.
    /// </summary>
    [HttpGet("{cardId}")]
    public async Task<IActionResult> GetCard(string cardId, CancellationToken ct)
    {
        var user = await db.UserConnections.FindAsync([CurrentUserConnectionId], ct);
        if (user is null)
            return Unauthorized("No valid Yoto connection");

        var (accessToken, refusal) = await TryGetYotoTokenAsync(user, ct);
        if (refusal is not null) return refusal;

        var card = await yotoService.GetCardContentAsync(accessToken, cardId, ct);
        return Ok(card);
    }

    /// <summary>
    /// Delete a Yoto MYO card.
    /// </summary>
    [HttpDelete("{cardId}")]
    public async Task<IActionResult> DeleteCard(string cardId, CancellationToken ct)
    {
        var user = await db.UserConnections.FindAsync([CurrentUserConnectionId], ct);
        if (user is null)
            return Unauthorized("No valid Yoto connection");

        var (accessToken, refusal) = await TryGetYotoTokenAsync(user, ct);
        if (refusal is not null) return refusal;

        await yotoService.DeleteCardAsync(accessToken, cardId, ct);

        logger.LogInformation("Deleted Yoto card {CardId} for user {Username}", cardId, user.Username);

        return Ok(new { Message = "Card deleted", CardId = cardId });
    }

    // 403, not 401: the SPA treats any 401 as the end of the app session and logs the person out,
    // when only Yoto needs signing in to again. The code tells the two Yoto cases apart.
    private ObjectResult YotoNotConnected() => StatusCode(StatusCodes.Status403Forbidden,
        new { Code = "yoto_not_connected", Message = YotoTokens.NotConnectedMessage });

    private ObjectResult YotoSessionExpired() => StatusCode(StatusCodes.Status403Forbidden,
        new { Code = "yoto_session_expired", Message = YotoTokens.SessionExpiredMessage });

    /// <summary>
    /// A usable access token, refreshed first when it has expired or is about to, or the refusal to
    /// send instead. A Yoto outage during the refresh is not a reason to reconnect, so it is a 502.
    /// </summary>
    private async Task<(string AccessToken, IActionResult? Refusal)> TryGetYotoTokenAsync(
        UserConnection user, CancellationToken ct)
    {
        if (!user.IsYotoConnected(clock.GetUtcNow()))
            return ("", YotoNotConnected());

        try
        {
            return (await YotoTokens.EnsureValidAsync(db, yotoService, user, clock, logger, ct), null);
        }
        catch (YotoNotConnectedException)
        {
            return ("", YotoNotConnected());
        }
        catch (YotoSessionExpiredException)
        {
            return ("", YotoSessionExpired());
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Yoto token refresh failed for user {Username}", user.Username);
            return ("", StatusCode(StatusCodes.Status502BadGateway,
                new { Message = "Could not reach Yoto to renew your session. Try again in a minute." }));
        }
    }
}
