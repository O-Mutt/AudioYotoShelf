using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Infrastructure.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace AudioYotoShelf.IntegrationTests;

/// <summary>
/// A transfer stores the Audiobookshelf series and library IDs so the Transfers page can link the
/// series name to Series detail (#177). The API must return them, and transfers made before the
/// columns existed must survive the migration with both left null.
/// </summary>
public class TransferSeriesLinkIntegrationTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>
{
    private async Task<(HttpClient Client, Guid UserId)> ConnectAsync(string username)
    {
        factory.Abs.Username = username;
        var client = factory.CreateClient();
        var resp = await client.PostAsJsonAsync(
            "/api/auth/abs/connect", new { baseUrl = IntegrationTestFactory.AdminAbsUrl, username = "x", password = "y" });
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
        var userId = await db.UserConnections.Where(u => u.Username == username).Select(u => u.Id).SingleAsync();
        return (client, userId);
    }

    [Fact]
    public async Task Transfers_ReturnTheSeriesAndLibraryIds_AndNullForATransferWithoutThem()
    {
        var (client, userId) = await ConnectAsync("serieslinkowner");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
            db.CardTransfers.AddRange(
                new CardTransfer
                {
                    UserConnectionId = userId,
                    AbsLibraryItemId = "item-in-series",
                    BookTitle = "In a series",
                    SeriesName = "The Series",
                    AbsSeriesId = "ser-1",
                    AbsLibraryId = "lib-1",
                    AgeSuggestionReason = "test",
                },
                new CardTransfer
                {
                    UserConnectionId = userId,
                    AbsLibraryItemId = "item-older",
                    BookTitle = "Older transfer",
                    SeriesName = "The Series",
                    AgeSuggestionReason = "test",
                });
            await db.SaveChangesAsync();
        }

        var body = await client.GetFromJsonAsync<JsonElement>("/api/transfers");

        var results = body.GetProperty("results").EnumerateArray()
            .ToDictionary(r => r.GetProperty("absLibraryItemId").GetString()!);
        results["item-in-series"].GetProperty("absSeriesId").GetString().Should().Be("ser-1");
        results["item-in-series"].GetProperty("absLibraryId").GetString().Should().Be("lib-1");
        results["item-older"].GetProperty("absSeriesId").ValueKind.Should().Be(JsonValueKind.Null);
        results["item-older"].GetProperty("absLibraryId").ValueKind.Should().Be(JsonValueKind.Null);
    }
}

/// <summary>
/// Runs the migration that adds the series and library IDs over a database that already holds a
/// transfer, as an upgraded install has. Uses its own Postgres so it can stop at the previous migration.
/// </summary>
public sealed class CardTransferSeriesIdsMigrationTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261125172630_AddPlaylistStatusChangedAt";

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
    public async Task Migration_OverAnExistingTransfer_AddsTheColumnsAsNullAndKeepsTheRow()
    {
        var userId = Guid.NewGuid();
        var transferId = Guid.NewGuid();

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
                    ("Id", "UserConnectionId", "AbsLibraryItemId", "BookTitle", "SeriesName",
                     "AgeSuggestionReason", "AgeSuggestionSource", "Category", "PlaybackType", "Status",
                     "SuggestedMinAge", "SuggestedMaxAge", "ProgressPercent", "AllowOversized", "CreatedAt", "UpdatedAt")
                VALUES ({transferId}, {userId}, 'item-old', 'Old Book', 'Old Series',
                        'test', 'Default', 'Stories', 'Linear', 'Completed',
                        3, 10, 100, false, now(), now())
                """);
        }

        await using (var db = CreateContext())
        {
            await db.Database.MigrateAsync();

            (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            var transfer = await db.CardTransfers.SingleAsync(t => t.Id == transferId);
            transfer.BookTitle.Should().Be("Old Book");
            transfer.SeriesName.Should().Be("Old Series");
            transfer.AbsSeriesId.Should().BeNull();
            transfer.AbsLibraryId.Should().BeNull();
        }
    }
}
