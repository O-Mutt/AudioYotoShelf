using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Infrastructure.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace AudioYotoShelf.IntegrationTests;

/// <summary>
/// A transfer's status is its row's concurrency token (#233): on Postgres an update made from a stale
/// read is refused, so a run that starts cannot overwrite the watchdog's Failed or a Cancel.
/// </summary>
public sealed class TransferStatusConcurrencyIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    private AudioYotoShelfDbContext CreateContext() => new(
        new DbContextOptionsBuilder<AudioYotoShelfDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options);

    private async Task<Guid> SeedTransferAsync(TransferStatus status)
    {
        var userId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        await using var db = CreateContext();
        db.UserConnections.Add(new UserConnection { Id = userId, Username = $"user-{userId:N}", AudiobookshelfUrl = "http://abs.test" });
        db.CardTransfers.Add(new CardTransfer
        {
            Id = transferId,
            UserConnectionId = userId,
            AbsLibraryItemId = "item-1",
            BookTitle = "Book",
            AgeSuggestionReason = "test",
            Status = status,
        });
        await db.SaveChangesAsync();
        return transferId;
    }

    [Fact]
    public async Task AResetFromAStaleRead_IsRefusedAndTheWatchdogsFailedStands()
    {
        var transferId = await SeedTransferAsync(TransferStatus.UploadingToYoto);
        await using var run = CreateContext();
        var stale = await run.CardTransfers.SingleAsync(t => t.Id == transferId);

        await using (var watchdog = CreateContext())
        {
            var row = await watchdog.CardTransfers.SingleAsync(t => t.Id == transferId);
            row.Status = TransferStatus.Failed;
            row.ErrorMessage = "No progress for 30 minutes";
            await watchdog.SaveChangesAsync();
        }
        stale.Status = TransferStatus.Pending;
        stale.ErrorMessage = null;
        var act = () => run.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
        await using var read = CreateContext();
        var stored = await read.CardTransfers.AsNoTracking().SingleAsync(t => t.Id == transferId);
        (stored.Status, stored.ErrorMessage).Should().Be((TransferStatus.Failed, "No progress for 30 minutes"));
    }

    [Fact]
    public async Task AProgressWriteWhileTheStatusIsUnchanged_IsSaved()
    {
        var transferId = await SeedTransferAsync(TransferStatus.UploadingToYoto);
        await using var run = CreateContext();
        var transfer = await run.CardTransfers.SingleAsync(t => t.Id == transferId);

        await using (var heartbeat = CreateContext())
        {
            (await heartbeat.CardTransfers.SingleAsync(t => t.Id == transferId)).LastProgressAt = DateTimeOffset.UtcNow;
            await heartbeat.SaveChangesAsync();
        }
        transfer.ProgressPercent = 55;
        await run.SaveChangesAsync();

        await using var read = CreateContext();
        (await read.CardTransfers.AsNoTracking().SingleAsync(t => t.Id == transferId)).ProgressPercent.Should().Be(55);
    }
}
