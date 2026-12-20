using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.DTOs.CardSet;
using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Services.BackgroundJobs;
using AudioYotoShelf.Infrastructure.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

/// <summary>
/// A transfer or card send that stops reporting is failed after the limit, by the recurring job and
/// by the same check at startup (#184). The clock is fake: rows are dated relative to it.
/// </summary>
public sealed class TransferWatchdogTests : IDisposable
{
    private readonly InMemoryDbFixture _dbFixture = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
    private readonly TransferRuns _runs = new();
    private readonly Mock<ITransferProgressNotifier> _transferNotifier = new();
    private readonly Mock<ICardSetProgressNotifier> _cardSetNotifier = new();
    private readonly TransferWatchdog _sut;

    public TransferWatchdogTests()
    {
        _sut = new TransferWatchdog(
            _dbFixture.DbContext, _runs, new TransferTimeouts(), _clock,
            _transferNotifier.Object, _cardSetNotifier.Object, NullLogger<TransferWatchdog>.Instance);
    }

    public void Dispose() => _dbFixture.Dispose();

    private DateTimeOffset MinutesAgo(double minutes) => _clock.GetUtcNow().AddMinutes(-minutes);

    private async Task<CardTransfer> SeedTransferAsync(TransferStatus status, DateTimeOffset? lastProgressAt, DateTimeOffset? updatedAt = null)
    {
        var transfer = TestData.CreateCardTransfer(status: status);
        transfer.LastProgressAt = lastProgressAt;
        transfer.UpdatedAt = updatedAt ?? _clock.GetUtcNow();
        transfer.ProgressPercent = 42;
        _dbFixture.DbContext.CardTransfers.Add(transfer);
        await _dbFixture.DbContext.SaveChangesAsync();
        return transfer;
    }

    private async Task<Playlist> SeedCardAsync(PlaylistStatus status, DateTimeOffset? lastProgressAt, Guid? cardSetId = null)
    {
        var card = new Playlist
        {
            UserConnectionId = Guid.NewGuid(),
            Name = "Series · Card 1",
            Status = status,
            LastProgressAt = lastProgressAt,
            StatusChangedAt = lastProgressAt,
            UpdatedAt = lastProgressAt ?? _clock.GetUtcNow(),
            CardSetId = cardSetId,
            SetIndex = cardSetId is null ? null : 0,
        };
        _dbFixture.DbContext.Playlists.Add(card);
        await _dbFixture.DbContext.SaveChangesAsync();
        return card;
    }

    private async Task<CardTransfer> ReadTransferAsync(Guid id)
    {
        await using var db = _dbFixture.NewContext();
        return await db.CardTransfers.SingleAsync(t => t.Id == id);
    }

    private async Task<Playlist> ReadCardAsync(Guid id)
    {
        await using var db = _dbFixture.NewContext();
        return await db.Playlists.SingleAsync(p => p.Id == id);
    }

    [Theory]
    [InlineData(TransferStatus.DownloadingAudio)]
    [InlineData(TransferStatus.UploadingToYoto)]
    [InlineData(TransferStatus.AwaitingTranscode)]
    [InlineData(TransferStatus.GeneratingIcons)]
    [InlineData(TransferStatus.CreatingCard)]
    public async Task AnActiveTransferWithNoProgressForThirtyMinutes_IsFailedWithTheReason(TransferStatus status)
    {
        var transfer = await SeedTransferAsync(status, MinutesAgo(31));

        (await _sut.FailStalledAsync(CancellationToken.None)).Should().Be(1);

        var saved = await ReadTransferAsync(transfer.Id);
        saved.Status.Should().Be(TransferStatus.Failed);
        saved.ErrorMessage.Should().Be("No progress for 30 minutes");
        _transferNotifier.Verify(n => n.SendProgressAsync(
            new TransferProgressUpdate(transfer.Id, TransferStatus.Failed, 42, "Transfer failed", "No progress for 30 minutes"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnActiveTransferThatProgressedRecently_IsLeftRunning()
    {
        var transfer = await SeedTransferAsync(TransferStatus.UploadingToYoto, MinutesAgo(29));

        (await _sut.FailStalledAsync(CancellationToken.None)).Should().Be(0);

        (await ReadTransferAsync(transfer.Id)).Status.Should().Be(TransferStatus.UploadingToYoto);
    }

    [Theory]
    [InlineData(TransferStatus.Pending)] // may be waiting its turn behind other jobs
    [InlineData(TransferStatus.Completed)]
    [InlineData(TransferStatus.Failed)]
    [InlineData(TransferStatus.Cancelled)]
    public async Task ATransferNotRunning_IsLeftAlone(TransferStatus status)
    {
        var transfer = await SeedTransferAsync(status, MinutesAgo(120));

        await _sut.FailStalledAsync(CancellationToken.None);

        var saved = await ReadTransferAsync(transfer.Id);
        saved.Status.Should().Be(status);
        saved.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task AnActiveTransferFromBeforeTheColumnExisted_IsJudgedByItsLastWrite()
    {
        var stale = await SeedTransferAsync(TransferStatus.DownloadingAudio, lastProgressAt: null, updatedAt: MinutesAgo(45));
        var fresh = await SeedTransferAsync(TransferStatus.DownloadingAudio, lastProgressAt: null, updatedAt: MinutesAgo(5));

        await _sut.FailStalledAsync(CancellationToken.None);

        (await ReadTransferAsync(stale.Id)).Status.Should().Be(TransferStatus.Failed);
        (await ReadTransferAsync(fresh.Id)).Status.Should().Be(TransferStatus.DownloadingAudio);
    }

    [Fact]
    public async Task AStalledTransferRunningHere_IsInterruptedWithTheReason()
    {
        // Failing the row alone leaves the hung job holding its Hangfire worker.
        var transfer = await SeedTransferAsync(TransferStatus.DownloadingAudio, MinutesAgo(31));
        using var run = _runs.Start(transfer.Id, CancellationToken.None);

        await _sut.FailStalledAsync(CancellationToken.None);

        run.Token.IsCancellationRequested.Should().BeTrue();
        run.FailureReason.Should().Be("No progress for 30 minutes");
    }

    [Fact]
    public async Task ACardSendWithNoProgressForThirtyMinutes_IsFailedAndItsSetIsTold()
    {
        var cardSetId = Guid.NewGuid();
        var card = await SeedCardAsync(PlaylistStatus.Transferring, MinutesAgo(31), cardSetId);
        using var run = _runs.Start(card.Id, CancellationToken.None);

        (await _sut.FailStalledAsync(CancellationToken.None)).Should().Be(1);

        var saved = await ReadCardAsync(card.Id);
        saved.Status.Should().Be(PlaylistStatus.Failed);
        saved.ErrorMessage.Should().Be("No progress for 30 minutes");
        run.FailureReason.Should().Be("No progress for 30 minutes");
        _cardSetNotifier.Verify(n => n.CardChangedAsync(
            new CardSetProgressUpdate(cardSetId, card.Id, 0, PlaylistStatus.Failed, "No progress for 30 minutes"),
            It.IsAny<CancellationToken>()), Times.Once);
        _cardSetNotifier.Verify(n => n.SendsChangedAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(PlaylistStatus.Queued)] // waiting for a worker, not stalled
    [InlineData(PlaylistStatus.Draft)]
    [InlineData(PlaylistStatus.Transferred)]
    public async Task ACardNotBeingSent_IsLeftAlone(PlaylistStatus status)
    {
        var card = await SeedCardAsync(status, MinutesAgo(120));

        await _sut.FailStalledAsync(CancellationToken.None);

        (await ReadCardAsync(card.Id)).Status.Should().Be(status);
    }

    [Fact]
    public async Task ACardSendThatProgressedRecently_IsLeftRunning()
    {
        var card = await SeedCardAsync(PlaylistStatus.Transferring, MinutesAgo(10));

        await _sut.FailStalledAsync(CancellationToken.None);

        (await ReadCardAsync(card.Id)).Status.Should().Be(PlaylistStatus.Transferring);
    }

    [Fact]
    public async Task TheLimit_IsConfigurable()
    {
        var sut = new TransferWatchdog(
            _dbFixture.DbContext, _runs, new TransferTimeouts { StalledAfter = TimeSpan.FromMinutes(10) }, _clock,
            _transferNotifier.Object, _cardSetNotifier.Object, NullLogger<TransferWatchdog>.Instance);
        var transfer = await SeedTransferAsync(TransferStatus.UploadingToYoto, MinutesAgo(11));

        await sut.FailStalledAsync(CancellationToken.None);

        (await ReadTransferAsync(transfer.Id)).ErrorMessage.Should().Be("No progress for 10 minutes");
    }

    [Fact]
    public async Task ANotificationThatFails_DoesNotUndoTheFailure()
    {
        _transferNotifier.Setup(n => n.SendProgressAsync(It.IsAny<TransferProgressUpdate>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));
        var transfer = await SeedTransferAsync(TransferStatus.UploadingToYoto, MinutesAgo(31));

        var act = () => _sut.FailStalledAsync(CancellationToken.None);

        await act.Should().NotThrowAsync();
        (await ReadTransferAsync(transfer.Id)).Status.Should().Be(TransferStatus.Failed);
    }

    [Fact]
    public async Task ATransferThatMovedOnAfterTheQueryReadIt_IsNotFailed()
    {
        // The watchdog's context still holds the row as it was seeded; the run then moved it on.
        var transfer = await SeedTransferAsync(TransferStatus.UploadingToYoto, MinutesAgo(45));
        await using (var run = _dbFixture.NewContext())
        {
            (await run.CardTransfers.SingleAsync(t => t.Id == transfer.Id)).Status = TransferStatus.GeneratingIcons;
            await run.SaveChangesAsync();
        }

        var failed = await _sut.FailStalledAsync(CancellationToken.None);

        failed.Should().Be(0);
        var stored = await ReadTransferAsync(transfer.Id);
        (stored.Status, stored.ErrorMessage).Should().Be((TransferStatus.GeneratingIcons, null));
        _transferNotifier.Verify(n => n.SendProgressAsync(It.IsAny<TransferProgressUpdate>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AFailedTransfer_IsMarkedSoAHangfireRerunLeavesItAlone()
    {
        var transfer = await SeedTransferAsync(TransferStatus.UploadingToYoto, MinutesAgo(45));
        transfer.CanAutoRetry = true;
        await _dbFixture.DbContext.SaveChangesAsync();

        await _sut.FailStalledAsync(CancellationToken.None);

        (await ReadTransferAsync(transfer.Id)).CanAutoRetry.Should().BeFalse();
    }
}
