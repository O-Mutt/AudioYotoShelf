using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using FluentAssertions;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// ffmpeg's own progress is the watchdog's heartbeat and the Transfers page's step while it cuts or splits (#241).
public partial class TransferOrchestratorTests
{
    private void ChapterCutsReport(params FfmpegProgress[] reports)
    {
        _chapterExtractor.Setup(c => c.ExtractChapterAsync(
                It.IsAny<string>(), It.IsAny<double>(), It.IsAny<double>(), It.IsAny<string>(),
                It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, double _, double _, string _, IProgress<FfmpegProgress> progress, CancellationToken _) =>
            {
                foreach (var report in reports) progress.Report(report);
                var path = Path.Combine(Path.GetTempPath(), $"test_chapter_{Guid.NewGuid():N}.m4a");
                File.WriteAllBytes(path, new byte[100]);
                _extractedChapterFiles.Add(path);
                return path;
            });
    }

    [Fact]
    public async Task TransferBookAsync_ACutThatCopies_ShowsAndHeartbeatsHowFarTheCutIs()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookWithChapters();
        ChapterCutsReport(new FfmpegProgress(0.26, false), new FfmpegProgress(0.55, false));
        var updates = CaptureNotifications();
        var transferId = Guid.NewGuid();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        updates.Select(u => u.CurrentStep).Should().ContainInOrder(
            "Cutting chapter 1 of 3", "Cutting chapter 1 of 3 (25%)", "Cutting chapter 1 of 3 (55%)", "Cutting chapter 2 of 3");
        _heartbeat.Verify(h => h.TransferProgressedAsync(transferId, "Cutting chapter 1 of 3 (55%)"), Times.Once);
    }

    [Fact]
    public async Task TransferBookAsync_ACutThatReencodes_SaysSoAndLeavesOutAPercentItDoesNotKnow()
    {
        var user = await SeedUserAsync();
        ServeSingleFileBookWithChapters();
        ChapterCutsReport(new FfmpegProgress(null, true));
        var updates = CaptureNotifications();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        updates.Select(u => u.CurrentStep).Should().Contain("Re-encoding chapter 1 of 3")
            .And.NotContain(step => step!.Contains('%') && step.StartsWith("Re-encoding"));
    }

    [Fact]
    public async Task TransferBookAsync_ASameWordsReport_ReachesTheHeartbeatWithoutAnotherLiveMessage()
    {
        // Two updates inside one 5% step: the page already shows these words, but the watchdog is still told.
        var user = await SeedUserAsync();
        ServeSingleFileBookWithChapters();
        ChapterCutsReport(new FfmpegProgress(0.51, false), new FfmpegProgress(0.54, false));
        var updates = CaptureNotifications();
        var transferId = Guid.NewGuid();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        updates.Count(u => u.CurrentStep == "Cutting chapter 1 of 3 (50%)").Should().Be(1);
        _heartbeat.Verify(h => h.TransferProgressedAsync(transferId, "Cutting chapter 1 of 3 (50%)"), Times.AtLeast(2));
    }

    [Fact]
    public async Task TransferBookAsync_ASplitInOnePass_ShowsAndHeartbeatsHowFarTheSplitIs()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithA150MinuteFile());
        _chapterExtractor.Setup(c => c.SplitAtAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<double> points, string _, IProgress<FfmpegProgress> progress, CancellationToken _) =>
            {
                progress.Report(new FfmpegProgress(0.5, true));
                return Enumerable.Range(0, points.Count + 1).Select(_ => NewSegmentFile()).ToList();
            });
        var updates = CaptureNotifications();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        // The 2.5 hour file is the second of five tracks once split.
        updates.Select(u => u.CurrentStep).Should().Contain("Re-encoding track 2/5 into 3 parts (50%)");
    }
}
