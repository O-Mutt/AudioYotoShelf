using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Data;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

/// <summary>
/// Split and retry (#244) replaces a failed track's row and renumbers its siblings in the same save that
/// reopens the transfer. When Cancel or the watchdog wrote the status in between, Postgres must roll the
/// whole save back, which the in-memory provider the unit tests use cannot show.
/// </summary>
public sealed class SplitFailedTrackAtomicityIntegrationTests(IntegrationTestFactory factory) : IClassFixture<IntegrationTestFactory>
{
    private static readonly AsyncLocal<Action?> OnClockRead = new();

    private sealed class HookedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            var hook = OnClockRead.Value;
            OnClockRead.Value = null;
            hook?.Invoke();
            return base.GetUtcNow();
        }
    }

    [Fact]
    public async Task ASplitWhoseStatusCheckFails_RollsBackTheNewRowsAndTheRenumbering()
    {
        var userId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        Guid failedId, siblingId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
            db.UserConnections.Add(new UserConnection { Id = userId, Username = $"user-{userId:N}", AudiobookshelfUrl = "http://abs.test" });
            db.CardTransfers.Add(new CardTransfer
            {
                Id = transferId,
                UserConnectionId = userId,
                AbsLibraryItemId = "item-1",
                BookTitle = "Book",
                AgeSuggestionReason = "test",
                Status = TransferStatus.Failed,
            });
            var sibling = new TrackMapping
            {
                CardTransferId = transferId,
                AbsFileIno = "ino-1",
                ChapterTitle = "Long",
                StartTime = 0,
                EndTime = 3000,
                PartNumber = 1,
                PartCount = 2,
                YotoTranscodedSha256 = "sha-1",
                TranscodedFormat = "opus",
            };
            var failed = new TrackMapping
            {
                CardTransferId = transferId,
                AbsFileIno = "ino-1",
                ChapterTitle = "Long",
                StartTime = 3000,
                EndTime = 6000,
                PartNumber = 2,
                PartCount = 2,
                TranscodeFailed = true,
            };
            db.TrackMappings.AddRange(sibling, failed);
            await db.SaveChangesAsync();
            (siblingId, failedId) = (sibling.Id, failed.Id);
        }

        var hooked = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(new HookedClock()))));
        FailedTrackOutcome outcome;
        using (var scope = hooked.Services.CreateScope())
        {
            var orchestrator = scope.ServiceProvider.GetRequiredService<ITransferOrchestrator>();
            // The clock is read while the row is reopened, after the rows were changed and before the save.
            OnClockRead.Value = () =>
            {
                using var other = hooked.Services.CreateScope();
                var otherDb = other.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
                otherDb.CardTransfers.Single(t => t.Id == transferId).Status = TransferStatus.Cancelled;
                otherDb.SaveChanges();
            };
            outcome = await orchestrator.ResolveFailedTrackAsync(transferId, FailedTrackAction.Split);
        }

        outcome.Should().Be(FailedTrackOutcome.NoFailedTrack);
        using var read = factory.Services.CreateScope();
        var readDb = read.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
        (await readDb.CardTransfers.AsNoTracking().SingleAsync(t => t.Id == transferId)).Status.Should().Be(TransferStatus.Cancelled);
        var rows = await readDb.TrackMappings.AsNoTracking().Where(t => t.CardTransferId == transferId).OrderBy(t => t.StartTime).ToListAsync();
        rows.Select(r => (r.Id, r.StartTime, r.EndTime, r.PartNumber, r.PartCount, r.TranscodeFailed)).Should().Equal(
            (siblingId, 0.0, 3000.0, 1, 2, false),
            (failedId, 3000.0, 6000.0, 2, 2, true));
    }
}
