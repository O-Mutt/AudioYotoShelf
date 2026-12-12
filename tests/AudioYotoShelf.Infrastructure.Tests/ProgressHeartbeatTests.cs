using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Data;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AudioYotoShelf.Infrastructure.Tests;

public sealed class ProgressHeartbeatTests : IDisposable
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
    private readonly ServiceProvider _services;
    private readonly ProgressHeartbeat _sut;

    public ProgressHeartbeatTests()
    {
        var databaseName = $"Heartbeat_{Guid.NewGuid():N}";
        _services = new ServiceCollection()
            .AddDbContext<AudioYotoShelfDbContext>(o => o.UseInMemoryDatabase(databaseName))
            .BuildServiceProvider();
        _sut = new ProgressHeartbeat(
            _services.GetRequiredService<IServiceScopeFactory>(), new TransferTimeouts(), _clock,
            NullLogger<ProgressHeartbeat>.Instance);
    }

    public void Dispose() => _services.Dispose();

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private async Task<DateTimeOffset?> LastProgressOfTransferAsync(Guid id)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
        return (await db.CardTransfers.SingleAsync(t => t.Id == id)).LastProgressAt;
    }

    [Fact]
    public async Task TransferProgressed_WritesNowAsTheLastProgress()
    {
        var transfer = await SeedAsync(TestData.CreateCardTransfer());

        await _sut.TransferProgressedAsync(transfer.Id);

        (await LastProgressOfTransferAsync(transfer.Id)).Should().Be(_clock.GetUtcNow());
    }

    [Fact]
    public async Task TransferProgressed_WritesAtMostOnceEveryThirtySeconds()
    {
        var transfer = await SeedAsync(TestData.CreateCardTransfer());
        var first = _clock.GetUtcNow();

        await _sut.TransferProgressedAsync(transfer.Id);
        _clock.Advance(TimeSpan.FromSeconds(29));
        await _sut.TransferProgressedAsync(transfer.Id);

        (await LastProgressOfTransferAsync(transfer.Id)).Should().Be(first);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await _sut.TransferProgressedAsync(transfer.Id);

        (await LastProgressOfTransferAsync(transfer.Id)).Should().Be(first.AddSeconds(30));
    }

    [Fact]
    public async Task PlaylistProgressed_WritesNowAsTheLastProgress()
    {
        var playlist = await SeedAsync(new Playlist { UserConnectionId = Guid.NewGuid(), Name = "Card 1" });

        await _sut.PlaylistProgressedAsync(playlist.Id);

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AudioYotoShelfDbContext>();
        (await db.Playlists.SingleAsync(p => p.Id == playlist.Id)).LastProgressAt.Should().Be(_clock.GetUtcNow());
    }

    [Fact]
    public async Task AMissingRow_IsIgnored()
    {
        var act = () => _sut.TransferProgressedAsync(Guid.NewGuid());

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task AFailedWrite_DoesNotThrowAndIsTriedAgainAtTheNextProgress()
    {
        var scopes = new ThrowingScopeFactory();
        var broken = new ProgressHeartbeat(scopes, new TransferTimeouts(), _clock, NullLogger<ProgressHeartbeat>.Instance);
        var id = Guid.NewGuid();

        var act = () => broken.TransferProgressedAsync(id);
        await act.Should().NotThrowAsync();

        // The write slot is given back, so the next progress tries again instead of waiting 30 seconds.
        await broken.TransferProgressedAsync(id);
        scopes.Calls.Should().Be(2);
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public int Calls { get; private set; }

        public IServiceScope CreateScope()
        {
            Calls++;
            throw new InvalidOperationException("database unavailable");
        }
    }
}
