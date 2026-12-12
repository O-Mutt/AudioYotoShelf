using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Infrastructure.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace AudioYotoShelf.IntegrationTests;

/// <summary>
/// The startup check of the watchdog (#184): an active transfer or card send whose process died long
/// ago is failed when the app starts, before Hangfire runs anything. Rows are written before the app
/// boots, as a restart finds them.
/// </summary>
public sealed class TransferWatchdogStartupTests : IAsyncLifetime
{
    private readonly IntegrationTestFactory _factory = new();

    public Task InitializeAsync() => _factory.InitializeAsync();

    public async Task DisposeAsync() => await ((IAsyncLifetime)_factory).DisposeAsync();

    [Fact]
    public async Task Startup_FailsTheActiveRowsWithNoRecentProgress_AndLeavesTheRest()
    {
        var userId = Guid.NewGuid();
        var stalled = Guid.NewGuid();
        var recent = Guid.NewGuid();
        var stalledCard = Guid.NewGuid();
        var longAgo = DateTimeOffset.UtcNow.AddHours(-2);

        await using (var db = new AudioYotoShelfDbContext(
                         new DbContextOptionsBuilder<AudioYotoShelfDbContext>().UseNpgsql(_factory.PostgresConnectionString).Options))
        {
            await db.Database.MigrateAsync();
            db.UserConnections.Add(new UserConnection { Id = userId, Username = "watchdog", AudiobookshelfUrl = "http://abs.test" });
            db.CardTransfers.AddRange(
                Transfer(stalled, userId, TransferStatus.UploadingToYoto, longAgo),
                Transfer(recent, userId, TransferStatus.UploadingToYoto, DateTimeOffset.UtcNow.AddMinutes(-5)));
            db.Playlists.Add(new Playlist
            {
                Id = stalledCard,
                UserConnectionId = userId,
                Name = "Card 1",
                Status = PlaylistStatus.Transferring,
                StatusChangedAt = longAgo,
                LastProgressAt = longAgo,
            });
            await db.SaveChangesAsync();
        }

        // Starts the app, and with it the startup check.
        using var scope = _factory.Services.CreateScope();
        var app = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();

        var transfers = await app.CardTransfers.AsNoTracking().ToDictionaryAsync(t => t.Id);
        transfers[stalled].Status.Should().Be(TransferStatus.Failed);
        transfers[stalled].ErrorMessage.Should().Be("No progress for 30 minutes");
        transfers[recent].Status.Should().Be(TransferStatus.UploadingToYoto);
        var card = await app.Playlists.AsNoTracking().SingleAsync(p => p.Id == stalledCard);
        card.Status.Should().Be(PlaylistStatus.Failed);
        card.ErrorMessage.Should().Be("No progress for 30 minutes");
    }

    private static CardTransfer Transfer(Guid id, Guid userId, TransferStatus status, DateTimeOffset lastProgressAt) => new()
    {
        Id = id,
        UserConnectionId = userId,
        AbsLibraryItemId = $"item-{id:N}",
        BookTitle = "Book",
        AgeSuggestionReason = "test",
        Status = status,
        LastProgressAt = lastProgressAt,
    };
}

/// <summary>
/// Runs the migration that adds <c>LastProgressAt</c> over a database that already holds a transfer
/// and a card, as an upgraded install has. Uses its own Postgres so it can stop at the previous migration.
/// </summary>
public sealed class LastProgressAtMigrationTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261212191241_AddCardTransferSeriesAndLibraryIds";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private AudioYotoShelfDbContext CreateContext() => new(
        new DbContextOptionsBuilder<AudioYotoShelfDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options);

    [Fact]
    public async Task Migration_OverAnExistingTransferAndCard_AddsTheColumnsAsNullAndKeepsTheRows()
    {
        var userId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        var playlistId = Guid.NewGuid();

        await using (var db = CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "UserConnections"
                    ("Id", "Username", "AudiobookshelfUrl", "DefaultMinAge", "DefaultMaxAge", "IsAdmin", "CreatedAt", "UpdatedAt")
                VALUES ({userId}, 'olduser', 'http://abs.test', 3, 10, false, now(), now())
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "CardTransfers"
                    ("Id", "UserConnectionId", "AbsLibraryItemId", "BookTitle", "AbsSeriesId", "AbsLibraryId",
                     "AgeSuggestionReason", "AgeSuggestionSource", "Category", "PlaybackType", "Status",
                     "SuggestedMinAge", "SuggestedMaxAge", "ProgressPercent", "AllowOversized", "CreatedAt", "UpdatedAt")
                VALUES ({transferId}, {userId}, 'item-old', 'Old Book', 'ser-1', 'lib-1',
                        'test', 'Default', 'Stories', 'Linear', 'UploadingToYoto',
                        3, 10, 40, false, now(), now())
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Playlists"
                    ("Id", "UserConnectionId", "Name", "Status", "DefaultGrouping", "CreatedAt", "UpdatedAt")
                VALUES ({playlistId}, {userId}, 'Old Card', 'Transferring', 'Auto', now(), now())
                """);
        }

        await using (var db = CreateContext())
        {
            await db.Database.MigrateAsync();

            (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            var transfer = await db.CardTransfers.SingleAsync(t => t.Id == transferId);
            transfer.BookTitle.Should().Be("Old Book");
            transfer.AbsSeriesId.Should().Be("ser-1");
            transfer.ProgressPercent.Should().Be(40);
            transfer.LastProgressAt.Should().BeNull();
            var playlist = await db.Playlists.SingleAsync(p => p.Id == playlistId);
            playlist.Name.Should().Be("Old Card");
            playlist.Status.Should().Be(PlaylistStatus.Transferring);
            playlist.LastProgressAt.Should().BeNull();
        }
    }
}
