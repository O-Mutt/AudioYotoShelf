using System.Text.RegularExpressions;
using AudioYotoShelf.Core;
using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Data;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Services.BackgroundJobs;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

/// <summary>
/// The two promises of #241, end to end below the orchestrators: the extractor, the real heartbeat and the real
/// watchdog on a fake clock. An ffmpeg run longer than <see cref="TransferTimeouts.StalledAfter"/> whose output
/// time keeps advancing is not failed; one that prints the same time again is.
/// </summary>
public sealed class FfmpegProgressWatchdogTests : IDisposable
{
    private static readonly TimeSpan BetweenUpdates = TimeSpan.FromMinutes(20);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _services;
    private readonly ScriptedFfmpeg _ffmpeg;
    private readonly FfmpegChapterExtractor _extractor;
    private readonly ProgressHeartbeat _heartbeat;
    private readonly List<string> _files = [];

    public FfmpegProgressWatchdogTests()
    {
        var databaseName = $"FfmpegWatchdog_{Guid.NewGuid():N}";
        _services = new ServiceCollection()
            .AddDbContext<AudioYotoShelfDbContext>(o => o.UseInMemoryDatabase(databaseName))
            .BuildServiceProvider();
        _ffmpeg = new ScriptedFfmpeg(_clock, _files);
        _extractor = new FfmpegChapterExtractor(NullLogger<FfmpegChapterExtractor>.Instance, _ffmpeg, new TransferTimeouts());
        _heartbeat = new ProgressHeartbeat(
            _services.GetRequiredService<IServiceScopeFactory>(), new TransferTimeouts(), _clock,
            NullLogger<ProgressHeartbeat>.Instance);
    }

    public void Dispose()
    {
        _services.Dispose();
        foreach (var file in _files.Where(File.Exists)) File.Delete(file);
    }

    private async Task<Guid> SeedRunningTransferAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
        var transfer = TestData.CreateCardTransfer(status: TransferStatus.DownloadingAudio);
        transfer.LastProgressAt = _clock.GetUtcNow();
        db.CardTransfers.Add(transfer);
        await db.SaveChangesAsync();
        return transfer.Id;
    }

    private async Task<int> RunWatchdogAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        var watchdog = new TransferWatchdog(
            scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>(), new TransferRuns(), new TransferTimeouts(),
            _clock, Mock.Of<ITransferProgressNotifier>(), Mock.Of<ICardSetProgressNotifier>(),
            NullLogger<TransferWatchdog>.Instance);
        return await watchdog.FailStalledAsync(CancellationToken.None);
    }

    private async Task<TransferStatus> StatusAsync(Guid id)
    {
        await using var scope = _services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>()
            .CardTransfers.SingleAsync(t => t.Id == id)).Status;
    }

    /// <summary>Runs one chapter cut whose progress goes to the heartbeat, with the watchdog checking after each update.</summary>
    private async Task<List<int>> CutAsync(Guid transferId, params string[] outputTimes)
    {
        var input = Path.GetTempFileName();
        _files.Add(input);
        _ffmpeg.Updates = outputTimes;
        var failedByWatchdog = new List<int>();
        _ffmpeg.AfterEachUpdate = async () => failedByWatchdog.Add(await RunWatchdogAsync());

        var progress = new InlineProgress<FfmpegProgress>(p =>
            _heartbeat.TransferProgressedAsync(transferId, $"Re-encoding chapter 1 of 1 ({p.Fraction:P0})").GetAwaiter().GetResult());
        await _extractor.ExtractChapterAsync(input, 0, 3 * 3600, "m4a", progress);
        return failedByWatchdog;
    }

    [Fact]
    public async Task AnFfmpegRunPastStalledAfterThatKeepsAdvancing_IsNotFailedByTheWatchdog()
    {
        var transferId = await SeedRunningTransferAsync();

        // Three updates 20 minutes apart: 60 minutes in all, twice the 30 minutes the watchdog allows.
        var failedAtEachCheck = await CutAsync(transferId, "1800000000", "3600000000", "7200000000");

        failedAtEachCheck.Should().Equal(0, 0, 0);
        (await StatusAsync(transferId)).Should().Be(TransferStatus.DownloadingAudio);
    }

    [Fact]
    public async Task AnFfmpegRunThatKeepsPrintingTheSameOutputTime_IsFailedByTheWatchdogAfterStalledAfter()
    {
        var transferId = await SeedRunningTransferAsync();

        // The output time moves once, at 20 minutes, and then stays: the last progress is 40 minutes old at the
        // 60-minute check.
        var failedAtEachCheck = await CutAsync(transferId, "1800000000", "1800000000", "1800000000");

        failedAtEachCheck.Should().Equal(0, 0, 1);
        (await StatusAsync(transferId)).Should().Be(TransferStatus.Failed);
    }

    /// <summary>An ffmpeg that prints one output time per update and lets 20 minutes pass before each.</summary>
    private sealed class ScriptedFfmpeg(FakeTimeProvider clock, List<string> files) : IProcessRunner
    {
        public string[] Updates { get; set; } = [];
        public Func<Task> AfterEachUpdate { get; set; } = () => Task.CompletedTask;

        public async Task<ProcessResult> RunAsync(
            string fileName, string arguments, bool captureStandardError, TimeSpan timeout, CancellationToken ct,
            Action<string>? onStandardOutputLine = null)
        {
            if (fileName == "ffprobe")
                return new ProcessResult(0, "", "codec_name=aac\nchannels=2\nduration=10800.000000\n");

            foreach (var update in Updates)
            {
                clock.Advance(BetweenUpdates);
                onStandardOutputLine?.Invoke($"out_time_us={update}");
                onStandardOutputLine?.Invoke("progress=continue");
                await AfterEachUpdate();
            }

            var output = Regex.Matches(arguments, "\"([^\"]*)\"").Last().Groups[1].Value;
            File.WriteAllBytes(output, [1]);
            files.Add(output);
            return new ProcessResult(0, "");
        }
    }
}
