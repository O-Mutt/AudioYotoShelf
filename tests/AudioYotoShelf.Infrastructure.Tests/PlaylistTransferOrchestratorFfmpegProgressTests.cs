using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// ffmpeg's own progress is the watchdog's heartbeat and a card's step while it cuts, merges or splits (#241).
public partial class PlaylistTransferOrchestratorTests
{
    private async Task<Guid> SeedMergedBookAsync(TrackGrouping grouping, double[] durations)
    {
        var playlistId = await SeedPlaylistAsync(grouping: grouping, items: [Item("book-1", 0, "Solo", durations)]);
        SetupBook("book-1", TestData.CreateAbsMedia(
            audioFiles: durations.Select((d, i) => TestData.CreateAbsAudioFile(i, $"ino-{i}", d)).ToArray(),
            chapters: []));
        return playlistId;
    }

    [Fact]
    public async Task TransferPlaylist_AMergeThatReencodes_HeartbeatsHowFarTheMergeIs()
    {
        CaptureCard();
        CaptureUploads();
        _chapterExtractor.Setup(c => c.ConcatenateAsync(
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> _, string _, IProgress<FfmpegProgress> progress, CancellationToken _) =>
            {
                progress.Report(new FfmpegProgress(0.4, true));
                progress.Report(new FfmpegProgress(0.8, true));
                return MakeTempFile("merged.m4a", 200);
            });
        var playlistId = await SeedMergedBookAsync(TrackGrouping.SingleTrack, [600, 600]);

        await _sut.TransferPlaylistAsync(playlistId);

        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, "Re-encoding the audio files (40%)"), Times.Once);
        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, "Re-encoding the audio files (80%)"), Times.Once);
    }

    [Fact]
    public async Task TransferPlaylist_AChapterCut_HeartbeatsHowFarTheCutIs()
    {
        CaptureCard();
        CaptureUploads();
        _chapterExtractor.Setup(c => c.ExtractChapterAsync(
                It.IsAny<string>(), It.IsAny<double>(), It.IsAny<double>(), It.IsAny<string>(),
                It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, double start, double _, string _, IProgress<FfmpegProgress> progress, CancellationToken _) =>
            {
                progress.Report(new FfmpegProgress(0.6, false));
                return MakeTempFile($"chapter-{start}.m4a", 50);
            });
        var playlistId = await SeedPlaylistAsync(grouping: TrackGrouping.Chapters,
            items: [Item("book-1", 0, "Solo", [100, 250])]);
        SetupBook("book-1", TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-1", 350)],
            chapters: [TestData.CreateAbsChapter(0, "One", 0, 100), TestData.CreateAbsChapter(1, "Two", 100, 350)]));

        await _sut.TransferPlaylistAsync(playlistId);

        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, "Cutting chapter 1 of 2 (60%)"), Times.Once);
        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, "Cutting chapter 2 of 2 (60%)"), Times.Once);
    }

    [Fact]
    public async Task TransferPlaylist_ASplitOfALongTrack_HeartbeatsHowFarTheSplitIs()
    {
        CaptureCard();
        CaptureUploads();
        _chapterExtractor.Setup(c => c.SplitAtAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<double> points, string _, IProgress<FfmpegProgress> progress, CancellationToken _) =>
            {
                progress.Report(new FfmpegProgress(null, true));
                return (IReadOnlyList<string>)[MakeTempFile("part1.m4a", 60), MakeTempFile("part2.m4a", 60)];
            });
        var playlistId = await SeedPlaylistAsync(grouping: TrackGrouping.Chapters, items: [Item("book-1", 0, "Long", [7200])]);
        SetupBook("book-1", TestData.CreateAbsMedia(audioFiles: [TestData.CreateAbsAudioFile(0, "ino-1", 7200)], chapters: []));

        await _sut.TransferPlaylistAsync(playlistId);

        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, "Re-encoding a long track into parts"), Times.Once);
    }
}
