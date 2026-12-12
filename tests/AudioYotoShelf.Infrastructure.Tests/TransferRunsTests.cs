using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;

namespace AudioYotoShelf.Infrastructure.Tests;

public class TransferRunsTests
{
    private readonly TransferRuns _runs = new();

    [Fact]
    public void Cancel_FiresTheRunsTokenAndMarksItCancelled()
    {
        using var run = _runs.Start(Guid.NewGuid(), CancellationToken.None);

        _runs.Cancel(run.Id).Should().BeTrue();

        run.Token.IsCancellationRequested.Should().BeTrue();
        run.Cancelled.Should().BeTrue();
        run.FailureReason.Should().BeNull();
        run.ServerStopping.Should().BeFalse();
    }

    [Fact]
    public void Fail_FiresTheRunsTokenWithTheReason()
    {
        using var run = _runs.Start(Guid.NewGuid(), CancellationToken.None);

        _runs.Fail(run.Id, "No progress for 30 minutes").Should().BeTrue();

        run.Token.IsCancellationRequested.Should().BeTrue();
        run.Cancelled.Should().BeFalse();
        run.FailureReason.Should().Be("No progress for 30 minutes");
    }

    [Fact]
    public void ACancelAfterTheWatchdogFailedTheRun_KeepsItFailed()
    {
        using var run = _runs.Start(Guid.NewGuid(), CancellationToken.None);

        _runs.Fail(run.Id, "No progress for 30 minutes");
        _runs.Cancel(run.Id);

        run.FailureReason.Should().Be("No progress for 30 minutes");
        run.Cancelled.Should().BeFalse();
    }

    [Fact]
    public async Task TheJobsToken_FiresTheRunsTokenAsAShutdownNotACancel()
    {
        using var shutdown = new CancellationTokenSource();
        using var run = _runs.Start(Guid.NewGuid(), shutdown.Token);

        await shutdown.CancelAsync();

        run.Token.IsCancellationRequested.Should().BeTrue();
        run.ServerStopping.Should().BeTrue();
        run.Cancelled.Should().BeFalse();
    }

    [Fact]
    public void Cancel_ReachesEveryRunOfTheSameTransfer_AndNoOther()
    {
        // Hangfire can re-dispatch a job while its first run is still going.
        var id = Guid.NewGuid();
        using var first = _runs.Start(id, CancellationToken.None);
        using var second = _runs.Start(id, CancellationToken.None);
        using var other = _runs.Start(Guid.NewGuid(), CancellationToken.None);

        _runs.Cancel(id);

        first.Token.IsCancellationRequested.Should().BeTrue();
        second.Token.IsCancellationRequested.Should().BeTrue();
        other.Token.IsCancellationRequested.Should().BeFalse();
    }

    [Fact]
    public void ARunThatEnded_IsNoLongerFound()
    {
        var run = _runs.Start(Guid.NewGuid(), CancellationToken.None);
        run.Dispose();

        _runs.Cancel(run.Id).Should().BeFalse();
    }

    [Fact]
    public void Cancel_WithNothingRunning_ReturnsFalse()
    {
        _runs.Cancel(Guid.NewGuid()).Should().BeFalse();
    }
}
