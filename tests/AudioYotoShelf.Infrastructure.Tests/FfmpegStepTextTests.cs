using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;

namespace AudioYotoShelf.Infrastructure.Tests;

public class FfmpegStepTextTests
{
    [Theory]
    [InlineData(0.0, false, "Cutting track 2/23 (0%)")]
    [InlineData(0.049, false, "Cutting track 2/23 (0%)")]
    [InlineData(0.35, true, "Re-encoding track 2/23 (35%)")]
    [InlineData(0.379, true, "Re-encoding track 2/23 (35%)")]
    [InlineData(0.999, true, "Re-encoding track 2/23 (95%)")]
    [InlineData(1.0, true, "Re-encoding track 2/23 (100%)")]
    [InlineData(7.0, false, "Cutting track 2/23 (100%)")]
    public void Describe_WithALength_NamesTheRunAndTheLastFivePercentReached(double fraction, bool reencoding, string expected) =>
        FfmpegStepText.Describe("Cutting track 2/23", "Re-encoding track 2/23", new FfmpegProgress(fraction, reencoding))
            .Should().Be(expected);

    [Theory]
    [InlineData(false, "Cutting track 2/23")]
    [InlineData(true, "Re-encoding track 2/23")]
    public void Describe_WithoutALength_SaysNoPercent(bool reencoding, string expected) =>
        FfmpegStepText.Describe("Cutting track 2/23", "Re-encoding track 2/23", new FfmpegProgress(null, reencoding))
            .Should().Be(expected);
}
