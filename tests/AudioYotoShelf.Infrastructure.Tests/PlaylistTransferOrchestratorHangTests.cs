using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// A card send can hang in the same download as a book transfer, and holds the same workers (#184).
public partial class PlaylistTransferOrchestratorTests
{
    private StallingStream ServeDownloadThatStalls()
    {
        var body = new StallingStream();
        _absService.Setup(s => s.DownloadAudioFileAsync(
                It.IsAny<string>(), It.IsAny<string>(), "book-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(body);
        return body;
    }

    private async Task<Core.Entities.Playlist> ReadPlaylistAsync(Guid id)
    {
        await using var db = _fixture.NewContext();
        return await db.Playlists.SingleAsync(p => p.Id == id);
    }

    [Fact]
    public async Task TransferPlaylist_ADownloadThatStopsSendingBytes_FailsTheCardSayingTheDownloadStalled()
    {
        var body = ServeDownloadThatStalls();
        var playlistId = await SeedSingleFileBookAsync();

        var send = _sut.TransferPlaylistAsync(playlistId);
        await body.Stalled;
        _clock.Advance(TimeSpan.FromMinutes(2));

        var act = () => send;
        await act.Should().ThrowAsync<TimeoutException>();
        var card = await ReadPlaylistAsync(playlistId);
        card.Status.Should().Be(PlaylistStatus.Failed);
        card.ErrorMessage.Should().Be("The Audiobookshelf download stalled: no data arrived for 2 minutes.");
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    [Fact]
    public async Task TransferPlaylist_TheWatchdogFailingTheRunningSend_StopsItAsFailedWithTheReason()
    {
        var body = ServeDownloadThatStalls();
        var playlistId = await SeedSingleFileBookAsync();

        var send = _sut.TransferPlaylistAsync(playlistId);
        await body.Stalled;
        _runs.Fail(playlistId, "No progress for 30 minutes");

        var act = () => send;
        await act.Should().ThrowAsync<TransferStalledException>();
        var card = await ReadPlaylistAsync(playlistId);
        card.Status.Should().Be(PlaylistStatus.Failed);
        card.ErrorMessage.Should().Be("No progress for 30 minutes");
    }

    [Fact]
    public async Task TransferPlaylist_ServerStoppingDuringTheSend_LeavesTheCardTransferringForHangfiresRerun()
    {
        // The card set job sends a Transferring card again after a restart; a Failed one it skips.
        var body = ServeDownloadThatStalls();
        var playlistId = await SeedSingleFileBookAsync();
        using var shutdown = new CancellationTokenSource();

        var send = _sut.TransferPlaylistAsync(playlistId, shutdown.Token);
        await body.Stalled;
        await shutdown.CancelAsync();

        var act = () => send;
        await act.Should().ThrowAsync<OperationCanceledException>();
        var card = await ReadPlaylistAsync(playlistId);
        card.Status.Should().Be(PlaylistStatus.Transferring);
        card.ErrorMessage.Should().BeNull();
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    [Fact]
    public async Task TransferPlaylist_StampsTheLastProgressWhenItStartsAndReportsProgressToTheHeartbeat()
    {
        var playlistId = await SeedSingleFileBookAsync();

        await _sut.TransferPlaylistAsync(playlistId);

        (await ReadPlaylistAsync(playlistId)).LastProgressAt.Should().Be(_clock.GetUtcNow());
        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, It.IsAny<string?>()), Times.AtLeastOnce);
    }
}
