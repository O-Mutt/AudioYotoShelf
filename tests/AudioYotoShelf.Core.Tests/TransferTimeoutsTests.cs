using AudioYotoShelf.Core.Configuration;
using FluentAssertions;

namespace AudioYotoShelf.Core.Tests;

public class TransferTimeoutsTests
{
    [Fact]
    public void Defaults_AreTheLimitsFromIssue184()
    {
        var timeouts = new TransferTimeouts();

        timeouts.DownloadIdleTimeout.Should().Be(TimeSpan.FromMinutes(2));
        timeouts.StalledAfter.Should().Be(TimeSpan.FromMinutes(30));
        timeouts.ProgressWriteInterval.Should().Be(TimeSpan.FromSeconds(30));
        timeouts.FfmpegTimeoutFloor.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(5 * 3600)] // 5 minutes at the default 1 minute per hour: still the floor
    public void FfmpegTimeoutFor_ShortAudio_GetsTheFloor(double seconds)
    {
        new TransferTimeouts().FfmpegTimeoutFor(seconds).Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void FfmpegTimeoutFor_LongAudio_ScalesWithItsLength()
    {
        new TransferTimeouts().FfmpegTimeoutFor(20 * 3600).Should().Be(TimeSpan.FromMinutes(20));
    }

    [Fact]
    public void FfmpegTimeoutFor_Reencoding_GetsTenMinutesPerHourOfAudio()
    {
        // A 26-hour E-AC-3 book re-encoded in one run (#234).
        new TransferTimeouts().FfmpegTimeoutFor(26 * 3600, reencode: true).Should().Be(TimeSpan.FromHours(26 * 10 / 60.0));
    }

    [Fact]
    public void FfmpegTimeoutFor_ShortReencode_StillGetsTheFloor()
    {
        new TransferTimeouts().FfmpegTimeoutFor(60, reencode: true).Should().Be(TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-10)]
    public void FfmpegTimeoutFor_ALengthThatIsNotANumber_GetsTheFloor(double seconds)
    {
        new TransferTimeouts().FfmpegTimeoutFor(seconds).Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void Validate_Defaults_Pass()
    {
        var act = () => new TransferTimeouts().Validate();

        act.Should().NotThrow();
    }

    public static TheoryData<Action<TransferTimeouts>, string> ZeroSettings() => new()
    {
        { t => t.DownloadIdleTimeout = TimeSpan.Zero, "DownloadIdleTimeout" },
        { t => t.FfmpegTimeoutFloor = TimeSpan.Zero, "FfmpegTimeoutFloor" },
        { t => t.FfmpegTimeoutPerAudioHour = TimeSpan.FromSeconds(-1), "FfmpegTimeoutPerAudioHour" },
        { t => t.FfmpegReencodeTimeoutPerAudioHour = TimeSpan.Zero, "FfmpegReencodeTimeoutPerAudioHour" },
        { t => t.StalledAfter = TimeSpan.Zero, "StalledAfter" },
        { t => t.ProgressWriteInterval = TimeSpan.Zero, "ProgressWriteInterval" },
        { t => t.TranscodeTimeoutFloor = TimeSpan.Zero, "TranscodeTimeoutFloor" },
        { t => t.TranscodeTimeoutPerAudioHour = TimeSpan.FromSeconds(-1), "TranscodeTimeoutPerAudioHour" },
        { t => t.TranscodeTimeoutCeiling = TimeSpan.Zero, "TranscodeTimeoutCeiling" },
    };

    [Theory]
    [MemberData(nameof(ZeroSettings))]
    public void Validate_AZeroOrNegativeLimit_FailsNamingIt(Action<TransferTimeouts> change, string setting)
    {
        var timeouts = new TransferTimeouts();
        change(timeouts);

        var act = () => timeouts.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage($"*Transfer:{setting}*");
    }

    [Fact]
    public void Validate_AStallLimitNoLongerThanTheWriteInterval_Fails()
    {
        // Every healthy run would look stalled between two writes.
        var act = () => new TransferTimeouts
        {
            StalledAfter = TimeSpan.FromSeconds(30),
            ProgressWriteInterval = TimeSpan.FromSeconds(30),
        }.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*StalledAfter*ProgressWriteInterval*");
    }

    [Fact]
    public void TranscodeDefaults_KeepThirtyMinutesAsTheLeastAnyTrackGets()
    {
        var timeouts = new TransferTimeouts();

        (timeouts.TranscodeTimeoutFloor, timeouts.TranscodeTimeoutPerAudioHour, timeouts.TranscodeTimeoutCeiling)
            .Should().Be((TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(10), TimeSpan.FromHours(2)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(22 * 60)] // the 22-minute track from #233, which Yoto transcoded in about a minute
    [InlineData(3 * 3600)] // 30 minutes at 10 a hour: exactly the floor
    [InlineData(double.NaN)]
    [InlineData(-10)]
    public void TranscodeTimeoutFor_ShortOrUnknownLength_GetsTheFloor(double seconds)
    {
        new TransferTimeouts().TranscodeTimeoutFor(seconds).Should().Be(TimeSpan.FromMinutes(30));
    }

    [Fact]
    public void TranscodeTimeoutFor_ALongTrack_ScalesWithItsLength()
    {
        new TransferTimeouts().TranscodeTimeoutFor(5 * 3600).Should().Be(TimeSpan.FromMinutes(50));
    }

    [Fact]
    public void TranscodeTimeoutFor_AVeryLongTrack_StopsAtTheCeiling()
    {
        // The 29-hour track from #233.
        new TransferTimeouts().TranscodeTimeoutFor(29 * 3600).Should().Be(TimeSpan.FromHours(2));
    }

    [Fact]
    public void Validate_ATranscodeCeilingBelowTheFloor_Fails()
    {
        var act = () => new TransferTimeouts
        {
            TranscodeTimeoutFloor = TimeSpan.FromHours(1),
            TranscodeTimeoutCeiling = TimeSpan.FromMinutes(45),
        }.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*TranscodeTimeoutCeiling*TranscodeTimeoutFloor*");
    }
}
