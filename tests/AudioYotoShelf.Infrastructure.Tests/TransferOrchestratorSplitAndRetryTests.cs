using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.DTOs.Audiobookshelf;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// "Split and retry" cuts a track Yoto would not transcode into shorter pieces (#244).
public partial class TransferOrchestratorTests
{
    private async Task<Guid> FailTheSecondTrackAsync(UserConnection user, AbsLibraryItem? item = null)
    {
        ServeItemWith(item ?? BookWithASlowSecondTrack());
        YotoNeverTranscodesUpload(failingUpload: 2);
        var transferId = Guid.NewGuid();
        await FluentActions.Awaiting(() => _sut.TransferBookAsync(user.Id, OversizedRequest(), transferId))
            .Should().ThrowAsync<TrackTranscodeFailedException>();
        return transferId;
    }

    private async Task<FailedTrackOutcome> ResolveAsync(Guid transferId, FailedTrackAction action) =>
        await CreateSut(_configuration, _dbFixture.NewContext()).ResolveFailedTrackAsync(transferId, action);

    private static List<(string Ino, double Start, double End, int? Part, int? Count)> Layout(IEnumerable<TrackMapping> rows) =>
        rows.OrderBy(m => m.ChapterIndex).ThenBy(m => m.StartTime)
            .Select(m => (m.AbsFileIno, m.StartTime, m.EndTime, m.PartNumber, m.PartCount)).ToList();

    // Three 50-minute pieces of a 150-minute file: pieces 1 and 2 are on Yoto, piece 3 is the one Yoto would not transcode.
    private async Task<Guid> SeedThreePiecesWithTheLastFailedAsync(Guid userId)
    {
        var failed = TestData.CreateCardTransfer(userId, status: TransferStatus.Failed);
        _db.CardTransfers.Add(failed);
        var third = EarlierPiece(failed.Id, "ino-long", 1, 3, 3, 9000, sha: null);
        third.TranscodeFailed = true;
        _db.TrackMappings.AddRange(
            EarlierTrack(failed.Id, "ino-a", 0, 0, 600, "sha-a"),
            EarlierPiece(failed.Id, "ino-long", 1, 1, 3, 9000, "sha-piece-1"),
            EarlierPiece(failed.Id, "ino-long", 1, 2, 3, 9000, "sha-piece-2"),
            third);
        await _db.SaveChangesAsync();
        return failed.Id;
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_Split_ReplacesTheTrackWithHalvesAndKeepsEveryOtherRow()
    {
        var user = await SeedUserAsync();
        var transferId = await FailTheSecondTrackAsync(user);
        var before = (await ReadTransferAsync(transferId)).TrackMappings.ToDictionary(m => m.Id);
        var failedId = before.Values.Single(m => m.TranscodeFailed).Id;

        (await ResolveAsync(transferId, FailedTrackAction.Split)).Should().Be(FailedTrackOutcome.Reopened);

        var stored = await ReadTransferAsync(transferId);
        stored.Status.Should().Be(TransferStatus.Pending);
        stored.ErrorMessage.Should().BeNull();
        stored.TrackMappings.Should().NotContain(m => m.Id == failedId).And.OnlyContain(m => !m.TranscodeFailed);
        Layout(stored.TrackMappings).Should().Equal(
            ("ino-1", 0.0, 1320.0, null, null),
            ("ino-2", 0.0, FiftyFiveMinutes / 2, 1, 2),
            ("ino-2", FiftyFiveMinutes / 2, FiftyFiveMinutes, 2, 2),
            ("ino-3", 0.0, 1200.0, null, null));
        stored.TrackMappings.Where(m => m.AbsFileIno == "ino-2").Select(m => m.DisplayTitle)
            .Should().Equal("Pt(2) - Part 1 of 2", "Pt(2) - Part 2 of 2");
        var onYoto = stored.TrackMappings.Single(m => m.AbsFileIno == "ino-1");
        (onYoto.Id, onYoto.YotoTranscodedSha256).Should().Be((before.Values.Single(m => m.AbsFileIno == "ino-1").Id, "sha-1"));
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_Split_ThenRetry_UploadsOnlyTheNewPiecesAndTheTrackNotYetSent()
    {
        var user = await SeedUserAsync();
        var transferId = await FailTheSecondTrackAsync(user);
        await ResolveAsync(transferId, FailedTrackAction.Split);

        var result = await CreateSut(_configuration, _dbFixture.NewContext()).RetryTransferAsync(transferId);

        result.Status.Should().Be(TransferStatus.Completed);
        TrackUploads().Should().Be(2 + 3, "track 1 and the failed upload before, then two pieces and track 3");
        _chapterExtractor.Verify(c => c.SplitAtAsync(
            It.IsAny<string>(), It.Is<IReadOnlyList<double>>(p => p.SequenceEqual(new[] { FiftyFiveMinutes / 2 })), "m4a",
            It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()), Times.Once());
        CardsSentToYoto().Single().Chapters.Select(c => c.Title).Should().Equal(
            "Pt(1)", "Pt(2) - Part 1 of 2", "Pt(2) - Part 2 of 2", "Pt(3)");
        result.FailedTrack.Should().BeNull();
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_Split_ThenARetryWithoutAnyOtherChange_KeepsThePiecesTheSameLength()
    {
        var user = await SeedUserAsync();
        var transferId = await FailTheSecondTrackAsync(user);
        await ResolveAsync(transferId, FailedTrackAction.Split);

        // Every run rebuilds the track list from Audiobookshelf; the person's choice must survive it.
        YotoNeverTranscodesUpload(failingUpload: 99);
        await CreateSut(_configuration, _dbFixture.NewContext()).RetryTransferAsync(transferId);

        (await StoredMappingsAsync(transferId)).Where(m => m.AbsFileIno == "ino-2")
            .OrderBy(m => m.StartTime).Select(m => (m.StartTime, m.EndTime, m.PartNumber, m.PartCount))
            .Should().Equal((0.0, FiftyFiveMinutes / 2, 1, 2), (FiftyFiveMinutes / 2, FiftyFiveMinutes, 2, 2));
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_Split_ALongerTrackIsCutAtTheLimitWhenHalvingWouldStillBeOverIt()
    {
        // A 3-hour track from before the splitter existed: halves would be 90 minutes, over the 60 minute limit.
        var user = await SeedUserAsync();
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.Failed, "Yoto did not transcode track 1");
        await using (var seed = _dbFixture.NewContext())
        {
            var whole = TestData.CreateTrackMapping(transferId, "ino-long", "Long", 0);
            whole.EndTime = 3 * 3600;
            whole.TranscodeFailed = true;
            seed.TrackMappings.Add(whole);
            await seed.SaveChangesAsync();
        }

        (await ResolveAsync(transferId, FailedTrackAction.Split)).Should().Be(FailedTrackOutcome.Reopened);

        var layout = Layout((await ReadTransferAsync(transferId)).TrackMappings);
        layout.Should().HaveCount(3).And.OnlyContain(p => p.End - p.Start <= new YotoCardLimits().MaxTrackDurationSeconds);
        layout.Select(p => (p.Part, p.Count)).Should().Equal((1, 3), (2, 3), (3, 3));
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_SplitOfAPiece_NumbersTheWholeChapterAgainAndKeepsThePiecesOnYoto()
    {
        var user = await SeedUserAsync();
        var transferId = await SeedThreePiecesWithTheLastFailedAsync(user.Id);
        var before = (await ReadTransferAsync(transferId)).TrackMappings
            .Where(m => m.YotoTranscodedSha256 is not null).ToDictionary(m => m.Id, m => (m.StartTime, m.EndTime, m.YotoTranscodedSha256));

        (await ResolveAsync(transferId, FailedTrackAction.Split)).Should().Be(FailedTrackOutcome.Reopened);

        var stored = (await ReadTransferAsync(transferId)).TrackMappings;
        Layout(stored).Should().Equal(
            ("ino-a", 0.0, 600.0, null, null),
            ("ino-long", 0.0, 3000.0, 1, 4),
            ("ino-long", 3000.0, 6000.0, 2, 4),
            ("ino-long", 6000.0, 7500.0, 3, 4),
            ("ino-long", 7500.0, 9000.0, 4, 4));
        stored.Where(m => before.ContainsKey(m.Id)).Select(m => (m.Id, m.StartTime, m.EndTime, m.YotoTranscodedSha256))
            .Should().BeEquivalentTo(before.Select(b => (b.Key, b.Value.StartTime, b.Value.EndTime, b.Value.YotoTranscodedSha256)));
        stored.Where(m => m.AbsFileIno == "ino-long").Select(m => m.DisplayTitle).Should().Equal(
            "chapter1.mp3 - Part 1 of 4", "chapter1.mp3 - Part 2 of 4", "chapter1.mp3 - Part 3 of 4", "chapter1.mp3 - Part 4 of 4");
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_SplitOfAPiece_ThenRetry_UploadsOnlyTheNewPiecesWithTheChaptersNumbering()
    {
        var user = await SeedUserAsync();
        var transferId = await SeedThreePiecesWithTheLastFailedAsync(user.Id);
        ServeItemWith(BookWithA150MinuteFile());
        YotoGivesEachUploadItsOwnSha();
        var cards = CaptureCardContent();
        await ResolveAsync(transferId, FailedTrackAction.Split);

        var result = await CreateSut(_configuration, _dbFixture.NewContext()).RetryTransferAsync(transferId);

        result.Status.Should().Be(TransferStatus.Completed);
        VerifyTrackUploads(Times.Exactly(3));   // the two new pieces and the last file
        // The one pass that cuts the file at the chapter's real boundaries, not at four equal parts.
        _chapterExtractor.Verify(c => c.SplitAtAsync(
            It.IsAny<string>(), It.Is<IReadOnlyList<double>>(p => p.SequenceEqual(new[] { 3000.0, 6000.0, 7500.0 })), "m4a",
            It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()), Times.Once());
        Layout(await StoredMappingsAsync(transferId)).Should().Equal(
            ("ino-a", 0.0, 600.0, null, null),
            ("ino-long", 0.0, 3000.0, 1, 4),
            ("ino-long", 3000.0, 6000.0, 2, 4),
            ("ino-long", 6000.0, 7500.0, 3, 4),
            ("ino-long", 7500.0, 9000.0, 4, 4),
            ("ino-c", 0.0, 600.0, null, null));
        cards.Single().Chapters.Select(c => c.Title).Should().Equal(
            "chapter0.mp3", "chapter1.mp3 - Part 1 of 4", "chapter1.mp3 - Part 2 of 4",
            "chapter1.mp3 - Part 3 of 4", "chapter1.mp3 - Part 4 of 4", "chapter2.mp3");
        cards.Single().Chapters.SelectMany(c => c.Tracks).Select(t => t.TrackUrl).Should().Equal(
            "yoto:#sha-a", "yoto:#sha-piece-1", "yoto:#sha-piece-2", "yoto:#sha-1", "yoto:#sha-2", "yoto:#sha-3");
        VerifyIconGenerations("chapter1.mp3", Times.Once());   // the four pieces share the chapter's icon
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_Split_ThenTheFileChangesLength_TheRetryPlansTheTrackAgain()
    {
        // Rescanned in Audiobookshelf since the split: the pieces no longer cover the file, so they are not the layout.
        var user = await SeedUserAsync();
        var transferId = await FailTheSecondTrackAsync(user);
        await ResolveAsync(transferId, FailedTrackAction.Split);
        const double rescanned = FiftyFiveMinutes + 60;
        ServeItemWith(TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
            audioFiles:
            [
                TestData.CreateAbsAudioFile(1, "ino-1", duration: 1320, size: 20_000_000),
                TestData.CreateAbsAudioFile(2, "ino-2", duration: rescanned, size: 1_690_000_000),
                TestData.CreateAbsAudioFile(3, "ino-3", duration: 1200, size: 18_000_000),
            ],
            chapters: [])));
        YotoNeverTranscodesUpload(failingUpload: 99);

        await CreateSut(_configuration, _dbFixture.NewContext()).RetryTransferAsync(transferId);

        (await StoredMappingsAsync(transferId)).Where(m => m.AbsFileIno == "ino-2")
            .Select(m => (m.StartTime, m.EndTime, m.PartNumber, m.PartCount))
            .Should().Equal((0.0, rescanned, (int?)null, (int?)null));
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_SplitOfAChapterOfASingleFileBook_CutsThePiecesFromTheExtractedChapter()
    {
        var user = await SeedUserAsync();
        var item = TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-1", 4800)],
            chapters: [TestData.CreateAbsChapter(0, "Prologue", 0, 1200), TestData.CreateAbsChapter(1, "Long", 1200, 4800)]));
        var transferId = await FailTheSecondTrackAsync(user, item);

        (await ResolveAsync(transferId, FailedTrackAction.Split)).Should().Be(FailedTrackOutcome.Reopened);
        var result = await CreateSut(_configuration, _dbFixture.NewContext()).RetryTransferAsync(transferId);

        result.Status.Should().Be(TransferStatus.Completed);
        _chapterExtractor.Verify(c => c.SplitAtAsync(
            It.IsAny<string>(), It.Is<IReadOnlyList<double>>(p => p.SequenceEqual(new[] { 1800.0 })), "m4a",
            It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()), Times.Once());
        CardsSentToYoto().Single().Chapters.Select(c => c.Title).Should().Equal(
            "Prologue", "Long - Part 1 of 2", "Long - Part 2 of 2");
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_SplitOfATransferWhoseStatusChanged_IsRefusedAndTheNewStatusStands()
    {
        var user = await SeedUserAsync();
        var transferId = await FailTheSecondTrackAsync(user);

        // Cancel lands between the read and the save; the clock is read once, while the row is reopened.
        var clock = new CallbackTimeProvider(_clock, () =>
        {
            using var other = _dbFixture.NewContext();
            var row = other.CardTransfers.Single(t => t.Id == transferId);
            row.Status = TransferStatus.Cancelled;
            other.SaveChanges();
        });
        var db = _dbFixture.NewContext();
        var sut = new TransferOrchestrator(
            db, _absService.Object, _yotoService.Object,
            new IconLookup(db, _iconService.Object, _yotoService.Object, _publicIcons.Object, Mock.Of<ILogger<IconLookup>>()),
            _ageService.Object,
            _chapterExtractor.Object,
            new TrackSplitter(_chapterExtractor.Object, new CardCapacityCalculator(new YotoCardLimits()), Mock.Of<ILogger<TrackSplitter>>()),
            new TrackPlanner(new YotoCardLimits()), new CardCapacityCalculator(new YotoCardLimits()),
            _notifier.Object, _configuration, _metrics, _runs, _heartbeat.Object, new TransferTimeouts(), clock,
            Mock.Of<ILogger<TransferOrchestrator>>());

        (await sut.ResolveFailedTrackAsync(transferId, FailedTrackAction.Split)).Should().Be(FailedTrackOutcome.NoFailedTrack);

        var stored = await ReadTransferAsync(transferId);
        stored.Status.Should().Be(TransferStatus.Cancelled);
        // That the rows are left alone too is checked on Postgres, which rolls the save back (the
        // in-memory provider applies it row by row): SplitFailedTrackAtomicityIntegrationTests.
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_ATrackThatIsAlreadyShort_CannotBeSplit()
    {
        var user = await SeedUserAsync();
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.Failed, "Yoto did not transcode track 2");
        await using (var seed = _dbFixture.NewContext())
        {
            var other = TestData.CreateTrackMapping(transferId, "ino-1", "One", 0);
            var failed = TestData.CreateTrackMapping(transferId, "ino-2", "Two", 1);
            failed.TranscodeFailed = true;   // 300 seconds, below twice the minimum piece
            seed.TrackMappings.AddRange(other, failed);
            await seed.SaveChangesAsync();
        }

        (await ResolveAsync(transferId, FailedTrackAction.Split)).Should().Be(FailedTrackOutcome.NotOffered);

        var stored = await ReadTransferAsync(transferId);
        stored.Status.Should().Be(TransferStatus.Failed);
        stored.TrackMappings.Should().HaveCount(2);
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_ATrackWithNoScannedLength_IsNotOfferedSplit()
    {
        // Audiobookshelf reported 0 for the file (#240), so there is no length to divide into pieces.
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
            audioFiles:
            [
                TestData.CreateAbsAudioFile(1, "ino-1", duration: 1320, size: 20_000_000),
                TestData.CreateAbsAudioFile(2, "ino-2", duration: 0, size: 1_690_000_000),
            ],
            chapters: [])));
        YotoNeverTranscodesUpload(failingUpload: 2);
        var transferId = Guid.NewGuid();
        await FluentActions.Awaiting(() => _sut.TransferBookAsync(user.Id, OversizedRequest(), transferId))
            .Should().ThrowAsync<TrackTranscodeFailedException>();

        var stored = await ReadTransferAsync(transferId);
        TransferResponses.From(stored).FailedTrack!.Actions.Should().Equal(FailedTrackAction.Skip);
        stored.ErrorMessage.Should().Contain("Skip this track to finish the card without it, or split the file");
        (await ResolveAsync(transferId, FailedTrackAction.Split)).Should().Be(FailedTrackOutcome.NotOffered);
        (await ReadTransferAsync(transferId)).Status.Should().Be(TransferStatus.Failed);
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_AFailureOnANewPiece_OffersSkipAndSplitAgainWhileItIsLongEnough()
    {
        var user = await SeedUserAsync();
        var transferId = await FailTheSecondTrackAsync(user);
        await ResolveAsync(transferId, FailedTrackAction.Split);
        YotoNeverTranscodesUpload(failingUpload: 1);

        await FluentActions.Awaiting(() => CreateSut(_configuration, _dbFixture.NewContext()).RetryTransferAsync(transferId))
            .Should().ThrowAsync<TrackTranscodeFailedException>();

        var failed = TransferResponses.From(await ReadTransferAsync(transferId)).FailedTrack!;
        (failed.Title, failed.Duration).Should().Be(("Pt(2) - Part 1 of 2", FiftyFiveMinutes / 2));
        failed.Actions.Should().Equal(FailedTrackAction.Skip, FailedTrackAction.Split);
    }

    private sealed class CallbackTimeProvider(TimeProvider inner, Action onFirstRead) : TimeProvider
    {
        private bool _fired;

        public override DateTimeOffset GetUtcNow()
        {
            if (!_fired)
            {
                _fired = true;
                onFirstRead();
            }
            return inner.GetUtcNow();
        }
    }
}
