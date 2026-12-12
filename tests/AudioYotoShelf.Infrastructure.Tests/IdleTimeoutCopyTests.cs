using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Tests.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;

namespace AudioYotoShelf.Infrastructure.Tests;

/// <summary>
/// The Audiobookshelf body is read after the HttpClient timeout stopped applying, so a socket that
/// stops sending held the transfer forever (#184). Time here is a fake clock, never a real wait.
/// </summary>
public class IdleTimeoutCopyTests
{
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(2);
    private readonly FakeTimeProvider _clock = new();

    [Fact]
    public async Task ASourceThatStopsSending_FailsOnceTheIdleTimePasses_WithAMessageSayingTheDownloadStalled()
    {
        var source = new StallingStream(chunksBeforeStall: 2);
        using var destination = new MemoryStream();

        var copy = IdleTimeoutCopy.CopyAsync(source, destination, Idle, _clock, null, CancellationToken.None);
        await source.Stalled;
        _clock.Advance(Idle - TimeSpan.FromSeconds(1));
        copy.IsCompleted.Should().BeFalse("the idle time has not passed yet");
        _clock.Advance(TimeSpan.FromSeconds(1));

        var act = () => copy;
        (await act.Should().ThrowAsync<TimeoutException>())
            .WithMessage("The Audiobookshelf download stalled: no data arrived for 2 minutes.");
        destination.Length.Should().Be(2 * StallingStream.ChunkSize);
    }

    [Fact]
    public async Task ASourceThatKeepsSending_IsNotTimedOutHoweverLongTheWholeCopyTakes()
    {
        // Each chunk arrives a minute after the last: 5 minutes in all, but never 2 minutes idle.
        var source = new SlowStream(_clock, chunks: 5, gap: TimeSpan.FromMinutes(1));
        using var destination = new MemoryStream();
        var copied = new List<long>();

        var copy = IdleTimeoutCopy.CopyAsync(source, destination, Idle, _clock, copied.Add, CancellationToken.None);
        for (var i = 0; i < 5; i++)
        {
            await source.WaitingForChunk(i);
            _clock.Advance(TimeSpan.FromMinutes(1));
        }
        await copy;

        destination.Length.Should().Be(5 * SlowStream.ChunkSize);
        copied.Should().Equal(Enumerable.Range(1, 5).Select(i => (long)i * SlowStream.ChunkSize));
    }

    [Fact]
    public async Task TheCallersCancellation_IsACancellationNotATimeout()
    {
        var source = new StallingStream(chunksBeforeStall: 0);
        using var cts = new CancellationTokenSource();

        var copy = IdleTimeoutCopy.CopyAsync(source, new MemoryStream(), Idle, _clock, null, cts.Token);
        await source.Stalled;
        await cts.CancelAsync();

        var act = () => copy;
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>Sends one chunk each time the fake clock moves on by <c>gap</c>.</summary>
    private sealed class SlowStream(FakeTimeProvider clock, int chunks, TimeSpan gap) : Stream
    {
        public const int ChunkSize = 7;
        private readonly TaskCompletionSource[] _waiting =
            Enumerable.Range(0, chunks + 1).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private int _sent;

        public Task WaitingForChunk(int index) => _waiting[index].Task;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_sent == chunks) return 0;
            var due = Task.Delay(gap, clock, ct);
            _waiting[_sent].TrySetResult();
            await due;
            _sent++;
            return ChunkSize;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
