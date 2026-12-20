using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// A single-file book sent one message at 5% and then nothing until every chapter was cut, and a page
// opened between messages showed no step at all (#186).
public partial class TransferOrchestratorTests
{
    private const int CopyChunk = 81920;

    /// <summary>Serves the three-chapter single-file book as three full copy chunks, with or without a length.</summary>
    private void ServeSingleFileBookInThreeChunks(bool announceLength = true)
    {
        ServeSingleFileBookWithChapters();
        _absService.Setup(s => s.DownloadAudioFileWithMetadataAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (new MemoryStream(new byte[3 * CopyChunk]) as Stream, announceLength ? 3L * CopyChunk : -1L, "audio/mp4"));
        ExtractorWritesFilesIn(Path.GetTempPath()).ForEach(_extractedChapterFiles.Add);
    }

    [Fact]
    public async Task TransferBookAsync_SingleFileBook_MovesTheBarFrom5To20ByDownloadedBytesAndThenByChaptersCut()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookInThreeChunks();
        var updates = CaptureNotifications();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        updates.Where(u => u.Status == TransferStatus.DownloadingAudio)
            .Select(u => (u.ProgressPercent, u.CurrentStep)).Should().Equal(
                (5, "Downloading audio"),
                (7, "Downloading audio from Audiobookshelf… 33%"),
                (9, "Downloading audio from Audiobookshelf… 66%"),
                (12, "Downloading audio from Audiobookshelf… 100%"),
                (12, "Cutting chapter 1 of 3"),
                (14, "Cutting chapter 2 of 3"),
                (17, "Cutting chapter 3 of 3"));
        updates.First(u => u.Status == TransferStatus.UploadingToYoto).ProgressPercent.Should().Be(20);
    }

    [Fact]
    public async Task TransferBookAsync_ADownloadOfUnknownSize_SaysTheMegabytesSoFarAndLeavesTheBar()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookInThreeChunks(announceLength: false);
        var updates = CaptureNotifications();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        // 240 KB is under the first 10 MB, so the words change once and the bar stays at 5%.
        updates.Where(u => u.CurrentStep!.StartsWith("Downloading audio from"))
            .Select(u => (u.ProgressPercent, u.CurrentStep)).Should().Equal(
                (5, "Downloading audio from Audiobookshelf…"));
    }

    [Theory]
    [InlineData(0, 1000, "Downloading audio from Audiobookshelf… 0%")]
    [InlineData(455, 1000, "Downloading audio from Audiobookshelf… 45%")]
    [InlineData(2000, 1000, "Downloading audio from Audiobookshelf… 100%")]
    [InlineData(9_999_999, -1, "Downloading audio from Audiobookshelf…")]
    [InlineData(125_000_000, -1, "Downloading audio from Audiobookshelf… 120 MB")]
    public void DescribeDownload_SaysThePercentOrTheMegabytesInTens(long bytes, long total, string expected) =>
        TransferOrchestrator.DescribeDownload(bytes, total).Should().Be(expected);

    [Fact]
    public async Task TransferBookAsync_TellsTheHeartbeatEachStepSoAPageOpenedLaterCanShowIt()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookInThreeChunks();
        var transferId = Guid.NewGuid();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        _heartbeat.Verify(h => h.TransferProgressedAsync(transferId, "Cutting chapter 2 of 3"), Times.Once);
        _heartbeat.Verify(h => h.TransferProgressedAsync(transferId, "Uploading & transcoding on Yoto"), Times.Once);
        // The run cleared its step when it completed; the last message must not store one again.
        _heartbeat.Verify(h => h.TransferProgressedAsync(transferId, "Transfer complete"), Times.Never);
    }

    [Fact]
    public async Task TransferBookAsync_SavesEachStageAsTheStep_AndClearsItWhenComplete()
    {
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem());
        var transferId = Guid.NewGuid();
        var stepsSeen = new List<string?>();
        _notifier.Setup(n => n.SendProgressAsync(It.IsAny<Core.DTOs.Transfer.TransferProgressUpdate>(), It.IsAny<CancellationToken>()))
            .Returns(async (Core.DTOs.Transfer.TransferProgressUpdate u, CancellationToken _) =>
            {
                if (u.Status == TransferStatus.GeneratingIcons)
                    stepsSeen.Add((await ReadTransferAsync(transferId)).CurrentStep);
            });

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        stepsSeen.Should().Equal("Generating chapter icons");
        (await ReadTransferAsync(transferId)).CurrentStep.Should().BeNull();
    }

    [Fact]
    public async Task GetTransferStatusAsync_ReturnsTheStoredStepAndLastProgress()
    {
        var user = await SeedUserAsync();
        var transfer = TestData.CreateCardTransfer(user.Id, status: TransferStatus.DownloadingAudio);
        transfer.CurrentStep = "Cutting chapter 12 of 39";
        transfer.LastProgressAt = _clock.GetUtcNow().AddMinutes(-4);
        _db.CardTransfers.Add(transfer);
        await _db.SaveChangesAsync();

        var response = await _sut.GetTransferStatusAsync(transfer.Id);

        (response.CurrentStep, response.LastProgressAt)
            .Should().Be(("Cutting chapter 12 of 39", _clock.GetUtcNow().AddMinutes(-4)));
    }

    [Fact]
    public async Task TransferBookAsync_ARetry_ForgetsTheStepOfTheEarlierAttempt()
    {
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem());
        var old = TestData.CreateCardTransfer(user.Id, status: TransferStatus.Failed);
        old.CanAutoRetry = true;
        old.CurrentStep = "Cutting chapter 12 of 39";
        _db.CardTransfers.Add(old);
        await _db.SaveChangesAsync();
        string? stepAtStart = "unread";
        _absService.Setup(s => s.GetLibraryItemAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                stepAtStart = (await ReadTransferAsync(old.Id)).CurrentStep;
                return TestData.CreateAbsLibraryItem();
            });

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), old.Id);

        stepAtStart.Should().BeNull();
    }
}
