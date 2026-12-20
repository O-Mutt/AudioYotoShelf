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
        FailedTracks.TranscodeTimeoutMessage(2, secondPiece, TimeSpan.FromMinutes(30), canSkip: true)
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
}
