using AudioYotoShelf.Core.Services;
using FluentAssertions;

namespace AudioYotoShelf.Core.Tests;

public class TrackPiecesTests
{
    [Fact]
    public void Title_NamesThePieceAndTheCount() =>
        TrackPieces.Title("Chapter Two: A Peck of Owls", 3, 30).Should().Be("Chapter Two: A Peck of Owls - Part 3 of 30");

    [Theory]
    [InlineData(3300, true)]
    [InlineData(600, true)]
    [InlineData(599.9, false)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    public void CanSplitFurther_NeedsRoomForTwoPiecesOfTheMinimumLength(double seconds, bool expected) =>
        TrackPieces.CanSplitFurther(seconds).Should().Be(expected);

    [Fact]
    public void Spans_CutTheRangeIntoEqualSpansThatMeet()
    {
        TrackPieces.Spans(100, 400, 3).Should().Equal(
            new TrackPieceSpan(1, 3, 100, 200),
            new TrackPieceSpan(2, 3, 200, 300),
            new TrackPieceSpan(3, 3, 300, 400));
    }

    [Fact]
    public void Spans_TheLastEndsExactlyAtTheEnd()
    {
        var spans = TrackPieces.Spans(0.1, 104_520.7, 30);

        spans[^1].End.Should().Be(104_520.7);
        spans.Zip(spans.Skip(1)).Should().OnlyContain(pair => pair.First.End == pair.Second.Start);
    }

    [Fact]
    public void Spans_OnePiece_IsTheWholeRange() =>
        TrackPieces.Spans(5, 50, 1).Should().Equal(new TrackPieceSpan(1, 1, 5, 50));

    [Fact]
    public void Spans_TheSameTrackAlwaysGivesTheSameSpans() =>
        TrackPieces.Spans(1800, 9000, 2).Should().Equal(TrackPieces.Spans(1800, 9000, 2));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Spans_FewerThanOnePiece_Throws(int count)
    {
        var act = () => TrackPieces.Spans(0, 60, count);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
