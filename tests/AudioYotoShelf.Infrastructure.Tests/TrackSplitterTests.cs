using AudioYotoShelf.Core;
using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

public class TrackSplitterTests : IDisposable
{
    private readonly Mock<IChapterExtractor> _extractor = new();
    private readonly List<string> _files = [];
    private readonly TrackSplitter _sut;

    public TrackSplitterTests()
    {
        _sut = new TrackSplitter(_extractor.Object, new CardCapacityCalculator(new YotoCardLimits()), Mock.Of<ILogger<TrackSplitter>>());
    }

    public void Dispose()
    {
        foreach (var file in _files.Where(File.Exists)) File.Delete(file);
    }

    private string NewFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"splitter_{Guid.NewGuid():N}.m4a");
        File.WriteAllBytes(path, [1, 2, 3]);
        _files.Add(path);
        return path;
    }

    private List<IReadOnlyList<double>> FfmpegSplits(int? segments = null)
    {
        var calls = new List<IReadOnlyList<double>>();
        _extractor.Setup(e => e.SplitAtAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<double> points, string _, IProgress<FfmpegProgress> _, CancellationToken _) =>
            {
                calls.Add(points);
                return Enumerable.Range(0, segments ?? points.Count + 1).Select(_ => NewFile()).ToList();
            });
        return calls;
    }

    // --- Plan

    [Theory]
    [InlineData(3600, 1)]
    [InlineData(3601, 2)]
    [InlineData(1742 * 60, 30)]
    public void Plan_CutsByTheOneHourLimit(double seconds, int pieces) =>
        _sut.Plan(0, seconds).Should().HaveCount(pieces).And.OnlyContain(s => s.End - s.Start <= 3600);

    [Fact]
    public void Plan_SpansAreOfTheSourceNotFromZero() =>
        _sut.Plan(1800, 9000).Should().Equal(new TrackPieceSpan(1, 2, 1800, 5400), new TrackPieceSpan(2, 2, 5400, 9000));

    [Fact]
    public void Plan_UnknownLength_IsOneWholePiece() =>
        _sut.Plan(0, 0).Should().Equal(new TrackPieceSpan(1, 1, 0, 0));

    [Fact]
    public void Plan_MatchesTheCapacityProjection()
    {
        var limits = new YotoCardLimits { MaxTrackDurationSeconds = 600 };
        var calculator = new CardCapacityCalculator(limits);
        var sut = new TrackSplitter(_extractor.Object, calculator, Mock.Of<ILogger<TrackSplitter>>());

        sut.Plan(0, 2500).Count.Should().Be(calculator.ProjectedTrackCount(new Core.DTOs.Playlist.SourceTrack("t", 2500, 0)));
    }

    // --- SplitAsync

    [Fact]
    public async Task SplitAsync_SplitsAtThePlannedBoundariesAndNamesEachPart()
    {
        var calls = FfmpegSplits();
        var input = NewFile();

        var pieces = await _sut.SplitAsync(input, 9000, "Chapter 7", 3);

        calls.Should().ContainSingle().Which.Should().Equal(3000.0, 6000.0);
        pieces.Select(p => (p.Title, p.DurationSeconds)).Should().Equal(
            ("Chapter 7 - Part 1 of 3", 3000.0), ("Chapter 7 - Part 2 of 3", 3000.0), ("Chapter 7 - Part 3 of 3", 3000.0));
        File.Exists(input).Should().BeTrue("the caller owns the input");
    }

    [Fact]
    public async Task SplitAsync_OnePiece_ReturnsTheFileItselfWithoutFfmpeg()
    {
        var input = NewFile();

        var pieces = await _sut.SplitAsync(input, 300, "Short", 1);

        pieces.Should().Equal(new SplitPiece(input, 300, "Short"));
        _extractor.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SplitAsync_FfmpegGivesFewerSegments_DeletesThemAndSaysTheFileIsShort()
    {
        FfmpegSplits(segments: 2);

        var act = () => _sut.SplitAsync(NewFile(), 9000, "Chapter 7", 3);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Contain("into 3 parts gave 2").And.Contain("shorter");
        _files.Skip(1).Should().OnlyContain(segment => !File.Exists(segment));
    }

    [Fact]
    public async Task SplitAtSpansAsync_CutsAtTheSpansEvenWhenTheyAreNotEqual()
    {
        var calls = FfmpegSplits();
        var spans = new[]
        {
            new TrackPieceSpan(1, 4, 0, 3000), new TrackPieceSpan(2, 4, 3000, 6000),
            new TrackPieceSpan(3, 4, 6000, 7500), new TrackPieceSpan(4, 4, 7500, 9000),
        };

        var pieces = await _sut.SplitAtSpansAsync(NewFile(), spans, "Chapter 7");

        calls.Should().ContainSingle().Which.Should().Equal(3000.0, 6000.0, 7500.0);
        pieces.Select(p => (p.Title, p.DurationSeconds)).Should().Equal(
            ("Chapter 7 - Part 1 of 4", 3000.0), ("Chapter 7 - Part 2 of 4", 3000.0),
            ("Chapter 7 - Part 3 of 4", 1500.0), ("Chapter 7 - Part 4 of 4", 1500.0));
    }

    [Fact]
    public async Task SplitAtSpansAsync_LetsTheCallerHearFfmpegsProgress()
    {
        _extractor.Setup(e => e.SplitAtAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<double> points, string _, IProgress<FfmpegProgress> progress, CancellationToken _) =>
            {
                progress.Report(new FfmpegProgress(0.4, false));
                return Enumerable.Range(0, points.Count + 1).Select(_ => NewFile()).ToList();
            });
        var heard = new List<FfmpegProgress>();

        await _sut.SplitAtSpansAsync(NewFile(), TrackPieces.Spans(0, 9000, 3), "Chapter 7", new InlineProgress<FfmpegProgress>(heard.Add));

        heard.Should().Equal(new FfmpegProgress(0.4, false));
    }

    [Fact]
    public async Task SplitIfNeededAsync_LetsTheCallerHearFfmpegsProgress()
    {
        _extractor.Setup(e => e.SplitAtAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, IReadOnlyList<double> points, string _, IProgress<FfmpegProgress> progress, CancellationToken _) =>
            {
                progress.Report(new FfmpegProgress(null, true));
                return Enumerable.Range(0, points.Count + 1).Select(_ => NewFile()).ToList();
            });
        var heard = new List<FfmpegProgress>();

        await _sut.SplitIfNeededAsync(NewFile(), 7200, "Long", progress: new InlineProgress<FfmpegProgress>(heard.Add));

        heard.Should().Equal(new FfmpegProgress(null, true));
    }

    [Fact]
    public async Task SplitAtSpansAsync_OneSpan_ReturnsTheFileItselfWithoutFfmpeg()
    {
        var input = NewFile();

        var pieces = await _sut.SplitAtSpansAsync(input, [new TrackPieceSpan(1, 1, 0, 300)], "Short");

        pieces.Should().Equal(new SplitPiece(input, 300, "Short"));
        _extractor.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SplitByMaxDurationAsync_UsesAsFewPiecesAsKeepEachUnderTheMaximum()
    {
        var calls = FfmpegSplits();

        var pieces = await _sut.SplitByMaxDurationAsync(NewFile(), 3000, "Long", 1200);

        pieces.Should().HaveCount(3);
        calls.Single().Should().Equal(1000.0, 2000.0);
    }

    // --- SplitIfNeededAsync

    [Fact]
    public async Task SplitIfNeededAsync_TrackWithinTheLimit_IsReturnedWholeWithoutSaying()
    {
        var input = NewFile();
        var said = false;

        var pieces = await _sut.SplitIfNeededAsync(input, 3600, "Fits", () => said = true);

        pieces.Should().Equal(new SplitPiece(input, 3600, "Fits"));
        said.Should().BeFalse();
    }

    [Fact]
    public async Task SplitIfNeededAsync_LongTrack_SaysSoThenSplits()
    {
        FfmpegSplits();
        var said = false;

        var pieces = await _sut.SplitIfNeededAsync(NewFile(), 7200, "Long", () => said = true);

        said.Should().BeTrue();
        pieces.Select(p => p.Title).Should().Equal("Long - Part 1 of 2", "Long - Part 2 of 2");
    }

    [Fact]
    public async Task SplitIfNeededAsync_UnknownLength_IsReadFromTheFile()
    {
        var calls = FfmpegSplits();
        _extractor.Setup(e => e.ProbeDurationAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(7200);

        var pieces = await _sut.SplitIfNeededAsync(NewFile(), 0, "Unscanned");

        pieces.Should().HaveCount(2);
        calls.Single().Should().Equal(3600.0);
    }

    [Fact]
    public async Task SplitIfNeededAsync_LengthThatCantBeRead_IsReturnedWhole()
    {
        var input = NewFile();
        _extractor.Setup(e => e.ProbeDurationAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((double?)null);

        var pieces = await _sut.SplitIfNeededAsync(input, 0, "Unscanned");

        pieces.Should().Equal(new SplitPiece(input, 0, "Unscanned"));
    }
}
