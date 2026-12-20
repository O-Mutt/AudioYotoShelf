using AudioYotoShelf.Core.DTOs.Playlist;
using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Services.BackgroundJobs;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

public class TransferJobServiceTests
{
    private readonly Mock<ITransferOrchestrator> _orchestrator;
    private readonly Mock<ITransferProgressNotifier> _notifier;
    private readonly TransferJobService _sut;

    public TransferJobServiceTests()
    {
        _orchestrator = new Mock<ITransferOrchestrator>();
        _notifier = new Mock<ITransferProgressNotifier>();

        _sut = new TransferJobService(
            _orchestrator.Object, _notifier.Object,
            Mock.Of<ILogger<TransferJobService>>());
    }

    // =========================================================================
    // Cancelling a transfer must end its job, not fail it: a failed job is retried by Hangfire,
    // which restarted a transfer the person had just cancelled.
    // =========================================================================

    private static OperationCanceledException CancelledByThePerson() => new("Transfer was cancelled");

    [Fact]
    public async Task ExecuteBookTransferAsync_CancelledByThePerson_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(CancelledByThePerson());

        var act = () => _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), null, CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteSeriesTransferAsync_CancelledByThePerson_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.TransferSeriesAsync(
                It.IsAny<Guid>(), It.IsAny<CreateSeriesTransferRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(CancelledByThePerson());

        var act = () => _sut.ExecuteSeriesTransferAsync(Guid.NewGuid(), TestData.CreateSeriesTransferRequest(), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_CancelledByThePerson_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.RetryTransferAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(CancelledByThePerson());

        var act = () => _sut.ExecuteRetryTransferAsync(Guid.NewGuid(), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteBookTransferAsync_CancelledBecauseTheServerIsStopping_StillThrowsSoTheJobIsRequeued()
    {
        using var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(shutdown.Token));

        var act = () => _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), null, shutdown.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteBookTransferAsync_AnOrdinaryFailure_StillThrowsSoItIsRetried()
    {
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("403"));

        var act = () => _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), null, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    // =========================================================================
    // A book over the card limits is a final answer: retrying the job refuses it again.
    // =========================================================================

    private static CardCapacityExceededException TooBig() => new(new CapacityRefusal(
        "\"Big Book\" is larger than one Yoto card, so it was not sent.",
        new CapacitySummary(40, 100, 72000, null, 900L << 20, 500L << 20, false, false, false, true, "item-1", [])));

    [Fact]
    public async Task ExecuteBookTransferAsync_BookLargerThanOneCard_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(TooBig());

        var act = () => _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), null, CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_BookLargerThanOneCard_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.RetryTransferAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(TooBig());

        var act = () => _sut.ExecuteRetryTransferAsync(Guid.NewGuid(), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteSeriesTransferAsync_ABookNotSent_IsAnnouncedAsFailedWithItsReason()
    {
        var notSent = new TransferResponse(
            Guid.NewGuid(), "book-2", "Big Book", "Author", "Series", 2,
            TransferStatus.Failed, 0, "\"Big Book\" is larger than one Yoto card, so it was not sent.",
            new AgeRangeResponse(5, 10, "Test", AgeRangeSource.Default, null, null, 5, 10),
            null, DateTimeOffset.UtcNow, null, []);
        _orchestrator.Setup(o => o.TransferSeriesAsync(
                It.IsAny<Guid>(), It.IsAny<CreateSeriesTransferRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([notSent]);

        await _sut.ExecuteSeriesTransferAsync(Guid.NewGuid(), TestData.CreateSeriesTransferRequest(), CancellationToken.None);

        _notifier.Verify(n => n.SendProgressAsync(
            It.Is<TransferProgressUpdate>(u =>
                u.TransferId == notSent.Id && u.Status == TransferStatus.Failed &&
                u.CurrentStep == "Not sent" && u.ErrorMessage == notSent.ErrorMessage),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // =========================================================================
    // ExecuteBookTransferAsync
    // =========================================================================

    [Fact]
    public async Task ExecuteBookTransferAsync_CallsOrchestrator()
    {
        var userId = Guid.NewGuid();
        var request = TestData.CreateTransferRequest();
        var response = new TransferResponse(
            Guid.NewGuid(), "item-1", "Test Book", "Author", null, null,
            TransferStatus.Completed, 100, null,
            new AgeRangeResponse(5, 10, "Test", AgeRangeSource.Default, null, null, 5, 10),
            "card-1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, []);

        _orchestrator.Setup(o => o.TransferBookAsync(userId, request, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        await _sut.ExecuteBookTransferAsync(userId, request, null, CancellationToken.None);

        _orchestrator.Verify(o => o.TransferBookAsync(userId, request, It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteBookTransferAsync_SendsProgressOnComplete()
    {
        var userId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        var response = new TransferResponse(
            transferId, "item-1", "Test Book", "Author", null, null,
            TransferStatus.Completed, 100, null,
            new AgeRangeResponse(5, 10, "Test", AgeRangeSource.Default, null, null, 5, 10),
            "card-1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, []);

        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        await _sut.ExecuteBookTransferAsync(userId, TestData.CreateTransferRequest(), null, CancellationToken.None);

        _notifier.Verify(n => n.SendProgressAsync(
            It.Is<TransferProgressUpdate>(u => u.TransferId == transferId && u.Status == TransferStatus.Completed),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteBookTransferAsync_OrchestratorThrows_PropagatesException()
    {
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("External failure"));

        var act = () => _sut.ExecuteBookTransferAsync(
            Guid.NewGuid(), TestData.CreateTransferRequest(), null, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    // =========================================================================
    // ExecuteSeriesTransferAsync
    // =========================================================================

    [Fact]
    public async Task ExecuteSeriesTransferAsync_CallsOrchestrator()
    {
        var userId = Guid.NewGuid();
        var request = TestData.CreateSeriesTransferRequest();

        _orchestrator.Setup(o => o.TransferSeriesAsync(
                userId, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        await _sut.ExecuteSeriesTransferAsync(userId, request, CancellationToken.None);

        _orchestrator.Verify(o => o.TransferSeriesAsync(userId, request, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // =========================================================================
    // ExecuteRetryTransferAsync
    // =========================================================================

    [Fact]
    public async Task ExecuteRetryTransferAsync_CallsOrchestrator()
    {
        var transferId = Guid.NewGuid();
        var response = new TransferResponse(
            transferId, "item-1", "Test Book", "Author", null, null,
            TransferStatus.Completed, 100, null,
            new AgeRangeResponse(5, 10, "Test", AgeRangeSource.Default, null, null, 5, 10),
            "card-1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, []);

        _orchestrator.Setup(o => o.RetryTransferAsync(transferId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);

        await _sut.ExecuteRetryTransferAsync(transferId, CancellationToken.None);

        _orchestrator.Verify(o => o.RetryTransferAsync(transferId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // =========================================================================
    // Mutation-testing additions
    // =========================================================================
    // A job that swallows its exception is reported to Hangfire as a success: no failure state, no retry.

    private static TransferResponse ResponseWith(Guid id, TransferStatus status, int progress, string? error) =>
        new(id, "item-1", "Test Book", "Author", null, null, status, progress, error,
            new AgeRangeResponse(5, 10, "Test", AgeRangeSource.Default, null, null, 5, 10),
            "card-1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, []);

    [Fact]
    public async Task ExecuteSeriesTransferAsync_ReportsEachBooksOwnStatusProgressAndError()
    {
        var done = ResponseWith(Guid.NewGuid(), TransferStatus.Completed, 100, null);
        var failed = ResponseWith(Guid.NewGuid(), TransferStatus.Failed, 40, "upload failed");
        _orchestrator.Setup(o => o.TransferSeriesAsync(It.IsAny<Guid>(), It.IsAny<CreateSeriesTransferRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([done, failed]);

        await _sut.ExecuteSeriesTransferAsync(Guid.NewGuid(), TestData.CreateSeriesTransferRequest(), CancellationToken.None);

        _notifier.Verify(n => n.SendProgressAsync(
            It.Is<TransferProgressUpdate>(u => u.TransferId == done.Id && u.Status == TransferStatus.Completed
                && u.ProgressPercent == 100 && u.ErrorMessage == null), It.IsAny<CancellationToken>()), Times.Once);
        _notifier.Verify(n => n.SendProgressAsync(
            It.Is<TransferProgressUpdate>(u => u.TransferId == failed.Id && u.Status == TransferStatus.Failed
                && u.ProgressPercent == 40 && u.ErrorMessage == "upload failed"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteSeriesTransferAsync_OrchestratorThrows_PropagatesException()
    {
        _orchestrator.Setup(o => o.TransferSeriesAsync(It.IsAny<Guid>(), It.IsAny<CreateSeriesTransferRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("series boom"));

        var act = () => _sut.ExecuteSeriesTransferAsync(Guid.NewGuid(), TestData.CreateSeriesTransferRequest(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("series boom");
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_ReportsTheRetriedTransferAsCompleted()
    {
        var transferId = Guid.NewGuid();
        _orchestrator.Setup(o => o.RetryTransferAsync(transferId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ResponseWith(transferId, TransferStatus.Completed, 100, null));

        await _sut.ExecuteRetryTransferAsync(transferId, CancellationToken.None);

        _notifier.Verify(n => n.SendProgressAsync(
            It.Is<TransferProgressUpdate>(u => u.TransferId == transferId && u.Status == TransferStatus.Completed
                && u.ProgressPercent == 100 && u.ErrorMessage == null), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_OrchestratorThrows_PropagatesException()
    {
        _orchestrator.Setup(o => o.RetryTransferAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("retry boom"));

        var act = () => _sut.ExecuteRetryTransferAsync(Guid.NewGuid(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("retry boom");
    }

    // --- PlaylistJobService

    [Fact]
    public async Task ExecutePlaylistTransferAsync_CallsTheOrchestratorForThatPlaylist()
    {
        var orchestrator = new Mock<IPlaylistTransferOrchestrator>();
        var playlistId = Guid.NewGuid();

        await new PlaylistJobService(orchestrator.Object, Mock.Of<ILogger<PlaylistJobService>>())
            .ExecutePlaylistTransferAsync(playlistId, CancellationToken.None);

        orchestrator.Verify(o => o.TransferPlaylistAsync(playlistId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecutePlaylistTransferAsync_OrchestratorThrows_PropagatesException()
    {
        var orchestrator = new Mock<IPlaylistTransferOrchestrator>();
        orchestrator.Setup(o => o.TransferPlaylistAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("playlist boom"));

        var act = () => new PlaylistJobService(orchestrator.Object, Mock.Of<ILogger<PlaylistJobService>>())
            .ExecutePlaylistTransferAsync(Guid.NewGuid(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("playlist boom");
    }

    // --- Registration

    // =========================================================================
    // #184: no "Completed" for a run that did not complete, and no retry of a run the watchdog failed.
    // =========================================================================

    private static TransferResponse ResponseWith(TransferStatus status) =>
        new(Guid.NewGuid(), "item-1", "Book", null, null, null, status, 0, null,
            new AgeRangeResponse(5, 10, "n/a", AgeRangeSource.Default, null, null, 5, 10),
            null, DateTimeOffset.UtcNow, null, []);

    [Theory]
    [InlineData(TransferStatus.Cancelled)]
    [InlineData(TransferStatus.Failed)]
    public async Task ExecuteBookTransferAsync_ARunThatReturnsUnfinished_DoesNotSayCompleted(TransferStatus status)
    {
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ResponseWith(status));

        await _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), Guid.NewGuid(), CancellationToken.None);

        _notifier.Verify(n => n.SendProgressAsync(
            It.Is<TransferProgressUpdate>(u => u.Status == TransferStatus.Completed), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteBookTransferAsync_ARunThatCompleted_SaysCompleted()
    {
        var result = ResponseWith(TransferStatus.Completed);
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

        await _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), result.Id, CancellationToken.None);

        _notifier.Verify(n => n.SendProgressAsync(
            new TransferProgressUpdate(result.Id, TransferStatus.Completed, 100, "Transfer complete", null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_ARunThatReturnsUnfinished_DoesNotSayCompleted()
    {
        _orchestrator.Setup(o => o.RetryTransferAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ResponseWith(TransferStatus.Cancelled));

        await _sut.ExecuteRetryTransferAsync(Guid.NewGuid(), CancellationToken.None);

        _notifier.Verify(n => n.SendProgressAsync(It.IsAny<TransferProgressUpdate>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteBookTransferAsync_StoppedByTheWatchdog_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TransferStalledException("No progress for 30 minutes"));

        var act = () => _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), null, CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_StoppedByTheWatchdog_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.RetryTransferAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TransferStalledException("No progress for 30 minutes"));

        var act = () => _sut.ExecuteRetryTransferAsync(Guid.NewGuid(), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteBookTransferAsync_ATrackYotoWouldNotTranscode_EndsWithoutErrorSoItIsNotRetried()
    {
        // A Hangfire retry uploads the same track and waits as long again (#233); the person chooses instead.
        _orchestrator.Setup(o => o.TransferBookAsync(
                It.IsAny<Guid>(), It.IsAny<CreateTransferRequest>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TrackTranscodeFailedException("Yoto did not transcode track 2", new TimeoutException()));

        var act = () => _sut.ExecuteBookTransferAsync(Guid.NewGuid(), TestData.CreateTransferRequest(), null, CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_ATrackYotoWouldNotTranscode_EndsWithoutErrorSoItIsNotRetried()
    {
        _orchestrator.Setup(o => o.RetryTransferAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TrackTranscodeFailedException("Yoto did not transcode track 2", new TimeoutException()));

        var act = () => _sut.ExecuteRetryTransferAsync(Guid.NewGuid(), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecutePlaylistTransferAsync_StoppedByTheWatchdog_EndsWithoutErrorSoItIsNotRetried()
    {
        var orchestrator = new Mock<IPlaylistTransferOrchestrator>();
        orchestrator.Setup(o => o.TransferPlaylistAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TransferStalledException("No progress for 30 minutes"));
        var sut = new PlaylistJobService(orchestrator.Object, Mock.Of<ILogger<PlaylistJobService>>());

        var act = () => sut.ExecutePlaylistTransferAsync(Guid.NewGuid(), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExecuteRetryTransferAsync_CancelledBecauseTheServerIsStopping_StillThrowsSoTheJobIsRequeued()
    {
        using var shutdown = new CancellationTokenSource();
        await shutdown.CancelAsync();
        _orchestrator.Setup(o => o.RetryTransferAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(shutdown.Token));

        var act = () => _sut.ExecuteRetryTransferAsync(Guid.NewGuid(), shutdown.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void AddTransferJobs_RegistersEveryJobServiceAsScoped()
    {
        var services = new ServiceCollection().AddTransferJobs();

        services.Select(d => (d.ServiceType, d.ImplementationType, d.Lifetime)).Should().BeEquivalentTo(
        [
            (typeof(ITransferJobService), typeof(TransferJobService), ServiceLifetime.Scoped),
            (typeof(IPlaylistJobService), typeof(PlaylistJobService), ServiceLifetime.Scoped),
            (typeof(ICardSetJobService), typeof(CardSetJobService), ServiceLifetime.Scoped),
            (typeof(ITransferWatchdog), typeof(TransferWatchdog), ServiceLifetime.Scoped),
        ]);
    }
}
