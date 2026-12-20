using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.DTOs.Audiobookshelf;
using AudioYotoShelf.Core.DTOs.Transfer;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Services.BackgroundJobs;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// A track Yoto would not transcode held the transfer for 30 minutes and then failed it with no way
// forward, and a Hangfire re-run undid the watchdog's Failed (#233).
public partial class TransferOrchestratorTests
{
    // Just under the per-track limit, so the book transfer uploads it whole. A longer track is split
    // into pieces before upload (#232) and never reaches Yoto as one file.
    private const double FiftyFiveMinutes = 55 * 60;

    /// <summary>A three-file book whose second file is 55 minutes and 1.69 GB: the slow track of #233, within the limit.</summary>
    private static AbsLibraryItem BookWithASlowSecondTrack() => TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
        audioFiles:
        [
            TestData.CreateAbsAudioFile(1, "ino-1", duration: 1320, size: 20_000_000),
            TestData.CreateAbsAudioFile(2, "ino-2", duration: FiftyFiveMinutes, size: 1_690_000_000),
            TestData.CreateAbsAudioFile(3, "ino-3", duration: 1200, size: 18_000_000),
        ],
        chapters:
        [
            TestData.CreateAbsChapter(0, "Pt(1)", 0, 1320),
            TestData.CreateAbsChapter(1, "Pt(2)", 1320, 1320 + FiftyFiveMinutes),
            TestData.CreateAbsChapter(2, "Pt(3)", 1320 + FiftyFiveMinutes, 2520 + FiftyFiveMinutes),
        ]));

    private static CreateTransferRequest OversizedRequest() => TestData.CreateTransferRequest() with { AllowOversized = true };

    /// <summary>Yoto transcodes every upload except the <paramref name="failingUpload"/>th (1-based), which it never finishes.</summary>
    private List<YotoTranscodeWait> YotoNeverTranscodesUpload(int failingUpload)
    {
        var waits = new List<YotoTranscodeWait>();
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Stream _, long _, string _, IProgress<int>? _, YotoTranscodeWait wait, CancellationToken _) =>
            {
                waits.Add(wait);
                return waits.Count == failingUpload
                    ? throw new YotoTranscodeTimeoutException("up-2", wait.Timeout)
                    : new YotoTranscodeResult($"sha-{waits.Count}", "opus", null, null);
            });
        return waits;
    }

    private int TrackUploads() =>
        _yotoService.Invocations.Count(i => i.Method.Name == nameof(IYotoService.UploadAndTranscodeAsync));

    private async Task<Guid> SeedTransferElsewhereAsync(Guid userId, TransferStatus status, string? error = null)
    {
        await using var other = _dbFixture.NewContext();
        var transfer = TestData.CreateCardTransfer(userId, status: status);
        transfer.ErrorMessage = error;
        transfer.LastProgressAt = _clock.GetUtcNow().AddHours(-1);
        other.CardTransfers.Add(transfer);
        await other.SaveChangesAsync();
        return transfer.Id;
    }

    // --- The poll budget follows the track's length

    [Fact]
    public async Task TransferBookAsync_GivesEachTrackATranscodeWaitFromItsLength()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithASlowSecondTrack());
        var waits = YotoNeverTranscodesUpload(failingUpload: 0);

        await _sut.TransferBookAsync(user.Id, OversizedRequest());

        var timeouts = new TransferTimeouts();
        waits.Select(w => w.Timeout).Should().Equal(
            timeouts.TranscodeTimeoutFor(1320), timeouts.TranscodeTimeoutFor(FiftyFiveMinutes), timeouts.TranscodeTimeoutFor(1200));
        // Splitting keeps every uploaded track within an hour, so at the defaults the per-hour
        // allowance never rises above the floor here; the scaling is covered by TransferTimeoutsTests.
        waits.Should().OnlyContain(w => w.Timeout == timeouts.TranscodeTimeoutFloor);
    }

    // --- Every answered poll is a heartbeat

    [Fact]
    public async Task UploadTracks_EveryPollYotoAnswers_IsProgressForTheWatchdogEvenWithoutAPercentage()
    {
        var (_, transfer) = await SeedTransferAsync();
        var mapping = TestData.CreateTrackMapping(transfer.Id, "ino-1");
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();
        var updates = CaptureNotifications();
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Stream _, long _, string _, IProgress<int>? _, YotoTranscodeWait wait, CancellationToken _) =>
            {
                foreach (var seconds in new[] { 5, 720, 725, 780 })
                    wait.Polled!.Report(new YotoTranscodePoll(TimeSpan.FromSeconds(seconds), wait.Timeout, null, null));
                return new YotoTranscodeResult("sha", "opus", null, null);
            });

        await _sut.UploadTracksAsync("token", [mapping], [], transfer, CancellationToken.None);

        updates.Select(u => u.CurrentStep).Where(s => s!.StartsWith("Waiting")).Should().Equal(
            "Waiting for Yoto to transcode track 1/1 (12 min)",
            "Waiting for Yoto to transcode track 1/1 (13 min)");
        _heartbeat.Verify(h => h.TransferProgressedAsync(transfer.Id, "Waiting for Yoto to transcode track 1/1 (12 min)"),
            Times.Exactly(2), "the repeat at 12 min is a heartbeat without a live message");
    }

    [Theory]
    [InlineData(5, null, "Transcoding track 2/23 on Yoto…")]
    [InlineData(720, null, "Waiting for Yoto to transcode track 2/23 (12 min)")]
    [InlineData(3900, null, "Waiting for Yoto to transcode track 2/23 (1 h 5 min)")]
    [InlineData(720, 45, "Transcoding track 2/23 on Yoto… 45%")]
    public void DescribeTranscodeWait_SaysHowLongItHasBeenWhenYotoGivesNoPercentage(int seconds, int? percent, string expected)
    {
        var poll = new YotoTranscodePoll(TimeSpan.FromSeconds(seconds), TimeSpan.FromMinutes(30), null, percent);

        TransferOrchestrator.DescribeTranscodeWait(poll, 2, 23).Should().Be(expected);
    }

    // --- A track Yoto would not transcode fails the transfer with a message that names it

    [Fact]
    public async Task TransferBookAsync_ATrackYotoNeverTranscodes_FailsNamingTheTrackAndOffersToSkipIt()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithASlowSecondTrack());
        YotoNeverTranscodesUpload(failingUpload: 2);
        var transferId = Guid.NewGuid();

        var act = () => _sut.TransferBookAsync(user.Id, OversizedRequest(), transferId);

        await act.Should().ThrowAsync<TrackTranscodeFailedException>();
        var stored = await ReadTransferAsync(transferId);
        stored.Status.Should().Be(TransferStatus.Failed);
        stored.CanAutoRetry.Should().BeFalse();
        stored.ErrorMessage.Should().Be(
            "Yoto did not transcode track 2 'Pt(2)' (55 min, 1.69 GB) within 30 min. Skip this track to finish the card " +
            "without it, or split the file into shorter parts in Audiobookshelf and send the book again. " +
            "Tracks already on Yoto are kept.");
        stored.TrackMappings.Single(tm => tm.TranscodeFailed).AbsFileIno.Should().Be("ino-2");
        var failedTrack = TransferResponses.From(stored).FailedTrack;
        failedTrack.Should().NotBeNull();
        (failedTrack!.TrackNumber, failedTrack.Title, failedTrack.SizeBytes).Should().Be((2, "Pt(2)", 1_690_000_000L));
        failedTrack.Actions.Should().Equal(FailedTrackAction.Skip);
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_Skip_FinishesTheCardWithoutTheTrackAndKeepsTheOnesOnYoto()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithASlowSecondTrack());
        YotoNeverTranscodesUpload(failingUpload: 2);
        var transferId = Guid.NewGuid();
        await FluentActions.Awaiting(() => _sut.TransferBookAsync(user.Id, OversizedRequest(), transferId))
            .Should().ThrowAsync<TrackTranscodeFailedException>();

        (await CreateSut(_configuration, _dbFixture.NewContext()).ResolveFailedTrackAsync(transferId, FailedTrackAction.Skip))
            .Should().Be(FailedTrackOutcome.Reopened);
        var result = await CreateSut(_configuration, _dbFixture.NewContext()).RetryTransferAsync(transferId);

        result.Status.Should().Be(TransferStatus.Completed);
        TrackUploads().Should().Be(3, "track 1 is not uploaded again and track 2 not at all; only track 3 is new");
        CardsSentToYoto().Single().Chapters.Select(c => c.Title).Should().Equal("Pt(1)", "Pt(3)");
        var stored = await ReadTransferAsync(transferId);
        stored.TrackMappings.Single(tm => tm.AbsFileIno == "ino-2").Skipped.Should().BeTrue();
        result.FailedTrack.Should().BeNull();
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_TheOnlyTrack_CannotBeSkipped()
    {
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-1", duration: FiftyFiveMinutes)], chapters: [])));
        YotoNeverTranscodesUpload(failingUpload: 1);
        var transferId = Guid.NewGuid();
        await FluentActions.Awaiting(() => _sut.TransferBookAsync(user.Id, OversizedRequest(), transferId))
            .Should().ThrowAsync<TrackTranscodeFailedException>();

        var outcome = await CreateSut(_configuration, _dbFixture.NewContext()).ResolveFailedTrackAsync(transferId, FailedTrackAction.Skip);

        outcome.Should().Be(FailedTrackOutcome.NotOffered);
        var stored = await ReadTransferAsync(transferId);
        stored.Status.Should().Be(TransferStatus.Failed);
        stored.ErrorMessage.Should().EndWith("within 30 min. Split the file into shorter parts in Audiobookshelf and send the book again.");
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_Split_IsNotOfferedYet()
    {
        var user = await SeedUserAsync();
        ServeItemWith(BookWithASlowSecondTrack());
        YotoNeverTranscodesUpload(failingUpload: 2);
        var transferId = Guid.NewGuid();
        await FluentActions.Awaiting(() => _sut.TransferBookAsync(user.Id, OversizedRequest(), transferId))
            .Should().ThrowAsync<TrackTranscodeFailedException>();

        var outcome = await CreateSut(_configuration, _dbFixture.NewContext()).ResolveFailedTrackAsync(transferId, FailedTrackAction.Split);

        outcome.Should().Be(FailedTrackOutcome.NotOffered);
        (await ReadTransferAsync(transferId)).Status.Should().Be(TransferStatus.Failed);
    }

    [Fact]
    public async Task ResolveFailedTrackAsync_ATransferThatFailedForAnotherReason_HasNoTrackToResolve()
    {
        var user = await SeedUserAsync();
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.Failed, "No progress for 30 minutes");

        (await _sut.ResolveFailedTrackAsync(transferId, FailedTrackAction.Skip)).Should().Be(FailedTrackOutcome.NoFailedTrack);
    }

    // --- A run must not overwrite a status the watchdog or Cancel wrote

    [Fact]
    public async Task TransferBookAsync_AHangfireRerunOfATransferTheWatchdogFailed_LeavesItFailed()
    {
        // The issue's sequence: shutdown leaves the row UploadingToYoto, the startup watchdog fails it,
        // and a second later Hangfire runs the job it re-queued at shutdown.
        var user = await SeedUserAsync();
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.UploadingToYoto);
        await using (var watchdogDb = _dbFixture.NewContext())
        {
            var watchdog = new TransferWatchdog(watchdogDb, _runs, new TransferTimeouts(), _clock,
                _notifier.Object, Mock.Of<ICardSetProgressNotifier>(), NullLogger<TransferWatchdog>.Instance);
            (await watchdog.FailStalledAsync(CancellationToken.None)).Should().Be(1);
        }

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        (result.Status, result.ErrorMessage).Should().Be((TransferStatus.Failed, WatchdogReason));
        (await ReadTransferAsync(transferId)).Status.Should().Be(TransferStatus.Failed);
        _absService.Verify(s => s.GetLibraryItemAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(TransferStatus.Failed)]
    [InlineData(TransferStatus.Cancelled)]
    public async Task TransferBookAsync_AStatusWrittenAfterTheRunReadTheRow_IsNotOverwritten(TransferStatus writtenElsewhere)
    {
        // The run's context still holds the row as UploadingToYoto, so only the status check on the
        // save itself can see the watchdog's or Cancel's write.
        var user = await SeedUserAsync();
        var transfer = TestData.CreateCardTransfer(user.Id, status: TransferStatus.UploadingToYoto);
        _db.CardTransfers.Add(transfer);
        await _db.SaveChangesAsync();
        await using (var other = _dbFixture.NewContext())
        {
            var row = await other.CardTransfers.SingleAsync(t => t.Id == transfer.Id);
            row.Status = writtenElsewhere;
            row.ErrorMessage = "written elsewhere";
            await other.SaveChangesAsync();
        }

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transfer.Id);

        (result.Status, result.ErrorMessage).Should().Be((writtenElsewhere, "written elsewhere"));
        var stored = await ReadTransferAsync(transfer.Id);
        (stored.Status, stored.ErrorMessage).Should().Be((writtenElsewhere, "written elsewhere"));
        VerifyTrackUploads(Times.Never());
    }

    [Fact]
    public async Task RetryTransferAsync_AfterThePersonPressedRetry_RunsATransferTheWatchdogFailed()
    {
        var user = await SeedUserAsync();
        ServeItemWith(TestData.CreateAbsLibraryItem());
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.Failed, WatchdogReason);

        (await CreateSut(_configuration, _dbFixture.NewContext()).PrepareRetryAsync(transferId)).Should().BeTrue();
        var result = await _sut.RetryTransferAsync(transferId);

        result.Status.Should().Be(TransferStatus.Completed);
    }

    [Fact]
    public async Task RetryTransferAsync_ARerunOfTheRetryJobAfterTheWatchdogFailedIt_LeavesItFailed()
    {
        var user = await SeedUserAsync();
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.Failed, WatchdogReason);

        var result = await _sut.RetryTransferAsync(transferId);

        result.Status.Should().Be(TransferStatus.Failed);
        VerifyTrackUploads(Times.Never());
    }

    [Fact]
    public async Task PrepareRetryAsync_TwoRetriesAtOnce_OnlyOneReopensTheTransfer()
    {
        var user = await SeedUserAsync();
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.Failed, WatchdogReason);
        await using var firstDb = _dbFixture.NewContext();
        await using var secondDb = _dbFixture.NewContext();
        var first = CreateSut(_configuration, firstDb);
        var second = CreateSut(_configuration, secondDb);
        // Both read the row as Failed before either saves.
        await firstDb.CardTransfers.SingleAsync(t => t.Id == transferId);
        await secondDb.CardTransfers.SingleAsync(t => t.Id == transferId);

        var outcomes = new[] { await first.PrepareRetryAsync(transferId), await second.PrepareRetryAsync(transferId) };

        outcomes.Should().Equal(true, false);
    }

    [Fact]
    public async Task TransferBookAsync_AnErrorHangfireRetries_LetsTheJobsNextRunStart()
    {
        var user = await SeedUserAsync();
        _absService.SetupSequence(s => s.GetLibraryItemAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Audiobookshelf is restarting"))
            .ReturnsAsync(TestData.CreateAbsLibraryItem());
        var transferId = Guid.NewGuid();

        await FluentActions.Awaiting(() => _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId))
            .Should().ThrowAsync<HttpRequestException>();
        (await ReadTransferAsync(transferId)).CanAutoRetry.Should().BeTrue();
        var rerun = await CreateSut(_configuration, _dbFixture.NewContext())
            .TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        rerun.Status.Should().Be(TransferStatus.Completed);
        (await ReadTransferAsync(transferId)).CanAutoRetry.Should().BeFalse();
    }

    [Fact]
    public async Task TransferBookAsync_ACompletedTransfer_IsNotSentAgainByARerun()
    {
        var user = await SeedUserAsync();
        var transferId = await SeedTransferElsewhereAsync(user.Id, TransferStatus.Completed);

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest(), transferId);

        result.Status.Should().Be(TransferStatus.Completed);
        VerifyTrackUploads(Times.Never());
    }

    [Theory]
    [InlineData(TransferStatus.Pending, false, true)]
    [InlineData(TransferStatus.UploadingToYoto, false, true)]
    [InlineData(TransferStatus.Failed, true, true)]
    [InlineData(TransferStatus.Failed, false, false)]
    [InlineData(TransferStatus.Cancelled, false, false)]
    [InlineData(TransferStatus.Completed, false, false)]
    public void MayRun_LetsARunStartOnlyWhereNobodyEndedTheTransferForGood(TransferStatus status, bool canAutoRetry, bool expected)
    {
        var transfer = TestData.CreateCardTransfer(status: status);
        transfer.CanAutoRetry = canAutoRetry;

        TransferOrchestrator.MayRun(transfer).Should().Be(expected);
    }
}
