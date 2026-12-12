using AudioYotoShelf.Core.Tests.Helpers;
using FluentAssertions;

namespace AudioYotoShelf.Core.Tests;

public class EntityTests
{
    // =========================================================================
    // UserConnection
    // =========================================================================

    [Fact]
    public void UserConnection_HasValidAbsConnection_TrueWhenTokenAndValidation()
    {
        var user = TestData.CreateUserConnection();
        user.HasValidAbsConnection.Should().BeTrue();
    }

    [Fact]
    public void UserConnection_HasValidAbsConnection_FalseWhenNoToken()
    {
        var user = TestData.CreateUserConnection(absToken: "token");
        user.AudiobookshelfToken = null;
        user.HasValidAbsConnection.Should().BeFalse();
    }

    [Fact]
    public void UserConnection_HasValidAbsConnection_FalseWhenNeverValidated()
    {
        var user = TestData.CreateUserConnection();
        user.AudiobookshelfTokenValidatedAt = null;
        user.HasValidAbsConnection.Should().BeFalse();
    }

    [Fact]
    public void UserConnection_HasValidAbsConnection_TrueWhenExpiredButHasRefreshToken()
    {
        // A JWT access token can be expired so long as we hold a refresh token to renew it ad hoc.
        var user = TestData.CreateUserConnection(
            absRefreshToken: "abs-refresh",
            absTokenExpiry: DateTimeOffset.UtcNow.AddHours(-1));
        user.HasValidAbsConnection.Should().BeTrue();
    }

    [Fact]
    public void UserConnection_HasValidAbsConnection_FalseWhenExpiredAndNoRefreshToken()
    {
        var user = TestData.CreateUserConnection(
            absRefreshToken: null,
            absTokenExpiry: DateTimeOffset.UtcNow.AddHours(-1));
        user.HasValidAbsConnection.Should().BeFalse();
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private static Entities.UserConnection YotoUser(string? access, string? refresh, DateTimeOffset? expiry)
    {
        var user = TestData.CreateUserConnection(yotoAccessToken: access, yotoRefreshToken: refresh);
        user.YotoTokenExpiresAt = expiry;
        return user;
    }

    [Fact]
    public void UserConnection_UnexpiredAccessToken_IsConnectedAndUsable()
    {
        var user = YotoUser("token", "refresh", Now.AddHours(1));

        user.IsYotoConnected(Now).Should().BeTrue();
        user.HasUsableYotoAccessToken(Now).Should().BeTrue();
    }

    [Fact]
    public void UserConnection_ExpiredAccessTokenWithRefreshToken_IsConnectedButNotUsable()
    {
        var user = YotoUser("token", "refresh", Now.AddMinutes(-1));

        user.IsYotoConnected(Now).Should().BeTrue();
        user.HasUsableYotoAccessToken(Now).Should().BeFalse();
        user.YotoNeedsReconnect(Now).Should().BeFalse();
    }

    [Fact]
    public void UserConnection_ExpiredAccessTokenWithoutRefreshToken_IsNotConnected()
    {
        var user = YotoUser("token", null, Now.AddMinutes(-1));

        user.IsYotoConnected(Now).Should().BeFalse();
    }

    [Fact]
    public void UserConnection_UnexpiredAccessTokenWithoutRefreshToken_IsConnected()
    {
        YotoUser("token", null, Now.AddMinutes(1)).IsYotoConnected(Now).Should().BeTrue();
    }

    [Fact]
    public void UserConnection_NoTokens_IsNotConnected()
    {
        var user = YotoUser(null, null, null);

        user.IsYotoConnected(Now).Should().BeFalse();
        user.HasUsableYotoAccessToken(Now).Should().BeFalse();
        user.YotoNeedsReconnect(Now).Should().BeFalse();
    }

    [Fact]
    public void UserConnection_RejectedRefreshToken_IsConnectedButNeedsReconnect()
    {
        var user = YotoUser("token", "refresh", Now.AddMinutes(-1));
        user.YotoRefreshRejectedAt = Now.AddMinutes(-1);

        user.IsYotoConnected(Now).Should().BeTrue();
        user.YotoNeedsReconnect(Now).Should().BeTrue();
    }

    [Fact]
    public void UserConnection_RejectedRefreshTokenAfterDisconnect_DoesNotNeedReconnect()
    {
        var user = YotoUser(null, null, null);
        user.YotoRefreshRejectedAt = Now.AddMinutes(-1);

        user.YotoNeedsReconnect(Now).Should().BeFalse();
    }

    [Fact]
    public void UserConnection_AccessTokenWithoutExpiry_IsNotUsable()
    {
        YotoUser("token", "refresh", null).HasUsableYotoAccessToken(Now).Should().BeFalse();
    }

    // =========================================================================
    // CardTransfer
    // =========================================================================

    [Fact]
    public void CardTransfer_EffectiveAge_UsesSuggestedWhenNoOverride()
    {
        var transfer = TestData.CreateCardTransfer();
        transfer.SuggestedMinAge = 5;
        transfer.SuggestedMaxAge = 10;
        transfer.OverrideMinAge = null;
        transfer.OverrideMaxAge = null;

        transfer.EffectiveMinAge.Should().Be(5);
        transfer.EffectiveMaxAge.Should().Be(10);
    }

    [Fact]
    public void CardTransfer_EffectiveAge_UsesOverrideWhenSet()
    {
        var transfer = TestData.CreateCardTransfer();
        transfer.SuggestedMinAge = 5;
        transfer.SuggestedMaxAge = 10;
        transfer.OverrideMinAge = 3;
        transfer.OverrideMaxAge = 7;

        transfer.EffectiveMinAge.Should().Be(3);
        transfer.EffectiveMaxAge.Should().Be(7);
    }

    [Fact]
    public void CardTransfer_EffectiveAge_PartialOverrideMixesValues()
    {
        var transfer = TestData.CreateCardTransfer();
        transfer.SuggestedMinAge = 5;
        transfer.SuggestedMaxAge = 10;
        transfer.OverrideMinAge = 2;
        transfer.OverrideMaxAge = null; // Keep suggested max

        transfer.EffectiveMinAge.Should().Be(2);
        transfer.EffectiveMaxAge.Should().Be(10);
    }

    // =========================================================================
    // TrackMapping
    // =========================================================================

    [Fact]
    public void TrackMapping_IsUploaded_TrueWhenSha256Set()
    {
        var mapping = TestData.CreateTrackMapping(sha256: "abc123");
        mapping.IsUploaded.Should().BeTrue();
    }

    [Fact]
    public void TrackMapping_IsUploaded_FalseWhenSha256Null()
    {
        var mapping = TestData.CreateTrackMapping(sha256: null);
        mapping.IsUploaded.Should().BeFalse();
    }

    [Fact]
    public void TrackMapping_IsUploaded_FalseWhenSha256Empty()
    {
        var mapping = TestData.CreateTrackMapping();
        mapping.YotoTranscodedSha256 = "";
        mapping.IsUploaded.Should().BeFalse();
    }

    // =========================================================================
    // BaseEntity
    // =========================================================================

    [Fact]
    public void BaseEntity_NewEntity_HasIdAndTimestamps()
    {
        var transfer = TestData.CreateCardTransfer();
        transfer.Id.Should().NotBeEmpty();
        transfer.CreatedAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));
        transfer.UpdatedAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));
    }
}
