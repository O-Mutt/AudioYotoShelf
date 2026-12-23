using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AudioYotoShelf.Infrastructure.Tests;

/// <summary>
/// Runs real, short-lived <c>sh</c> processes: what is under test is how the runner treats an operating-system
/// process (pipes, exit, kill), which a fake cannot show.
/// </summary>
public class SystemProcessRunnerTests : IDisposable
{
    // Generous so a slow CI machine does not fail a test that only needs to finish.
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    private readonly SystemProcessRunner _sut = new(NullLogger<SystemProcessRunner>.Instance, TimeProvider.System);
    private readonly string _pidFile = Path.Combine(Path.GetTempPath(), $"runner_{Guid.NewGuid():N}.pid");

    public void Dispose()
    {
        if (File.Exists(_pidFile)) File.Delete(_pidFile);
    }

    [UnixFact]
    public async Task RunAsync_ReturnsTheExitCodeAndStandardError()
    {
        var result = await _sut.RunAsync("sh", "-c \"echo oops >&2; exit 3\"", captureStandardError: true, Deadline, default);

        result.Should().Be(new ProcessResult(3, "oops\n"));
    }

    [UnixFact]
    public async Task RunAsync_ReturnsStandardOutput()
    {
        // ffprobe prints the duration it reads on stdout.
        var result = await _sut.RunAsync("sh", "-c \"echo 7213.418\"", captureStandardError: false, Deadline, default);

        result.Should().Be(new ProcessResult(0, "", "7213.418\n"));
    }

    [UnixFact]
    public async Task RunAsync_NotCapturing_ReturnsEmptyStandardError()
    {
        var result = await _sut.RunAsync("sh", "-c \"echo oops >&2\"", captureStandardError: false, Deadline, default);

        result.Should().Be(new ProcessResult(0, ""));
    }

    [UnixTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_ChildFillsBothPipes_DoesNotBlock(bool captureStandardError)
    {
        // 1 MiB on each pipe is far past the 64 KiB a Linux pipe buffers.
        const string args = "-c \"head -c 1048576 /dev/zero; head -c 1048576 /dev/zero >&2\"";
        using var deadline = new CancellationTokenSource(Deadline);

        var result = await _sut.RunAsync("sh", args, captureStandardError, Deadline, deadline.Token);

        result.ExitCode.Should().Be(0);
        result.StandardError.Length.Should().Be(captureStandardError ? 1048576 : 0);
    }

    [UnixFact]
    public async Task RunAsync_Cancelled_KillsTheWholeProcessTreeAndRethrowsTheCancellation()
    {
        using var cts = new CancellationTokenSource();
        // sh stays the parent and sleep its child, so the kill must reach a grandchild of the runner.
        var run = _sut.RunAsync("sh", $"-c \"sleep 30 & echo $$ $! > '{_pidFile}'; wait\"", false, Deadline, cts.Token);
        var pids = await ReadPidsAsync();

        await cts.CancelAsync();

        var act = () => run;
        await act.Should().ThrowAsync<OperationCanceledException>();
        foreach (var pid in pids)
            (await IsGoneAsync(pid)).Should().BeTrue($"process {pid} should have been killed");
    }

    [UnixFact]
    public async Task RunAsync_RunningPastItsTimeout_KillsTheProcessTreeAndThrowsATimeout()
    {
        // A hung ffmpeg held its transfer and a Hangfire worker for good (#184). The limit is read
        // from a fake clock, so the test does not wait for it.
        var clock = new FakeTimeProvider();
        var sut = new SystemProcessRunner(NullLogger<SystemProcessRunner>.Instance, clock);
        var run = sut.RunAsync(
            "sh", $"-c \"sleep 30 & echo $$ $! > '{_pidFile}'; wait\"", false, TimeSpan.FromMinutes(5), CancellationToken.None);
        var pids = await ReadPidsAsync();

        clock.Advance(TimeSpan.FromMinutes(5));

        var act = () => run;
        (await act.Should().ThrowAsync<TimeoutException>()).WithMessage("sh did not finish within 5 minutes and was stopped.");
        foreach (var pid in pids)
            (await IsGoneAsync(pid)).Should().BeTrue($"process {pid} should have been killed");
    }

    [UnixFact]
    public async Task RunAsync_WithALineCallback_HandsOverEachLineWhileTheProcessIsStillRunning()
    {
        // ffmpeg prints its progress for the whole run; a runner that returned the output at the end could not
        // tell a live run from a hung one. The child waits for a file that only the first line's handler makes,
        // so it can finish only if the line arrived before it exited.
        var gate = Path.Combine(Path.GetTempPath(), $"runner_{Guid.NewGuid():N}.gate");
        var lines = new List<string>();
        try
        {
            var result = await _sut.RunAsync(
                "sh", $"-c \"echo first; while [ ! -f '{gate}' ]; do sleep 0.02; done; echo second\"",
                captureStandardError: true, Deadline, default,
                line =>
                {
                    lines.Add(line);
                    if (line == "first") File.WriteAllText(gate, "");
                });

            lines.Should().Equal("first", "second");
            result.Should().Be(new ProcessResult(0, ""));
        }
        finally
        {
            File.Delete(gate);
        }
    }

    [UnixFact]
    public async Task RunAsync_WithALineCallback_StillReadsStandardErrorWhileItReadsTheLines()
    {
        // 1 MiB of standard error beside the lines: unread, it would block the child on a full pipe.
        const string args = "-c \"echo before; head -c 1048576 /dev/zero >&2; echo after\"";
        using var deadline = new CancellationTokenSource(Deadline);
        var lines = new List<string>();

        var result = await _sut.RunAsync("sh", args, captureStandardError: true, Deadline, deadline.Token, lines.Add);

        lines.Should().Equal("before", "after");
        result.ExitCode.Should().Be(0);
        result.StandardError.Length.Should().Be(1048576);
    }

    [UnixFact]
    public async Task RunAsync_WithALineCallback_AHungProcessStillEndsAtItsTimeout()
    {
        var clock = new FakeTimeProvider();
        var sut = new SystemProcessRunner(NullLogger<SystemProcessRunner>.Instance, clock);
        var lines = new List<string>();
        var run = sut.RunAsync(
            "sh", $"-c \"echo out_time_us=1; sleep 30 & echo $$ $! > '{_pidFile}'; wait\"", false, TimeSpan.FromMinutes(5),
            CancellationToken.None, lines.Add);
        var pids = await ReadPidsAsync();

        clock.Advance(TimeSpan.FromMinutes(5));

        var act = () => run;
        await act.Should().ThrowAsync<TimeoutException>();
        lines.Should().Equal("out_time_us=1");
        foreach (var pid in pids)
            (await IsGoneAsync(pid)).Should().BeTrue($"process {pid} should have been killed");
    }

    [UnixFact]
    public async Task RunAsync_FinishingBeforeItsTimeout_ReturnsNormally()
    {
        var clock = new FakeTimeProvider();
        var sut = new SystemProcessRunner(NullLogger<SystemProcessRunner>.Instance, clock);

        var result = await sut.RunAsync("sh", "-c \"exit 0\"", false, TimeSpan.FromMinutes(5), CancellationToken.None);

        result.ExitCode.Should().Be(0);
    }

    private async Task<int[]> ReadPidsAsync()
    {
        var giveUp = DateTime.UtcNow + Deadline;
        while (DateTime.UtcNow < giveUp)
        {
            var text = File.Exists(_pidFile) ? await File.ReadAllTextAsync(_pidFile) : "";
            if (text.EndsWith('\n'))
                return text.Split(' ', StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
            await Task.Delay(20);
        }

        throw new TimeoutException("The child never wrote its pids");
    }

    /// <summary>Gone or a zombie: either way it no longer runs. An orphan's reaping by init is not ours to wait on.</summary>
    private static async Task<bool> IsGoneAsync(int pid)
    {
        var giveUp = DateTime.UtcNow + Deadline;
        while (DateTime.UtcNow < giveUp)
        {
            var stat = $"/proc/{pid}/stat";
            try
            {
                if (!File.Exists(stat)) return true;
                var content = await File.ReadAllTextAsync(stat);
                // The state follows the parenthesised command name.
                if (content[(content.LastIndexOf(')') + 2)..].StartsWith('Z')) return true;
            }
            catch (IOException)
            {
                return true;
            }

            await Task.Delay(20);
        }

        return false;
    }

    private sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows()) Skip = "Needs sh";
        }
    }

    private sealed class UnixTheoryAttribute : TheoryAttribute
    {
        public UnixTheoryAttribute()
        {
            if (OperatingSystem.IsWindows()) Skip = "Needs sh";
        }
    }
}
