using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// A transfer could stay "Downloading" for good: the download body and ffmpeg had no time limit, and
// Cancel only wrote a status the job read between steps (#184). Time is the fake clock in _clock.
public partial class TransferOrchestratorTests
{
    private const string WatchdogReason = "No progress for 30 minutes";

    /// <summary>Serves a single-file book whose download sends nothing, and returns that body.</summary>
    private StallingStream ServeSingleFileBookThatStalls()
    {
        ServeSingleFileBookWithChapters();
        var body = new StallingStream(chunksBeforeStall: 1);
        _absService.Setup(s => s.DownloadAudioFileWithMetadataAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((body as Stream, -1L, "audio/mp4"));
        return body;
    }

    /// <summary>Makes ffmpeg run until it is stopped, and returns a task that completes once it started.</summary>
    private Task FfmpegHangs()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _chapterExtractor.Setup(c => c.ExtractChapterAsync(
                It.IsAny<string>(), It.IsAny<double>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, double _, double _, string _, IProgress<FfmpegProgress> _, CancellationToken ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return "never";
            });
        return started.Task;
    }

    /// <summary>The Cancel button: another request, with its own database context, on the same process's runs.</summary>
    private async Task PressCancelAsync(Guid transferId)
    {
        await using var requestDb = _dbFixture.NewContext();
        await CreateSut(_configuration, requestDb).CancelTransferAsync(transferId);
    }

    // --- 1. Idle timeout on the Audiobookshelf download

    [Fact]
    public async Task TransferBookAsync_ADownloadThatStopsSendingBytes_FailsAfterTwoMinutesSayingTheDownloadStalled()
    {
        var user = await SeedUserAsync();
        var body = ServeSingleFileBookThatStalls();
        var transferId = Guid.NewGuid();

        var transfer = _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);
        await body.Stalled;
        _clock.Advance(TimeSpan.FromMinutes(2));

        var act = () => transfer;
        await act.Should().ThrowAsync<TimeoutException>();
        var saved = await ReadTransferAsync(transferId);
        saved.Status.Should().Be(TransferStatus.Failed);
        saved.ErrorMessage.Should().Be("The Audiobookshelf download stalled: no data arrived for 2 minutes.");
    }

    // --- 2. ffmpeg time limit (the runner kills it; SystemProcessRunnerTests show the kill)

    [Fact]
    public async Task TransferBookAsync_FfmpegTimedOut_FailsTheTransferWithTheReason()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookWithChapters();
        _chapterExtractor.Setup(c => c.ExtractChapterAsync(
                It.IsAny<string>(), It.IsAny<double>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("ffmpeg did not finish within 5 minutes and was stopped."));
        var transferId = Guid.NewGuid();

        var act = () => _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        await act.Should().ThrowAsync<TimeoutException>();
        var saved = await ReadTransferAsync(transferId);
        saved.Status.Should().Be(TransferStatus.Failed);
        saved.ErrorMessage.Should().Be("ffmpeg did not finish within 5 minutes and was stopped.");
    }

    // --- 3. Cancel interrupts a running transfer

    [Fact]
    public async Task CancelTransferAsync_DuringTheDownload_StopsTheJobAtOnceAsCancelled()
    {
        var user = await SeedUserAsync();
        var body = ServeSingleFileBookThatStalls();
        var transferId = Guid.NewGuid();
        var updates = CaptureNotifications();

        var transfer = _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);
        await body.Stalled;
        await PressCancelAsync(transferId);

        // Ends without any time passing: the job, and its Hangfire worker, are free now.
        var act = () => transfer;
        await act.Should().ThrowAsync<OperationCanceledException>();
        (await ReadTransferAsync(transferId)).Status.Should().Be(TransferStatus.Cancelled);
        updates.Last().Should().Be(new TransferProgressUpdate(transferId, TransferStatus.Cancelled, 5, "Transfer cancelled", null));
    }

    [Fact]
    public async Task CancelTransferAsync_DuringFfmpeg_StopsTheJobAtOnceAsCancelled()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookWithChapters();
        var ffmpegStarted = FfmpegHangs();
        var transferId = Guid.NewGuid();

        var transfer = _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);
        await ffmpegStarted;
        await PressCancelAsync(transferId);

        var act = () => transfer;
        await act.Should().ThrowAsync<OperationCanceledException>();
        (await ReadTransferAsync(transferId)).Status.Should().Be(TransferStatus.Cancelled);
        VerifyTrackUploads(Times.Never());
    }

    // --- 4. The watchdog stops a run it failed

    [Fact]
    public async Task TheWatchdogFailingARunningTransfer_StopsItAsFailedWithTheReason()
    {
        var user = await SeedUserAsync();
        var body = ServeSingleFileBookThatStalls();
        var transferId = Guid.NewGuid();

        var transfer = _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);
        await body.Stalled;
        _runs.Fail(transferId, WatchdogReason);

        var act = () => transfer;
        (await act.Should().ThrowAsync<TransferStalledException>()).WithMessage(WatchdogReason);
        var saved = await ReadTransferAsync(transferId);
        saved.Status.Should().Be(TransferStatus.Failed);
        saved.ErrorMessage.Should().Be(WatchdogReason);
    }

    [Fact]
    public async Task ATransferTheWatchdogFailedInAnotherProcess_StopsAtItsNextStepAndStaysFailed()
    {
        var user = await SeedUserAsync();
        var transferId = Guid.NewGuid();
        _absService.Setup(s => s.GetLibraryItemAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await using var other = _dbFixture.NewContext();
                var row = await other.CardTransfers.SingleAsync(t => t.Id == transferId);
                row.Status = TransferStatus.Failed;
                row.ErrorMessage = WatchdogReason;
                await other.SaveChangesAsync();
                return TestData.CreateAbsLibraryItem();
            });

        var act = () => _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        await act.Should().ThrowAsync<TransferStalledException>();
        var saved = await ReadTransferAsync(transferId);
        saved.Status.Should().Be(TransferStatus.Failed);
        saved.ErrorMessage.Should().Be(WatchdogReason);
        VerifyTrackUploads(Times.Never());
    }

    // --- 4. Last progress, for the watchdog

    [Fact]
    public async Task TransferBookAsync_StampsTheLastProgressWhenItStartsAndReportsProgressToTheHeartbeat()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookWithChapters();
        ExtractorWritesFilesIn(Path.GetTempPath()).ForEach(_extractedChapterFiles.Add);
        var transferId = Guid.NewGuid();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        (await ReadTransferAsync(transferId)).LastProgressAt.Should().Be(_clock.GetUtcNow());
        // At least once per chapter cut and per live message.
        _heartbeat.Verify(h => h.TransferProgressedAsync(transferId, It.IsAny<string?>()), Times.AtLeast(ChaptersInSingleFileBook + 4));
        _heartbeat.Verify(h => h.TransferProgressedAsync(It.Is<Guid>(id => id != transferId), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task TransferBookAsync_ARetry_StampsTheLastProgressAgainSoTheWatchdogDoesNotFailItAtOnce()
    {
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem());
        var old = TestData.CreateCardTransfer(user.Id, status: TransferStatus.Failed);
        old.CanAutoRetry = true;
        old.LastProgressAt = _clock.GetUtcNow().AddHours(-3);
        _db.CardTransfers.Add(old);
        await _db.SaveChangesAsync();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), old.Id);

        (await ReadTransferAsync(old.Id)).LastProgressAt.Should().Be(_clock.GetUtcNow());
    }

    // --- 5. Server shutdown

    [Fact]
    public async Task TransferBookAsync_ServerStoppingDuringTheDownload_LeavesTheStatusSoHangfiresRerunCarriesOn()
    {
        var user = await SeedUserAsync();
        var body = ServeSingleFileBookThatStalls();
        var transferId = Guid.NewGuid();
        using var shutdown = new CancellationTokenSource();
        var updates = CaptureNotifications();

        var transfer = _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId, shutdown.Token);
        await body.Stalled;
        await shutdown.CancelAsync();

        var act = () => transfer;
        await act.Should().ThrowAsync<OperationCanceledException>();
        (await ReadTransferAsync(transferId)).Status.Should().Be(TransferStatus.DownloadingAudio);
        updates.Should().NotContain(u => u.Status == TransferStatus.Cancelled);
    }
}
