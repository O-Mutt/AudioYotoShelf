using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.Logging;

namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>The person has no stored Yoto connection, because they never connected or they disconnected.</summary>
public sealed class YotoNotConnectedException() : InvalidOperationException(YotoTokens.NotConnectedMessage);

/// <summary>
/// Shared Yoto access-token freshness logic. Refreshes (and persists) the token when it is
/// missing or within five minutes of expiry. Centralized so the transfer orchestrators and
/// controllers don't each reimplement it.
/// </summary>
public static class YotoTokens
{
    public const string NotConnectedMessage = "Yoto is not connected. Connect Yoto in Settings, then try again.";

    public static async Task<string> EnsureValidAsync(
        AudioYotoShelfDbContext db, IYotoService yotoService, UserConnection user,
        ILogger logger, CancellationToken ct)
    {
        await SyncStoredTokensAsync(db, user, ct);

        // Stryker disable once Equality : `>=` vs `>` differs only when the expiry equals the tick five minutes from now, which no test can pin
        if (user.YotoTokenExpiresAt.HasValue &&
            user.YotoTokenExpiresAt.Value >= DateTimeOffset.UtcNow.AddMinutes(5))
        {
            return user.YotoAccessToken!;
        }

        logger.LogInformation("Refreshing Yoto token for user {Username} (expiry: {Expiry})",
            user.Username, user.YotoTokenExpiresAt?.ToString() ?? "null");

        var newToken = await yotoService.RefreshTokenAsync(user.YotoRefreshToken!, ct);
        user.YotoAccessToken = newToken.AccessToken;
        user.YotoRefreshToken = newToken.RefreshToken ?? user.YotoRefreshToken;
        user.YotoTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(newToken.ExpiresIn);
        await db.SaveChangesAsync(ct);
        return newToken.AccessToken;
    }

    /// <summary>
    /// Stops a long run between Yoto steps once the person has disconnected Yoto. Cheaper than
    /// <see cref="EnsureValidAsync"/>, and leaves the token the run holds alone.
    /// </summary>
    public static async Task ThrowIfDisconnectedAsync(AudioYotoShelfDbContext db, Guid userConnectionId, CancellationToken ct)
    {
        var isConnected = await db.UserConnections.AsNoTracking()
            .AnyAsync(u => u.Id == userConnectionId && u.YotoRefreshToken != null && u.YotoRefreshToken != "", ct);
        if (!isConnected)
            throw new YotoNotConnectedException();
    }

    /// <summary>
    /// Forgets the person's Yoto tokens and any authorization in flight. Cards already on Yoto,
    /// transfers and card sets are left alone. A run that is under way fails at its next Yoto step.
    /// </summary>
    public static async Task DisconnectAsync(AudioYotoShelfDbContext db, UserConnection user, CancellationToken ct)
    {
        user.YotoAccessToken = null;
        user.YotoRefreshToken = null;
        user.YotoTokenExpiresAt = null;
        user.YotoDeviceCode = null;
        user.YotoPkceVerifier = null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A transfer loads the person once and runs for many minutes. Reading the Yoto columns again
    /// before each Yoto step lets a disconnect stop it, and keeps a refresh here from writing the
    /// old tokens back over the disconnect.
    /// </summary>
    private static async Task SyncStoredTokensAsync(AudioYotoShelfDbContext db, UserConnection user, CancellationToken ct)
    {
        var stored = await db.UserConnections.AsNoTracking()
            .Where(u => u.Id == user.Id)
            .Select(u => new { u.YotoAccessToken, u.YotoRefreshToken, u.YotoTokenExpiresAt })
            .FirstOrDefaultAsync(ct);

        if (string.IsNullOrEmpty(stored?.YotoRefreshToken))
            throw new YotoNotConnectedException();

        var entry = db.Entry(user);
        SetStored(entry.Property(u => u.YotoAccessToken), stored.YotoAccessToken);
        SetStored(entry.Property(u => u.YotoRefreshToken), stored.YotoRefreshToken);
        SetStored(entry.Property(u => u.YotoTokenExpiresAt), stored.YotoTokenExpiresAt);
    }

    // Both values, so a tracked entity does not save the stored value back as a change.
    private static void SetStored<T>(PropertyEntry<UserConnection, T> property, T value)
    {
        property.CurrentValue = value;
        if (property.EntityEntry.State == EntityState.Detached) return;
        property.OriginalValue = value;
        property.IsModified = false;
    }
}
