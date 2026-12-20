using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;

namespace AudioYotoShelf.Infrastructure.Tests;

public class FailedTracksTests
{
    [Theory]
    [InlineData(1_690_000_000, "1.69 GB")]
    [InlineData(1_000_000_000, "1 GB")]
    [InlineData(512_400_000, "512 MB")]
    [InlineData(0, "0 MB")]
    public void SizeText_ReadsAsAFileManagerShowsIt(long bytes, string expected)
    {
        FailedTracks.SizeText(bytes).Should().Be(expected);
    }

    [Theory]
    [InlineData(40, "40 s")]
    [InlineData(22 * 60 + 30, "22 min")]
    [InlineData(29 * 3600, "29 h")]
    [InlineData(3600 + 5 * 60 + 59, "1 h 5 min")]
    public void DurationTextShort_CutsToWholeMinutes(int seconds, string expected)
    {
        DurationText.Short(TimeSpan.FromSeconds(seconds)).Should().Be(expected);
    }

    [Fact]
    public void Describe_ATransferThatIsNotFailed_HasNoFailedTrack()
    {
        var transfer = TestData.CreateCardTransfer(status: TransferStatus.UploadingToYoto);
        var track = TestData.CreateTrackMapping(transfer.Id);
        track.TranscodeFailed = true;
        transfer.TrackMappings.Add(track);

        FailedTracks.Describe(transfer).Should().BeNull();
    }

    [Fact]
    public void Describe_NumbersTheTrackInTheOrderTheRunSendsThem()
    {
        var transfer = TestData.CreateCardTransfer(status: TransferStatus.Failed);
        var second = TestData.CreateTrackMapping(transfer.Id, "ino-2", "Two", index: 1);
        second.TranscodeFailed = true;
        transfer.TrackMappings.Add(second);
        transfer.TrackMappings.Add(TestData.CreateTrackMapping(transfer.Id, "ino-1", "One", index: 0));

        var failed = FailedTracks.Describe(transfer);

        (failed!.TrackNumber, failed.Title, failed.TrackId).Should().Be((2, "Two", second.Id));
        failed.Actions.Should().Equal(FailedTrackAction.Skip);
    }

    [Fact]
    public void Describe_APieceOfASplitTrack_IsNamedByItsPartAndNumberedAmongThePieces()
    {
        var transfer = TestData.CreateCardTransfer(status: TransferStatus.Failed);
        transfer.TrackMappings.Add(TestData.CreateTrackMapping(transfer.Id, "ino-1", "Long", index: 0));
        var secondPiece = TestData.CreateTrackMapping(transfer.Id, "ino-1", "Long", index: 0);
        (secondPiece.PartNumber, secondPiece.PartCount) = (2, 3);
        (secondPiece.StartTime, secondPiece.EndTime) = (3600, 7200);
        secondPiece.TranscodeFailed = true;
        transfer.TrackMappings.Add(secondPiece);

        var failed = FailedTracks.Describe(transfer);

        (failed!.TrackNumber, failed.Title).Should().Be((2, "Long - Part 2 of 3"));
        FailedTracks.TranscodeTimeoutMessage(2, secondPiece, TimeSpan.FromMinutes(30), [FailedTrackAction.Skip])
            .Should().StartWith("Yoto did not transcode track 2 'Long - Part 2 of 3'");
    }

    [Fact]
    public void Describe_WhenEveryOtherTrackIsSkipped_OffersNothing()
    {
        var transfer = TestData.CreateCardTransfer(status: TransferStatus.Failed);
        var skipped = TestData.CreateTrackMapping(transfer.Id, "ino-1", "One", index: 0);
        skipped.Skipped = true;
        var failedTrack = TestData.CreateTrackMapping(transfer.Id, "ino-2", "Two", index: 1);
        failedTrack.TranscodeFailed = true;
        transfer.TrackMappings.Add(skipped);
        transfer.TrackMappings.Add(failedTrack);

        FailedTracks.Describe(transfer)!.Actions.Should().BeEmpty();
    }

    private static CardTransfer FailedTransferWith(double failedSeconds, bool another = true)
    {
        var transfer = TestData.CreateCardTransfer(status: TransferStatus.Failed);
        if (another) transfer.TrackMappings.Add(TestData.CreateTrackMapping(transfer.Id, "ino-1", "One", index: 0));
        var failed = TestData.CreateTrackMapping(transfer.Id, "ino-2", "Two", index: 1);
        (failed.StartTime, failed.EndTime) = (0, failedSeconds);
        failed.TranscodeFailed = true;
        transfer.TrackMappings.Add(failed);
        return transfer;
    }

    [Theory]
    [InlineData(1200, true)]
    [InlineData(600, true)]
    [InlineData(599, false)]
    [InlineData(300, false)]
    [InlineData(0, false)]
    public void Describe_OffersSplitOnlyWhenEveryPieceStaysAtLeastTheMinimumLength(double seconds, bool offered)
    {
        FailedTracks.Describe(FailedTransferWith(seconds))!.Actions.Contains(FailedTrackAction.Split).Should().Be(offered);
    }

    [Fact]
    public void Describe_TheOnlyTrack_OffersSplitButNotSkip()
    {
        FailedTracks.Describe(FailedTransferWith(3000, another: false))!.Actions.Should().Equal(FailedTrackAction.Split);
    }

    [Fact]
    public void Describe_ASplitTrackThatFailedAgain_OffersSplitWhileItsPieceIsLongEnough()
    {
        var transfer = FailedTransferWith(1500);
        var failed = transfer.TrackMappings.Single(tm => tm.TranscodeFailed);
        (failed.PartNumber, failed.PartCount) = (2, 3);

        FailedTracks.Describe(transfer)!.Actions.Should().Equal(FailedTrackAction.Skip, FailedTrackAction.Split);
        (failed.StartTime, failed.EndTime) = (0, 500);
        FailedTracks.Describe(transfer)!.Actions.Should().Equal(FailedTrackAction.Skip);
    }

    [Theory]
    [InlineData(true, true, "Split and retry to cut it into shorter pieces, or skip this track to finish the card without it. Tracks already on Yoto are kept.")]
    [InlineData(false, true, "Split and retry to cut it into shorter pieces. Tracks already on Yoto are kept.")]
    [InlineData(true, false, "Skip this track to finish the card without it, or split the file into shorter parts in Audiobookshelf and send the book again. Tracks already on Yoto are kept.")]
    [InlineData(false, false, "Split the file into shorter parts in Audiobookshelf and send the book again.")]
    public void TranscodeTimeoutMessage_OnlyNamesTheWaysForwardThatAreOffered(bool skip, bool split, string ending)
    {
        var actions = new List<FailedTrackAction>();
        if (skip) actions.Add(FailedTrackAction.Skip);
        if (split) actions.Add(FailedTrackAction.Split);

        FailedTracks.TranscodeTimeoutMessage(2, TestData.CreateTrackMapping(), TimeSpan.FromMinutes(30), actions.ToArray())
            .Should().EndWith($"within 30 min. {ending}");
    }
}
