using System.Net;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

public class YotoTokensTests : IDisposable
{
    private readonly InMemoryDbFixture _fixture = new();
    // Starts at the real time, because the existing cases date their tokens from the real clock.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _fixture.Dispose();

    private async Task<Core.Entities.UserConnection> SeedUserAsync(DateTimeOffset? expiry, string? refreshToken = "refresh-old")
    {
        var user = TestData.CreateUserConnection(
            yotoAccessToken: "access-old", yotoRefreshToken: refreshToken, yotoTokenExpiry: expiry);
        user.YotoTokenExpiresAt = expiry;
        _fixture.DbContext.UserConnections.Add(user);
        await _fixture.DbContext.SaveChangesAsync();
        return user;
    }

    private static Mock<IYotoService> ServiceReturning(YotoTokenResponse response)
    {
        var service = new Mock<IYotoService>();
        service.Setup(s => s.RefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);
        return service;
    }

    private Task<string> EnsureValidAsync(IYotoService service, Core.Entities.UserConnection user) =>
        YotoTokens.EnsureValidAsync(_fixture.DbContext, service, user, _clock, Mock.Of<ILogger>(), CancellationToken.None);

    [Fact]
    public async Task EnsureValid_TokenOutsideTheFiveMinuteWindow_ReturnsItWithoutRefreshing()
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddMinutes(6));

        var token = await EnsureValidAsync(new Mock<IYotoService>(MockBehavior.Strict).Object, user);

        token.Should().Be("access-old");
    }

    [Theory]
    [InlineData(4)]     // inside the window
    [InlineData(-30)]   // already expired
    public async Task EnsureValid_TokenInsideTheWindow_Refreshes(int minutesToExpiry)
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddMinutes(minutesToExpiry));
        var service = ServiceReturning(new("access-new", "refresh-new", "Bearer", 3600));

        var token = await EnsureValidAsync(service.Object, user);

        token.Should().Be("access-new");
        service.Verify(s => s.RefreshTokenAsync("refresh-old", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EnsureValid_NoKnownExpiry_Refreshes()
    {
        var user = await SeedUserAsync(expiry: null);
        var service = ServiceReturning(new("access-new", "refresh-new", "Bearer", 3600));

        (await EnsureValidAsync(service.Object, user)).Should().Be("access-new");
    }

    [Fact]
    public async Task EnsureValid_StoresTheRotatedRefreshTokenAndANewExpiry()
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddMinutes(1));
        var service = ServiceReturning(new("access-new", "refresh-new", "Bearer", 7200));

        await EnsureValidAsync(service.Object, user);

        user.YotoAccessToken.Should().Be("access-new");
        user.YotoRefreshToken.Should().Be("refresh-new");
        user.YotoTokenExpiresAt.Should().Be(_clock.GetUtcNow().AddSeconds(7200));
    }

    [Fact]
    public async Task EnsureValid_RefreshResponseWithoutARefreshToken_KeepsTheStoredOne()
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddMinutes(1));
        var service = ServiceReturning(new("access-new", null, "Bearer", 3600));

        await EnsureValidAsync(service.Object, user);

        user.YotoRefreshToken.Should().Be("refresh-old");
    }

    [Fact]
    public async Task EnsureValid_PersistsTheRefreshedTokens()
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddMinutes(1));
        var service = ServiceReturning(new("access-new", "refresh-new", "Bearer", 3600));

        await EnsureValidAsync(service.Object, user);

        await using var other = _fixture.NewContext();
        var stored = await other.UserConnections.FindAsync(user.Id);
        (stored!.YotoAccessToken, stored.YotoRefreshToken).Should().Be(("access-new", "refresh-new"));
    }

    [Fact]
    public async Task Disconnect_ClearsTheTokensAndAnyAuthorizationInFlight()
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddHours(1));
        user.YotoDeviceCode = "nonce";
        user.YotoPkceVerifier = "verifier";

        await YotoTokens.DisconnectAsync(_fixture.DbContext, user, CancellationToken.None);

        await using var other = _fixture.NewContext();
        var stored = await other.UserConnections.FindAsync(user.Id);
        (stored!.YotoAccessToken, stored.YotoRefreshToken, stored.YotoTokenExpiresAt, stored.YotoDeviceCode, stored.YotoPkceVerifier)
            .Should().Be((null, null, null, null, null));
    }

    [Fact]
    public async Task EnsureValid_DisconnectedElsewhere_ThrowsNotConnectedWithoutCallingYoto()
    {
        // A transfer holds the person it loaded at the start; the disconnect happens in another request.
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddHours(1));
        await DisconnectElsewhereAsync(user.Id);

        var act = () => EnsureValidAsync(new Mock<IYotoService>(MockBehavior.Strict).Object, user);

        await act.Should().ThrowAsync<YotoNotConnectedException>().WithMessage(YotoTokens.NotConnectedMessage);
    }

    [Fact]
    public async Task EnsureValid_DisconnectedElsewhere_DoesNotWriteTheOldTokensBack()
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddMinutes(1));
        await DisconnectElsewhereAsync(user.Id);

        try { await EnsureValidAsync(ServiceReturning(new("access-new", "refresh-new", "Bearer", 3600)).Object, user); }
        catch (YotoNotConnectedException) { }
        await _fixture.DbContext.SaveChangesAsync();

        await using var other = _fixture.NewContext();
        (await other.UserConnections.FindAsync(user.Id))!.YotoRefreshToken.Should().BeNull();
    }

    [Fact]
    public async Task EnsureValid_TokensRotatedElsewhere_UsesTheStoredOnes()
    {
        var user = await SeedUserAsync(DateTimeOffset.UtcNow.AddMinutes(1));
        await using (var other = _fixture.NewContext())
        {
            var stored = await other.UserConnections.SingleAsync(u => u.Id == user.Id);
            stored.YotoAccessToken = "access-rotated";
            stored.YotoRefreshToken = "refresh-rotated";
            stored.YotoTokenExpiresAt = DateTimeOffset.UtcNow.AddHours(1);
            await other.SaveChangesAsync();
        }

        var token = await EnsureValidAsync(new Mock<IYotoService>(MockBehavior.Strict).Object, user);

        token.Should().Be("access-rotated");
        user.YotoRefreshToken.Should().Be("refresh-rotated");
        _fixture.DbContext.Entry(user).State.Should().Be(Microsoft.EntityFrameworkCore.EntityState.Unchanged);
    }

    // ---- the three token states (#199)

    [Fact]
    public async Task EnsureValid_AccessTokenExpiredWithAWorkingRefreshToken_RefreshesAndClearsAnEarlierRejection()
    {
        var user = await SeedUserAsync(_clock.GetUtcNow().AddHours(1));
        user.YotoRefreshRejectedAt = _clock.GetUtcNow();
        await _fixture.DbContext.SaveChangesAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        var service = ServiceReturning(new("access-new", "refresh-new", "Bearer", 3600));

        (await EnsureValidAsync(service.Object, user)).Should().Be("access-new");

        await using var other = _fixture.NewContext();
        var stored = await other.UserConnections.FindAsync(user.Id);
        stored!.YotoTokenExpiresAt.Should().Be(_clock.GetUtcNow().AddHours(1));
        stored.YotoRefreshRejectedAt.Should().BeNull();
        stored.IsYotoConnected(_clock.GetUtcNow()).Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task EnsureValid_RefreshTokenRejectedByYoto_ThrowsSessionExpiredAndRemembersIt(HttpStatusCode status)
    {
        var user = await SeedUserAsync(_clock.GetUtcNow().AddHours(1));
        _clock.Advance(TimeSpan.FromHours(2));
        var service = new Mock<IYotoService>();
        service.Setup(s => s.RefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("invalid_grant", null, status));

        var act = () => EnsureValidAsync(service.Object, user);

        await act.Should().ThrowAsync<YotoSessionExpiredException>().WithMessage(YotoTokens.SessionExpiredMessage);
        await using var other = _fixture.NewContext();
        var stored = await other.UserConnections.FindAsync(user.Id);
        stored!.YotoRefreshRejectedAt.Should().Be(_clock.GetUtcNow());
        stored.YotoNeedsReconnect(_clock.GetUtcNow()).Should().BeTrue();
        stored.YotoRefreshToken.Should().Be("refresh-old", "a rejected refresh token is kept until the person reconnects or disconnects");
    }

    [Fact]
    public async Task EnsureValid_YotoDownDuringTheRefresh_RethrowsWithoutAskingToReconnect()
    {
        var user = await SeedUserAsync(_clock.GetUtcNow().AddHours(1));
        _clock.Advance(TimeSpan.FromHours(2));
        var service = new Mock<IYotoService>();
        service.Setup(s => s.RefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down", null, HttpStatusCode.BadGateway));

        var act = () => EnsureValidAsync(service.Object, user);

        await act.Should().ThrowAsync<HttpRequestException>();
        await using var other = _fixture.NewContext();
        (await other.UserConnections.FindAsync(user.Id))!.YotoRefreshRejectedAt.Should().BeNull();
    }

    [Fact]
    public async Task EnsureValid_NoTokensAtAll_ThrowsNotConnectedWithoutCallingYoto()
    {
        var user = await SeedUserAsync(expiry: null, refreshToken: null);
        user.YotoAccessToken = null;

        var act = () => EnsureValidAsync(new Mock<IYotoService>(MockBehavior.Strict).Object, user);

        await act.Should().ThrowAsync<YotoNotConnectedException>();
    }

    [Fact]
    public async Task Disconnect_ForgetsAnEarlierRejection()
    {
        var user = await SeedUserAsync(_clock.GetUtcNow().AddHours(1));
        user.YotoRefreshRejectedAt = _clock.GetUtcNow();

        await YotoTokens.DisconnectAsync(_fixture.DbContext, user, CancellationToken.None);

        await using var other = _fixture.NewContext();
        (await other.UserConnections.FindAsync(user.Id))!.YotoRefreshRejectedAt.Should().BeNull();
    }

    [Fact]
    public async Task EnsureValid_TwoRequestsRefreshingAtOnce_SpendTheRefreshTokenOnce()
    {
        var seeded = await SeedUserAsync(_clock.GetUtcNow().AddMinutes(-1));
        var refreshStarted = new TaskCompletionSource();
        var releaseRefresh = new TaskCompletionSource<YotoTokenResponse>();
        var service = new Mock<IYotoService>();
        service.Setup(s => s.RefreshTokenAsync("refresh-old", It.IsAny<CancellationToken>()))
            .Returns(() => { refreshStarted.TrySetResult(); return releaseRefresh.Task; });

        // Two requests: each has its own DbContext and its own copy of the person.
        await using var firstDb = _fixture.NewContext();
        await using var secondDb = _fixture.NewContext();
        var firstUser = await firstDb.UserConnections.SingleAsync(u => u.Id == seeded.Id);
        var secondUser = await secondDb.UserConnections.SingleAsync(u => u.Id == seeded.Id);

        var first = YotoTokens.EnsureValidAsync(firstDb, service.Object, firstUser, _clock, Mock.Of<ILogger>(), CancellationToken.None);
        await refreshStarted.Task;
        var second = YotoTokens.EnsureValidAsync(secondDb, service.Object, secondUser, _clock, Mock.Of<ILogger>(), CancellationToken.None);
        releaseRefresh.SetResult(new("access-new", "refresh-new", "Bearer", 3600));

        (await Task.WhenAll(first, second)).Should().Equal("access-new", "access-new");
        service.Verify(s => s.RefreshTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        secondUser.YotoRefreshToken.Should().Be("refresh-new");
    }

    private async Task DisconnectElsewhereAsync(Guid userId)
    {
        await using var other = _fixture.NewContext();
        var stored = await other.UserConnections.SingleAsync(u => u.Id == userId);
        await YotoTokens.DisconnectAsync(other, stored, CancellationToken.None);
    }
}
