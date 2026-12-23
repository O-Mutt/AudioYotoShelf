using AudioYotoShelf.Core.DTOs.Audiobookshelf;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

/// <summary>
/// A single-book transfer cuts any track over the per-track limits into pieces (#232), and a retry
/// skips the pieces that reached Yoto in an earlier attempt.
/// </summary>
public partial class TransferOrchestratorTests
{
    // The Order of the Phoenix track behind #232: 1742 minutes, between two short mp3 parts.
    private const double LongTrackSeconds = 1742 * 60;

    private static AbsLibraryItem BookWithOneLongFile() => TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
        audioFiles:
        [
            TestData.CreateAbsAudioFile(0, "ino-a", 1800, 30_000_000),
            TestData.CreateAbsAudioFile(1, "ino-long", LongTrackSeconds, 1_692_241_149),
            TestData.CreateAbsAudioFile(2, "ino-c", 1800, 30_000_000),
        ],
        chapters: [],
        duration: LongTrackSeconds + 3600));

    // Three files whose middle one is 2.5 hours: three pieces of 50 minutes.
    private static AbsLibraryItem BookWithA150MinuteFile() => TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
        audioFiles:
        [
            TestData.CreateAbsAudioFile(0, "ino-a", 600),
            TestData.CreateAbsAudioFile(1, "ino-long", 9000),
            TestData.CreateAbsAudioFile(2, "ino-c", 600),
        ],
        chapters: [],
        duration: 10_200));

    private List<YotoCardContent> CaptureCardContent()
    {
        var cards = new List<YotoCardContent>();
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, YotoCardContent, YotoCardMetadata, string?, string?, CancellationToken>(
                (_, content, _, _, _, _) => cards.Add(content))
            .ReturnsAsync("card-id-123");
        return cards;
    }

    private void YotoGivesEachUploadItsOwnSha()
    {
        var uploads = 0;
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new YotoTranscodeResult($"sha-{++uploads}", "opus", null, null));
    }

    private void VerifySplits(Times times) =>
        _chapterExtractor.Verify(c => c.SplitAtAsync(
            It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()), times);

    private static TrackMapping EarlierPiece(Guid transferId, string fileIno, int index, int part, int count, double length, string? sha)
    {
        var mapping = TestData.CreateTrackMapping(transferId, fileIno, "chapter1.mp3", index, sha);
        mapping.StartTime = length * (part - 1) / count;
        mapping.EndTime = part == count ? length : length * part / count;
        mapping.PartNumber = part;
        mapping.PartCount = count;
        mapping.TranscodedFormat = sha is null ? null : "opus";
        return mapping;
    }

    [Fact]
    public async Task TransferBookAsync_TwentyNineHourTrack_IsUploadedAsThirtyPiecesOfAnHourOrLess()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithOneLongFile());
        var cards = CaptureCardContent();
        var splitPoints = new List<IReadOnlyList<double>>();
        _chapterExtractor.Setup(c => c.SplitAtAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<double> points, string _, IProgress<FfmpegProgress> _, CancellationToken _) =>
            {
                splitPoints.Add(points);
                return Enumerable.Range(0, points.Count + 1).Select(_ => NewSegmentFile()).ToList();
            });

        // Over the 500 MB card estimate, as the real book was, so it goes as "Send anyway".
        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest() with { AllowOversized = true });

        result.Status.Should().Be(TransferStatus.Completed);
        VerifyTrackUploads(Times.Exactly(32));
        splitPoints.Should().ContainSingle().Which.Should().HaveCount(29);
        var chapters = cards.Single().Chapters;
        chapters.Should().HaveCount(32);
        var pieces = chapters.Skip(1).Take(30).ToList();
        pieces.Select(c => c.Title).Should().Equal(
            Enumerable.Range(1, 30).Select(k => $"chapter1.mp3 - Part {k} of 30"));
        pieces.SelectMany(c => c.Tracks).Should().OnlyContain(t => t.Duration <= 3600);
        pieces.SelectMany(c => c.Tracks).Sum(t => t.Duration).Should().BeApproximately(LongTrackSeconds, 0.001);
        chapters.Select(c => c.Key).Should().Equal(Enumerable.Range(1, 32).Select(i => i.ToString("D2")));
    }

    [Fact]
    public async Task TransferBookAsync_PiecesOfOneChapter_ShareOneIcon()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithA150MinuteFile());

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        VerifyIconGenerations("chapter1.mp3", Times.Once());
    }

    [Fact]
    public async Task TransferBookAsync_BookWithEveryTrackWithinTheLimit_IsNeitherSplitNorRenamed()
    {
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-a", 3600), TestData.CreateAbsAudioFile(1, "ino-b", 1200)],
            chapters: [])));
        var cards = CaptureCardContent();

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        VerifySplits(Times.Never());
        VerifyTrackUploads(Times.Exactly(2));
        cards.Single().Chapters.Select(c => c.Title).Should().Equal("chapter0.mp3", "chapter1.mp3");
        (await ReadTransferAsync(result.Id)).TrackMappings
            .Should().OnlyContain(m => m.PartNumber == null && m.PartCount == null);
    }

    [Fact]
    public async Task TransferBookAsync_LongChapterOfASingleFileBook_IsCutOnceThenSplitIntoItsPieces()
    {
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-1", 9000)],
            chapters: [TestData.CreateAbsChapter(0, "Prologue", 0, 1800), TestData.CreateAbsChapter(1, "The Long One", 1800, 9000)])));
        var cards = CaptureCardContent();

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        _chapterExtractor.Verify(c => c.ExtractChapterAsync(
            It.IsAny<string>(), It.IsAny<double>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
        _chapterExtractor.Verify(c => c.SplitAtAsync(
            It.IsAny<string>(), It.Is<IReadOnlyList<double>>(p => p.SequenceEqual(new[] { 3600.0 })), "m4a",
            It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()), Times.Once());
        cards.Single().Chapters.Select(c => c.Title).Should().Equal(
            "Prologue", "The Long One - Part 1 of 2", "The Long One - Part 2 of 2");
        var stored = (await StoredMappingsAsync(result.Id))
            .OrderBy(m => m.StartTime).ToList();
        stored.Select(m => (m.AbsFileIno, m.StartTime, m.EndTime, m.PartNumber, m.PartCount)).Should().Equal(
            ("ino-1:ch0", 0.0, 1800.0, null, null),
            ("ino-1:ch1", 1800.0, 5400.0, 1, 2),
            ("ino-1:ch1", 5400.0, 9000.0, 2, 2));
    }

    [Fact]
    public async Task TransferBookAsync_Retry_PiecesAlreadyOnYotoAreNotUploadedAgain()
    {
        var user = await SeedUserAsync();
        var failed = TestData.CreateCardTransfer(user.Id, status: TransferStatus.Failed);
        failed.CanAutoRetry = true;
        _db.CardTransfers.Add(failed);
        var first = EarlierPiece(failed.Id, "ino-long", 1, 1, 3, 9000, "sha-piece-1");
        var second = EarlierPiece(failed.Id, "ino-long", 1, 2, 3, 9000, "sha-piece-2");
        _db.TrackMappings.AddRange(
            EarlierTrack(failed.Id, "ino-a", 0, 0, 600, "sha-a"),
            first, second,
            EarlierPiece(failed.Id, "ino-long", 1, 3, 3, 9000, sha: null));
        await _db.SaveChangesAsync();
        ServeItemWith(BookWithA150MinuteFile());
        YotoGivesEachUploadItsOwnSha();
        var cards = CaptureCardContent();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), failed.Id);

        VerifyTrackUploads(Times.Exactly(2));   // piece 3 and the last file
        VerifySplits(Times.Once());
        var mappings = (await ReadTransferAsync(failed.Id)).TrackMappings
            .OrderBy(m => m.ChapterIndex).ThenBy(m => m.StartTime).ToList();
        mappings.Select(m => (m.AbsFileIno, m.PartNumber, m.YotoTranscodedSha256)).Should().Equal(
            ("ino-a", null, "sha-a"),
            ("ino-long", 1, "sha-piece-1"),
            ("ino-long", 2, "sha-piece-2"),
            ("ino-long", 3, "sha-1"),
            ("ino-c", null, "sha-2"));
        mappings[1].Id.Should().Be(first.Id);
        mappings[2].Id.Should().Be(second.Id);
        cards.Single().Chapters.SelectMany(c => c.Tracks).Select(t => t.TrackUrl).Should().Equal(
            "yoto:#sha-a", "yoto:#sha-piece-1", "yoto:#sha-piece-2", "yoto:#sha-1", "yoto:#sha-2");
    }

    [Fact]
    public async Task TransferBookAsync_Retry_EveryPieceAlreadyOnYotoNeedsNoDownloadOrSplit()
    {
        var user = await SeedUserAsync();
        var failed = TestData.CreateCardTransfer(user.Id, status: TransferStatus.Failed);
        failed.CanAutoRetry = true;
        _db.CardTransfers.Add(failed);
        _db.TrackMappings.AddRange(
            EarlierPiece(failed.Id, "ino-long", 1, 1, 3, 9000, "sha-piece-1"),
            EarlierPiece(failed.Id, "ino-long", 1, 2, 3, 9000, "sha-piece-2"),
            EarlierPiece(failed.Id, "ino-long", 1, 3, 3, 9000, "sha-piece-3"));
        await _db.SaveChangesAsync();
        ServeItemWith(BookWithA150MinuteFile());

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), failed.Id);

        VerifySplits(Times.Never());
        VerifyTrackUploads(Times.Exactly(2));   // only the two short files
        _absService.Verify(s => s.DownloadAudioFileWithMetadataAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "ino-long", It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task TransferBookAsync_AnEarlierWholeUploadOfALongFile_IsNotReusedForItsPieces()
    {
        var user = await SeedUserAsync();
        var earlier = TestData.CreateCardTransfer(user.Id, "older-item", status: TransferStatus.Completed);
        _db.CardTransfers.Add(earlier);
        _db.TrackMappings.Add(EarlierTrack(earlier.Id, "ino-long", 1, 0, 9000, "sha-whole"));
        await _db.SaveChangesAsync();
        ServeItemWith(BookWithA150MinuteFile());
        YotoGivesEachUploadItsOwnSha();
        var cards = CaptureCardContent();

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        VerifyTrackUploads(Times.Exactly(5));
        cards.Single().Chapters.SelectMany(c => c.Tracks).Select(t => t.TrackUrl).Should().NotContain("yoto:#sha-whole");
    }

    [Fact]
    public async Task TransferBookAsync_PieceFilesAndTheirSource_AreDeletedWhenTheTransferEnds()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithA150MinuteFile());
        var segments = new List<string>();
        _chapterExtractor.Setup(c => c.SplitAtAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<double> points, string _, IProgress<FfmpegProgress> _, CancellationToken _) =>
            {
                var made = Enumerable.Range(0, points.Count + 1).Select(_ => NewSegmentFile()).ToList();
                segments.AddRange(made);
                return made;
            });

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        segments.Should().HaveCount(3).And.OnlyContain(path => !File.Exists(path));
    }

    [Fact]
    public void BookCapacity_Splits_NamesEachTrackThatWillBeSplitAndIntoHowManyParts()
    {
        var media = BookWithOneLongFile().Media!;
        var calculator = new Core.Services.CardCapacityCalculator(new Core.Configuration.YotoCardLimits());
        var splitter = new TrackSplitter(_chapterExtractor.Object, calculator, Mock.Of<Microsoft.Extensions.Logging.ILogger<TrackSplitter>>());

        BookCapacity.Splits(media, new Core.Services.TrackPlanner(new Core.Configuration.YotoCardLimits()), splitter)
            .Should().Equal(new Core.DTOs.Transfer.TrackSplitNotice(2, LongTrackSeconds, 30));
    }

    private string NewSegmentFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_segment_{Guid.NewGuid():N}.m4a");
        File.WriteAllBytes(path, new byte[100]);
        _extractedChapterFiles.Add(path);
        return path;
    }
}
