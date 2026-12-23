using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

/// <summary>
/// Every test runs against <see cref="FakeProcessRunner"/>: no test starts a real process, and none needs
/// ffmpeg installed. The fake plays the part of ffmpeg by creating the files it would have written.
/// </summary>
public class FfmpegChapterExtractorTests : IDisposable
{
    private const string TempFileNamePattern = "^{0}_[0-9a-f]{{32}}\\.{1}$";

    private readonly FakeProcessRunner _runner = new();
    private readonly FfmpegChapterExtractor _sut;
    private readonly List<string> _filesToDelete = [];
    private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;

    public FfmpegChapterExtractorTests()
    {
        // ffmpeg arguments format numbers with the current culture; pin it so "12.500" is not "12,500".
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        _sut = new FfmpegChapterExtractor(Mock.Of<ILogger<FfmpegChapterExtractor>>(), _runner, new TransferTimeouts());
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _originalCulture;
        foreach (var file in _filesToDelete.Where(File.Exists))
            File.Delete(file);
    }

    private string NewInputFile(string? fileName = null)
    {
        var path = fileName is null
            ? Path.GetTempFileName()
            : Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{fileName}");
        if (fileName is not null) File.WriteAllText(path, "");
        _filesToDelete.Add(path);
        return path;
    }

    /// <summary>What ffmpeg does for extract and concat: write an output file at the last quoted path.</summary>
    private void FfmpegWritesItsOutputFile() => _runner.OnRun = args =>
    {
        var output = QuotedPaths(args).Last();
        File.WriteAllBytes(output, [1, 2, 3]);
        _filesToDelete.Add(output);
    };

    private static string[] QuotedPaths(string args) =>
        Regex.Matches(args, "\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToArray();

    private static void AssertIsTempFile(string path, string prefix, string extension)
    {
        Path.GetDirectoryName(path).Should().Be(Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
        Path.GetFileName(path).Should().MatchRegex(string.Format(TempFileNamePattern, prefix, extension));
    }

    // =========================================================================
    // Argument validation
    // =========================================================================

    [Fact]
    public async Task ExtractChapterAsync_NullInputPath_Throws()
    {
        var act = () => _sut.ExtractChapterAsync(null!, 0, 300, "m4a");

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("inputFilePath");
        _runner.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ExtractChapterAsync_NonExistentFile_NamesTheMissingFile()
    {
        var act = () => _sut.ExtractChapterAsync("/nonexistent/file.m4b", 0, 300, "m4a");

        (await act.Should().ThrowAsync<FileNotFoundException>()).Which.FileName.Should().Be("/nonexistent/file.m4b");
        _runner.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ExtractChapterAsync_NegativeStart_BlamesTheStartArgument()
    {
        var act = () => _sut.ExtractChapterAsync(NewInputFile(), -0.001, 300, "m4a");

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("startSeconds");
        _runner.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(300, 300)]
    [InlineData(300, 100)]
    public async Task ExtractChapterAsync_EndNotAfterStart_BlamesTheEndArgument(double start, double end)
    {
        var act = () => _sut.ExtractChapterAsync(NewInputFile(), start, end, "m4a");

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("endSeconds");
        _runner.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task SplitAtAsync_NullInputPath_Throws()
    {
        var act = () => _sut.SplitAtAsync(null!, [60.0]);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("inputFilePath");
    }

    [Fact]
    public async Task SplitAtAsync_NonExistentFile_NamesTheMissingFile()
    {
        var act = () => _sut.SplitAtAsync("/nonexistent/file.m4b", [60.0]);

        (await act.Should().ThrowAsync<FileNotFoundException>()).Which.FileName.Should().Be("/nonexistent/file.m4b");
        _runner.Calls.Should().BeEmpty();
    }

    public static TheoryData<double[]> BadSplitPoints => new()
    {
        Array.Empty<double>(),
        new[] { 0.0 },
        new[] { -30.0, 60.0 },
        new[] { 60.0, 60.0 },
        new[] { 120.0, 60.0 },
    };

    [Theory]
    [MemberData(nameof(BadSplitPoints))]
    public async Task SplitAtAsync_SplitPointsMissingNotPositiveOrNotAscending_BlamesTheSplitPoints(double[] splitPoints)
    {
        var act = () => _sut.SplitAtAsync(NewInputFile(), splitPoints);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("splitPoints");
        _runner.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ConcatenateAsync_NoInputs_Throws()
    {
        var act = () => _sut.ConcatenateAsync([]);

        (await act.Should().ThrowAsync<ArgumentOutOfRangeException>()).Which.ParamName.Should().Be("inputFilePaths");
    }

    [Fact]
    public async Task ConcatenateAsync_AnyInputMissing_NamesItAndRunsNothing()
    {
        var act = () => _sut.ConcatenateAsync([NewInputFile(), "/nonexistent/second.m4a"]);

        (await act.Should().ThrowAsync<FileNotFoundException>()).Which.FileName.Should().Be("/nonexistent/second.m4a");
        _runner.Calls.Should().BeEmpty();
    }

    // =========================================================================
    // ExtractChapterAsync
    // =========================================================================

    // --- Time limits (#184): a hung ffmpeg is killed by the runner after the limit given here.

    [Fact]
    public async Task ExtractChapterAsync_ALateChapterOfALongBook_GetsTimeForTheAudioReadUpToItsEnd()
    {
        // -ss after -i reads the input from its start, so a chapter ending at 20 hours reads 20 hours.
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(input, 19.5 * 3600, 20 * 3600);

        _runner.Timeouts.Should().Equal(TimeSpan.FromMinutes(20));
    }

    [Fact]
    public async Task ExtractChapterAsync_AnEarlyChapter_GetsTheFloor()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(input, 0, 600);

        _runner.Timeouts.Should().Equal(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task ConcatenateAsync_GetsTimeForTheLongestAudioItsInputsCouldHold()
    {
        // 2 x 7.2 MB at 32 kbps (4000 bytes a second) is 3600 s: one hour, which a custom 10 minutes
        // per hour turns into 10 minutes, above the 5-minute floor.
        var sut = new FfmpegChapterExtractor(Mock.Of<ILogger<FfmpegChapterExtractor>>(), _runner,
            new TransferTimeouts { FfmpegTimeoutPerAudioHour = TimeSpan.FromMinutes(10) });
        var first = NewInputFile();
        var second = NewInputFile();
        File.WriteAllBytes(first, new byte[7_200_000]);
        File.WriteAllBytes(second, new byte[7_200_000]);
        FfmpegWritesItsOutputFile();

        await sut.ConcatenateAsync([first, second]);

        _runner.Timeouts.Should().Equal(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task ProbeDurationAsync_GetsTheFloor()
    {
        _runner.ProbeResult = new ProcessResult(0, "", "duration=12.5\n");

        await _sut.ProbeDurationAsync("/tmp/book.m4b");

        _runner.ProbeTimeouts.Should().Equal(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task ExtractChapterAsync_FfmpegTimedOut_ThrowsTheTimeoutAndDeletesThePartialOutput()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        string? output = null;
        var write = _runner.OnRun!;
        _runner.OnRun = args =>
        {
            write(args);
            output = QuotedPaths(args).Last();
        };
        _runner.Failure = new TimeoutException("ffmpeg did not finish within 5 minutes and was stopped.");

        var act = () => _sut.ExtractChapterAsync(input, 0, 60);

        await act.Should().ThrowAsync<TimeoutException>();
        File.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task ExtractChapterAsync_CutsTheChapterBoundsWithoutReencoding()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        var output = await _sut.ExtractChapterAsync(input, 12.5, 300.25, "m4a");

        var call = _runner.Calls.Should().ContainSingle().Subject;
        call.FileName.Should().Be("ffmpeg");
        call.Arguments.Should().Be($"-progress pipe:1 -nostats -i \"{input}\" -ss 12.500 -to 300.250 -map 0:a:0 -c copy -y \"{output}\"");
        call.CaptureStandardError.Should().BeTrue();
    }

    // --- Audio .m4a can't hold (#234)

    private const string Eac3Surround = "codec_name=eac3\nchannels=6\nduration=96004.310000\n";

    [Fact]
    public async Task ExtractChapterAsync_Eac3Surround_ReencodesTheChapterToStereoAacSeekingBeforeTheInput()
    {
        _runner.ProbeResult = new ProcessResult(0, "", Eac3Surround);
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        var output = await _sut.ExtractChapterAsync(input, 2289.906, 4683.092, "m4a");

        _runner.Probes.Should().ContainSingle().Which.Arguments.Should().EndWith($"\"{input}\"");
        _runner.Calls.Should().ContainSingle().Which.Arguments.Should().Be(
            $"-progress pipe:1 -nostats -ss 2289.906 -i \"{input}\" -t 2393.186 -map 0:a:0 -c:a aac -b:a 128k -ac 2 -y \"{output}\"");
    }

    [Fact]
    public async Task ExtractChapterAsync_Reencoding_GetsTheReencodeAllowanceForTheChapterAlone()
    {
        // A two-hour chapter ending at 20 hours: a copy reads 20 hours, a re-encode only the chapter's 2,
        // at the 10 minutes per hour a re-encode gets.
        _runner.ProbeResult = new ProcessResult(0, "", Eac3Surround);
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(NewInputFile(), 18 * 3600, 20 * 3600);

        _runner.Timeouts.Should().Equal(TimeSpan.FromMinutes(20));
    }

    [Theory]
    [InlineData("aac")]
    [InlineData("alac")]
    public async Task ExtractChapterAsync_CodecM4aHolds_IsCopied(string codec)
    {
        _runner.ProbeResult = new ProcessResult(0, "", $"codec_name={codec}\nchannels=6\nduration=60\n");
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(NewInputFile(), 0, 60);

        _runner.Calls.Single().Arguments.Should().Contain(" -map 0:a:0 -c copy ").And.NotContain("-c:a aac");
    }

    [Fact]
    public async Task ExtractChapterAsync_MonoMp3_IsReencodedWithoutChangingItsChannels()
    {
        _runner.ProbeResult = new ProcessResult(0, "", "codec_name=mp3\nchannels=1\nduration=600\n");
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(NewInputFile(), 0, 60);

        _runner.Calls.Single().Arguments.Should().Contain(" -map 0:a:0 -c:a aac -b:a 128k -y ").And.NotContain("-ac");
    }

    [Fact]
    public async Task ExtractChapterAsync_CodecFfprobeCantName_IsReencodedToStereo()
    {
        _runner.ProbeResult = new ProcessResult(1, "Invalid data found when processing input");
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(NewInputFile(), 0, 60);

        _runner.Calls.Single().Arguments.Should().Contain(" -map 0:a:0 -c:a aac -b:a 128k -ac 2 ");
    }

    [Fact]
    public async Task ExtractChapterAsync_OutputOtherThanM4a_IsCopiedWithoutProbing()
    {
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(NewInputFile(), 0, 60, "mp3");

        _runner.Probes.Should().BeEmpty();
        _runner.Calls.Single().Arguments.Should().Contain(" -map 0:a:0 -c copy ");
    }

    [Fact]
    public async Task ConcatenateAsync_Eac3Inputs_AreReencodedToStereoAac()
    {
        _runner.ProbeResult = new ProcessResult(0, "", Eac3Surround);
        var first = NewInputFile();
        FfmpegWritesItsOutputFile();

        var output = await _sut.ConcatenateAsync([first, NewInputFile()]);

        _runner.Probes.Should().ContainSingle().Which.Arguments.Should().EndWith($"\"{first}\"");
        _runner.Calls.Single().Arguments.Should().EndWith($" -map 0:a:0 -c:a aac -b:a 128k -ac 2 -y \"{output}\"");
    }

    [Fact]
    public async Task SplitAtAsync_Eac3Input_ReencodesEachSegmentToStereoAac()
    {
        _runner.ProbeResult = new ProcessResult(0, "", Eac3Surround);
        var input = NewInputFile();
        string? pattern = null;
        _runner.OnRun = args =>
        {
            pattern = QuotedPaths(args)[1];
            CreateSegments(pattern, "000", "001");
        };

        await _sut.SplitAtAsync(input, [3600]);

        _runner.Calls.Single().Arguments.Should().Be(
            $"-progress pipe:1 -nostats -i \"{input}\" -map 0:a:0 -c:a aac -b:a 128k -ac 2 -f segment -segment_times 3600.000 -reset_timestamps 1 -y \"{pattern}\"");
    }

    [Fact]
    public async Task ExtractChapterAsync_FirstChapterStartsAtZero()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(input, 0, 60, "m4a");

        _runner.Calls.Single().Arguments.Should().Contain(" -ss 0.000 -to 60.000 ");
    }

    [Fact]
    public async Task ExtractChapterAsync_WritesToAFreshTempFileWithTheRequestedFormat()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        var first = await _sut.ExtractChapterAsync(input, 0, 60, "mp3");
        var second = await _sut.ExtractChapterAsync(input, 0, 60, "mp3");

        AssertIsTempFile(first, "chapter", "mp3");
        second.Should().NotBe(first);
    }

    [Fact]
    public async Task ExtractChapterAsync_DefaultsToM4a()
    {
        FfmpegWritesItsOutputFile();

        var output = await _sut.ExtractChapterAsync(NewInputFile(), 0, 60);

        AssertIsTempFile(output, "chapter", "m4a");
    }

    [Fact]
    public async Task ExtractChapterAsync_FfmpegFails_ThrowsWithItsErrorOutput()
    {
        _runner.Result = new ProcessResult(1, "Invalid data found when processing input");

        var act = () => _sut.ExtractChapterAsync(NewInputFile(), 0, 60, "m4a");

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Be("FFmpeg chapter extraction failed: Invalid data found when processing input");
    }

    [Fact]
    public async Task ExtractChapterAsync_PassesTheCancellationTokenToFfmpeg()
    {
        FfmpegWritesItsOutputFile();
        using var cts = new CancellationTokenSource();

        await _sut.ExtractChapterAsync(NewInputFile(), 0, 60, "m4a", ct: cts.Token);

        _runner.Calls.Single().Token.Should().Be(cts.Token);
    }

    [Fact]
    public async Task ExtractChapterAsync_Cancelled_PropagatesTheCancellation()
    {
        _runner.Failure = new OperationCanceledException();

        var act = () => _sut.ExtractChapterAsync(NewInputFile(), 0, 60, "m4a");

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // =========================================================================
    // ConcatenateAsync
    // =========================================================================

    [Fact]
    public async Task ConcatenateAsync_SingleFile_ReturnsItUntouchedWithoutRunningFfmpeg()
    {
        var input = NewInputFile();

        var output = await _sut.ConcatenateAsync([input]);

        output.Should().Be(input);
        _runner.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ConcatenateAsync_SeveralFiles_JoinsThemInOrderWithTheConcatDemuxer()
    {
        var first = NewInputFile();
        var second = NewInputFile();
        string? listContent = null;
        string? listPath = null;
        _runner.OnRun = args =>
        {
            listPath = QuotedPaths(args)[0];
            listContent = File.ReadAllText(listPath);
            File.WriteAllBytes(QuotedPaths(args)[1], [1]);
            _filesToDelete.Add(QuotedPaths(args)[1]);
        };

        var output = await _sut.ConcatenateAsync([first, second], "mp3");

        var call = _runner.Calls.Should().ContainSingle().Subject;
        call.FileName.Should().Be("ffmpeg");
        call.Arguments.Should().Be($"-progress pipe:1 -nostats -f concat -safe 0 -i \"{listPath}\" -map 0:a:0 -c copy -y \"{output}\"");
        call.CaptureStandardError.Should().BeTrue();
        listContent.Should().Be($"file '{first}'\nfile '{second}'");
        AssertIsTempFile(output, "audio", "mp3");
        AssertIsTempFile(listPath!, "concat", "txt");
    }

    [Fact]
    public async Task ConcatenateAsync_DefaultsToM4a()
    {
        _runner.OnRun = args => _filesToDelete.Add(QuotedPaths(args)[1]);

        var output = await _sut.ConcatenateAsync([NewInputFile(), NewInputFile()]);

        AssertIsTempFile(output, "audio", "m4a");
    }

    [Fact]
    public async Task ConcatenateAsync_EscapesApostrophesInTheListFile()
    {
        var quoted = NewInputFile("it's.m4a");
        var plain = NewInputFile();
        string? listContent = null;
        _runner.OnRun = args => listContent = File.ReadAllText(QuotedPaths(args)[0]);

        await _sut.ConcatenateAsync([quoted, plain]);

        listContent.Should().Be($"file '{quoted.Replace("'", "'\\''")}'\nfile '{plain}'");
    }

    [Fact]
    public async Task ConcatenateAsync_RemovesTheListFileAfterSuccess()
    {
        string? listPath = null;
        _runner.OnRun = args => listPath = QuotedPaths(args)[0];

        await _sut.ConcatenateAsync([NewInputFile(), NewInputFile()]);

        File.Exists(listPath).Should().BeFalse();
    }

    [Fact]
    public async Task ConcatenateAsync_FfmpegFails_ThrowsAndStillRemovesTheListFile()
    {
        string? listPath = null;
        _runner.OnRun = args => listPath = QuotedPaths(args)[0];
        _runner.Result = new ProcessResult(1, "Impossible to open");

        var act = () => _sut.ConcatenateAsync([NewInputFile(), NewInputFile()]);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Be("FFmpeg concatenation failed: Impossible to open");
        File.Exists(listPath).Should().BeFalse();
    }

    [Fact]
    public async Task ExtractChapterAsync_WritesSecondsWithAPointEvenUnderACommaDecimalCulture()
    {
        CultureInfo.CurrentCulture = CommaDecimalCulture();
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(input, 12.5, 300.25, "m4a");

        _runner.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("-ss 12.500 -to 300.250 ");
    }

    private static CultureInfo CommaDecimalCulture()
    {
        // Built from the invariant culture so it does not depend on the machine's ICU data.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        return culture;
    }

    // =========================================================================
    // SplitAtAsync
    // =========================================================================

    [Fact]
    public async Task SplitAtAsync_WritesTheSplitPointsWithAPointEvenUnderACommaDecimalCulture()
    {
        CultureInfo.CurrentCulture = CommaDecimalCulture();
        var input = NewInputFile();
        _runner.OnRun = args => CreateSegments(QuotedPaths(args)[1], "000");

        await _sut.SplitAtAsync(input, [90.5, 181.25]);

        _runner.Calls.Should().ContainSingle().Which.Arguments.Should().Contain("-segment_times 90.500,181.250 ");
    }

    [Fact]
    public async Task SplitAtAsync_UsesTheSegmentMuxerAtTheSplitPointsWithStreamCopy()
    {
        var input = NewInputFile();
        string? pattern = null;
        _runner.OnRun = args =>
        {
            pattern = QuotedPaths(args)[1];
            CreateSegments(pattern, "000");
        };

        await _sut.SplitAtAsync(input, [90.5, 181]);

        var call = _runner.Calls.Should().ContainSingle().Subject;
        call.FileName.Should().Be("ffmpeg");
        call.Arguments.Should().Be(
            $"-progress pipe:1 -nostats -i \"{input}\" -map 0:a:0 -c copy -f segment -segment_times 90.500,181.000 -reset_timestamps 1 -y \"{pattern}\"");
        call.CaptureStandardError.Should().BeTrue();
        Path.GetDirectoryName(pattern).Should().Be(Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
        Path.GetFileName(pattern).Should().MatchRegex("^segment_[0-9a-f]{32}_%03d\\.m4a$");
    }

    [Fact]
    public async Task SplitAtAsync_ReturnsTheSegmentsInOrder()
    {
        _runner.OnRun = args => CreateSegments(QuotedPaths(args)[1], "002", "000", "001");

        var segments = await _sut.SplitAtAsync(NewInputFile(), [60.0]);

        segments.Select(Path.GetFileName).Select(name => name![^7..]).Should().Equal("000.m4a", "001.m4a", "002.m4a");
    }

    [Fact]
    public async Task SplitAtAsync_ReturnsOnlyThisRunsSegmentsInTheRequestedFormat()
    {
        _runner.OnRun = args =>
        {
            var pattern = QuotedPaths(args)[1];
            CreateSegments(pattern, "000", "001");
            // Same run, other format; and another run's segment in the same directory.
            CreateFile(pattern.Replace("_%03d.m4a", "_000.wav"));
            CreateFile(Path.Combine(Path.GetTempPath(), $"segment_{Guid.NewGuid():N}_000.m4a"));
        };

        var segments = await _sut.SplitAtAsync(NewInputFile(), [60.0], "m4a");

        segments.Should().HaveCount(2).And.OnlyContain(s => s.EndsWith(".m4a"));
    }

    [Fact]
    public async Task SplitAtAsync_UsesTheRequestedFormatForTheSegments()
    {
        string? pattern = null;
        _runner.OnRun = args =>
        {
            pattern = QuotedPaths(args)[1];
            CreateSegments(pattern, "000");
        };

        var segments = await _sut.SplitAtAsync(NewInputFile(), [60.0], "mp3");

        pattern.Should().EndWith("_%03d.mp3");
        segments.Should().ContainSingle().Which.Should().EndWith("_000.mp3");
    }

    [Fact]
    public async Task SplitAtAsync_FfmpegWritesNothing_Throws()
    {
        var act = () => _sut.SplitAtAsync(NewInputFile(), [60.0]);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Be("FFmpeg split produced no segments");
    }

    [Fact]
    public async Task SplitAtAsync_FfmpegFails_ThrowsWithItsErrorOutput()
    {
        _runner.Result = new ProcessResult(1, "Output file is empty");

        var act = () => _sut.SplitAtAsync(NewInputFile(), [60.0]);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Be("FFmpeg split failed: Output file is empty");
    }

    // =========================================================================
    // Partial output after a failed or cancelled run
    // =========================================================================

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractChapterAsync_FfmpegStopsPartway_DeletesItsPartialOutput(bool cancelled)
    {
        string? output = null;
        _runner.OnRun = args => CreateFile(output = QuotedPaths(args).Last());
        FfmpegStopsPartway(cancelled);

        var act = () => _sut.ExtractChapterAsync(NewInputFile(), 0, 60, "m4a");

        await ShouldThrowTheOriginalError(act, cancelled);
        output.Should().NotBeNull();
        File.Exists(output).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcatenateAsync_FfmpegStopsPartway_DeletesItsPartialOutputAndTheListFile(bool cancelled)
    {
        string? listPath = null;
        string? output = null;
        _runner.OnRun = args =>
        {
            listPath = QuotedPaths(args)[0];
            CreateFile(output = QuotedPaths(args)[1]);
        };
        FfmpegStopsPartway(cancelled);

        var act = () => _sut.ConcatenateAsync([NewInputFile(), NewInputFile()]);

        await ShouldThrowTheOriginalError(act, cancelled);
        output.Should().NotBeNull();
        File.Exists(output).Should().BeFalse();
        File.Exists(listPath).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitAtAsync_FfmpegStopsPartway_DeletesEverySegmentOfThisRunOnly(bool cancelled)
    {
        string[] ownSegments = [];
        var otherRunsSegment = Path.Combine(Path.GetTempPath(), $"segment_{Guid.NewGuid():N}_000.m4a");
        _runner.OnRun = args =>
        {
            var pattern = QuotedPaths(args)[1];
            ownSegments = [pattern.Replace("%03d", "000"), pattern.Replace("%03d", "001")];
            foreach (var segment in ownSegments) CreateFile(segment);
            CreateFile(otherRunsSegment);
        };
        FfmpegStopsPartway(cancelled);

        var act = () => _sut.SplitAtAsync(NewInputFile(), [60.0]);

        await ShouldThrowTheOriginalError(act, cancelled);
        ownSegments.Should().HaveCount(2).And.OnlyContain(segment => !File.Exists(segment));
        File.Exists(otherRunsSegment).Should().BeTrue();
    }

    [Fact]
    public async Task ExtractChapterAsync_PartialOutputCannotBeDeleted_StillThrowsFfmpegsErrorAndWarns()
    {
        var logger = new Mock<ILogger<FfmpegChapterExtractor>>();
        var sut = new FfmpegChapterExtractor(logger.Object, _runner, new TransferTimeouts());
        string? output = null;
        // A directory at the output path makes File.Delete throw.
        _runner.OnRun = args => Directory.CreateDirectory(output = QuotedPaths(args).Last());
        FfmpegStopsPartway(cancelled: false);

        try
        {
            var act = () => sut.ExtractChapterAsync(NewInputFile(), 0, 60, "m4a");

            await ShouldThrowTheOriginalError(act, cancelled: false);
            logger.Verify(l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state!.ToString()!.Contains(output!)),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }
        finally
        {
            if (output is not null && Directory.Exists(output)) Directory.Delete(output);
        }
    }

    private const string FfmpegError = "No space left on device";

    private void FfmpegStopsPartway(bool cancelled)
    {
        if (cancelled)
            _runner.Failure = new OperationCanceledException();
        else
            _runner.Result = new ProcessResult(1, FfmpegError);
    }

    private static async Task ShouldThrowTheOriginalError(Func<Task> act, bool cancelled)
    {
        if (cancelled)
            await act.Should().ThrowExactlyAsync<OperationCanceledException>();
        else
            (await act.Should().ThrowExactlyAsync<InvalidOperationException>()).Which.Message
                .Should().EndWith($" failed: {FfmpegError}");
    }

    // =========================================================================
    // IsFfmpegAvailableAsync
    // =========================================================================

    [Fact]
    public async Task IsFfmpegAvailableAsync_ExitZero_IsAvailable()
    {
        using var cts = new CancellationTokenSource();

        var available = await _sut.IsFfmpegAvailableAsync(cts.Token);

        available.Should().BeTrue();
        var call = _runner.Calls.Should().ContainSingle().Subject;
        call.FileName.Should().Be("ffmpeg");
        call.Arguments.Should().Be("-version");
        call.CaptureStandardError.Should().BeFalse();
        call.Token.Should().Be(cts.Token);
    }

    [Fact]
    public async Task IsFfmpegAvailableAsync_NonZeroExit_IsNotAvailable()
    {
        _runner.Result = new ProcessResult(1, "");

        (await _sut.IsFfmpegAvailableAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task IsFfmpegAvailableAsync_ProgramCannotBeStarted_IsNotAvailable()
    {
        _runner.Failure = new Win32Exception("No such file or directory");

        (await _sut.IsFfmpegAvailableAsync()).Should().BeFalse();
    }

    // =========================================================================
    // Wiring
    // =========================================================================

    [Fact]
    public void Extractor_ResolvesFromTheContainerWithTheSystemProcessRunner()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new TransferTimeouts());
        services.AddSingleton<IProcessRunner, SystemProcessRunner>();
        services.AddScoped<IChapterExtractor, FfmpegChapterExtractor>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IChapterExtractor>().Should().BeOfType<FfmpegChapterExtractor>();
    }

    // =========================================================================
    // Test doubles and helpers
    // =========================================================================

    private void CreateSegments(string pattern, params string[] numbers)
    {
        foreach (var number in numbers)
            CreateFile(pattern.Replace("%03d", number));
    }

    private void CreateFile(string path)
    {
        File.WriteAllBytes(path, [1]);
        _filesToDelete.Add(path);
    }

    private sealed record Call(string FileName, string Arguments, bool CaptureStandardError, CancellationToken Token);

    // --- Reading a file's length with ffprobe (for files Audiobookshelf hasn't scanned)

    [Fact]
    public async Task ProbeDurationAsync_ReadsTheDurationFfprobePrints()
    {
        var runner = new FakeProcessRunner { ProbeResult = new ProcessResult(0, "", "codec_name=eac3\nchannels=6\nduration=7213.418000\n") };
        var sut = new FfmpegChapterExtractor(Mock.Of<ILogger<FfmpegChapterExtractor>>(), runner, new TransferTimeouts());

        var seconds = await sut.ProbeDurationAsync("/tmp/book.m4b");

        seconds.Should().Be(7213.418);
        var call = runner.Probes.Should().ContainSingle().Subject;
        call.FileName.Should().Be("ffprobe");
        call.Arguments.Should().Be(
            "-v error -select_streams a:0 -show_entries stream=codec_name,channels:format=duration " +
            "-of default=noprint_wrappers=1 \"/tmp/book.m4b\"");
    }

    [Theory]
    [InlineData(0, "codec_name=aac\nduration=N/A\n")]      // a stream ffprobe can't time
    [InlineData(0, "")]
    [InlineData(0, "duration=0.000000\n")]
    [InlineData(0, "duration=nonsense\n")]
    [InlineData(1, "")]            // ffprobe failed, e.g. not an audio file
    public async Task ProbeDurationAsync_WithoutAUsableDuration_ReturnsNull(int exitCode, string output)
    {
        var runner = new FakeProcessRunner { ProbeResult = new ProcessResult(exitCode, "Invalid data", output) };
        var sut = new FfmpegChapterExtractor(Mock.Of<ILogger<FfmpegChapterExtractor>>(), runner, new TransferTimeouts());

        (await sut.ProbeDurationAsync("/tmp/book.m4b")).Should().BeNull();
    }

    [Fact]
    public async Task ProbeDurationAsync_WhenFfprobeCannotStart_ReturnsNull()
    {
        var runner = new FakeProcessRunner { ProbeFailure = new System.ComponentModel.Win32Exception("ffprobe not found") };
        var sut = new FfmpegChapterExtractor(Mock.Of<ILogger<FfmpegChapterExtractor>>(), runner, new TransferTimeouts());

        (await sut.ProbeDurationAsync("/tmp/book.m4b")).Should().BeNull();
    }

    [Fact]
    public async Task ProbeDurationAsync_Cancelled_Throws()
    {
        var runner = new FakeProcessRunner { ProbeFailure = new OperationCanceledException() };
        var sut = new FfmpegChapterExtractor(Mock.Of<ILogger<FfmpegChapterExtractor>>(), runner, new TransferTimeouts());

        var act = () => sut.ProbeDurationAsync("/tmp/book.m4b");

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // =========================================================================
    // Progress (#241): ffmpeg's -progress output, read while it runs
    // =========================================================================

    private sealed class Reports : IProgress<FfmpegProgress>
    {
        public List<FfmpegProgress> Seen { get; } = [];
        public void Report(FfmpegProgress value) => Seen.Add(value);
    }

    private static string[] OutputTimes(params string[] microseconds) =>
        microseconds.SelectMany(t => new[] { $"out_time_us={t}", $"out_time={t}", "speed=10x", "progress=continue" }).ToArray();

    [Fact]
    public async Task ExtractChapterAsync_AsksFfmpegForProgressOnStandardOutputAndNoStatsOnStandardError()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();

        await _sut.ExtractChapterAsync(input, 0, 60, "m4a", new Reports());

        _runner.Calls.Single().Arguments.Should().StartWith("-progress pipe:1 -nostats -i ");
    }

    [Fact]
    public async Task ExtractChapterAsync_ReportsHowFarTheChapterGotEachTimeTheOutputTimeAdvances()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        // 60 s chapter. out_time_ms is microseconds like out_time_us, and ffmpeg prints both.
        _runner.OutputLines.AddRange(OutputTimes("15000000", "30000000", "60000000"));
        var reports = new Reports();

        await _sut.ExtractChapterAsync(input, 100, 160, "m4a", reports);

        reports.Seen.Should().Equal(
            new FfmpegProgress(0.25, false), new FfmpegProgress(0.5, false), new FfmpegProgress(1.0, false));
    }

    [Fact]
    public async Task ExtractChapterAsync_FfmpegThatPrintsTheSameTimeOrNoTimeAgain_ReportsNothingMore()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        // A stuck ffmpeg keeps printing its progress block; only a later output time is progress.
        _runner.OutputLines.AddRange(
        [
            "out_time_us=N/A", "out_time_ms=N/A", "out_time_us=-9223372036854775808", "out_time_us=0", "out_time_us=garbage",
            ..OutputTimes("30000000", "30000000", "20000000"),
            "frame=12", "bitrate=N/A", "progress=continue"
        ]);
        var reports = new Reports();

        await _sut.ExtractChapterAsync(input, 0, 60, "m4a", reports);

        reports.Seen.Should().Equal(new FfmpegProgress(0.5, false));
    }

    [Fact]
    public async Task ExtractChapterAsync_FfmpegThatNeverAdvances_ReportsNothing()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        _runner.OutputLines.AddRange(["out_time_us=N/A", "progress=continue", "out_time_us=N/A", "progress=continue"]);
        var reports = new Reports();

        await _sut.ExtractChapterAsync(input, 0, 60, "m4a", reports);

        reports.Seen.Should().BeEmpty();
    }

    [Fact]
    public async Task ExtractChapterAsync_OutputPastTheExpectedLength_StopsAtOneHundredPercent()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        _runner.OutputLines.AddRange(OutputTimes("75000000"));
        var reports = new Reports();

        await _sut.ExtractChapterAsync(input, 0, 60, "m4a", reports);

        reports.Seen.Should().Equal(new FfmpegProgress(1.0, false));
    }

    [Fact]
    public async Task ExtractChapterAsync_ThatReencodes_SaysSo()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        _runner.ProbeResult = new ProcessResult(0, "", Eac3Surround);
        _runner.OutputLines.AddRange(OutputTimes("30000000"));
        var reports = new Reports();

        await _sut.ExtractChapterAsync(input, 0, 60, "m4a", reports);

        reports.Seen.Should().Equal(new FfmpegProgress(0.5, true));
    }

    [Fact]
    public async Task ExtractChapterAsync_ListenerThatThrows_DoesNotFailTheRun()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        _runner.OutputLines.AddRange(OutputTimes("30000000"));

        var act = () => _sut.ExtractChapterAsync(input, 0, 60, "m4a", new ThrowingReports());

        await act.Should().NotThrowAsync();
    }

    private sealed class ThrowingReports : IProgress<FfmpegProgress>
    {
        public void Report(FfmpegProgress value) => throw new InvalidOperationException("listener failed");
    }

    [Fact]
    public async Task ExtractChapterAsync_FailedRun_StillReportsFfmpegsErrorText()
    {
        var input = NewInputFile();
        FfmpegWritesItsOutputFile();
        _runner.OutputLines.AddRange(OutputTimes("30000000"));
        _runner.Result = new ProcessResult(1, "Invalid data found when processing input");

        var act = () => _sut.ExtractChapterAsync(input, 0, 60, "m4a", new Reports());

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("FFmpeg chapter extraction failed: Invalid data found when processing input");
    }

    [Fact]
    public async Task SplitAtAsync_ReportsAgainstTheLengthFfprobeReadsFromTheInput()
    {
        var input = NewInputFile();
        _runner.ProbeResult = new ProcessResult(0, "", "codec_name=aac\nchannels=2\nduration=3600.000000\n");
        _runner.OutputLines.AddRange(OutputTimes("900000000", "1800000000"));
        _runner.OnRun = args => File.WriteAllBytes(Path.ChangeExtension(QuotedPaths(args).Last().Replace("%03d", "000"), ".m4a"), [1]);
        var reports = new Reports();

        var pieces = await _sut.SplitAtAsync(input, [1800.0], "m4a", reports);
        foreach (var piece in pieces) _filesToDelete.Add(piece);

        reports.Seen.Should().Equal(new FfmpegProgress(0.25, false), new FfmpegProgress(0.5, false));
    }

    [Fact]
    public async Task SplitAtAsync_OfAFormatWithoutAProbe_ReportsWithoutAPercent()
    {
        var input = NewInputFile();
        _runner.OutputLines.AddRange(OutputTimes("900000000"));
        _runner.OnRun = args => File.WriteAllBytes(QuotedPaths(args).Last().Replace("%03d", "000"), [1]);
        var reports = new Reports();

        var pieces = await _sut.SplitAtAsync(input, [1800.0], "mp3", reports);
        foreach (var piece in pieces) _filesToDelete.Add(piece);

        reports.Seen.Should().Equal(new FfmpegProgress(null, false));
    }

    [Fact]
    public async Task ConcatenateAsync_ReportsAgainstTheSumOfTheInputsLengths()
    {
        var first = NewInputFile();
        var second = NewInputFile();
        FfmpegWritesItsOutputFile();
        _runner.ProbeResult = new ProcessResult(0, "", "codec_name=aac\nchannels=2\nduration=1000.000000\n");
        _runner.OutputLines.AddRange(OutputTimes("500000000", "1500000000"));
        var reports = new Reports();

        await _sut.ConcatenateAsync([first, second], "m4a", reports);

        reports.Seen.Should().Equal(new FfmpegProgress(0.25, false), new FfmpegProgress(0.75, false));
    }

    [Fact]
    public async Task ConcatenateAsync_WhenAnInputsLengthCantBeRead_ReportsWithoutAPercent()
    {
        var first = NewInputFile();
        var second = NewInputFile();
        FfmpegWritesItsOutputFile();
        _runner.ProbeResult = new ProcessResult(0, "", "codec_name=aac\nchannels=2\nduration=N/A\n");
        _runner.OutputLines.AddRange(OutputTimes("500000000"));
        var reports = new Reports();

        await _sut.ConcatenateAsync([first, second], "m4a", reports);

        reports.Seen.Should().Equal(new FfmpegProgress(null, false));
    }

    [Fact]
    public async Task ConcatenateAsync_WithNobodyListening_DoesNotProbeEveryInput()
    {
        var first = NewInputFile();
        var second = NewInputFile();
        FfmpegWritesItsOutputFile();

        await _sut.ConcatenateAsync([first, second], "m4a");

        _runner.Probes.Should().ContainSingle("only the codec of the first input is read");
    }

    /// <summary>What ffprobe prints for an AAC stereo file, the codec .m4a holds as it is.</summary>
    private const string AacStereo = "codec_name=aac\nchannels=2\nduration=3600.000000\n";

    /// <summary>
    /// Plays ffmpeg and ffprobe. ffprobe runs are kept apart (<see cref="Probes"/>, answered with
    /// <see cref="ProbeResult"/>), so the ffmpeg tests see only ffmpeg in <see cref="Calls"/>.
    /// </summary>
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<Call> Calls { get; } = [];
        public List<TimeSpan> Timeouts { get; } = [];
        public List<Call> Probes { get; } = [];
        public List<TimeSpan> ProbeTimeouts { get; } = [];
        public ProcessResult Result { get; set; } = new(0, "");
        public ProcessResult ProbeResult { get; set; } = new(0, "", AacStereo);
        public Exception? Failure { get; set; }
        public Exception? ProbeFailure { get; set; }
        public Action<string>? OnRun { get; set; }

        /// <summary>What ffmpeg prints on stdout while it runs, line by line, for a caller that listens.</summary>
        public List<string> OutputLines { get; } = [];

        public Task<ProcessResult> RunAsync(
            string fileName, string arguments, bool captureStandardError, TimeSpan timeout, CancellationToken ct,
            Action<string>? onStandardOutputLine = null)
        {
            if (fileName == "ffprobe")
            {
                Probes.Add(new Call(fileName, arguments, captureStandardError, ct));
                ProbeTimeouts.Add(timeout);
                return ProbeFailure is not null ? Task.FromException<ProcessResult>(ProbeFailure) : Task.FromResult(ProbeResult);
            }

            Calls.Add(new Call(fileName, arguments, captureStandardError, ct));
            Timeouts.Add(timeout);
            // OnRun first: a real ffmpeg has usually written part of its output before it fails or is cancelled.
            OnRun?.Invoke(arguments);
            if (onStandardOutputLine is not null)
                foreach (var line in OutputLines) onStandardOutputLine(line);
            if (Failure is not null) return Task.FromException<ProcessResult>(Failure);

            return Task.FromResult(Result);
        }
    }
}
