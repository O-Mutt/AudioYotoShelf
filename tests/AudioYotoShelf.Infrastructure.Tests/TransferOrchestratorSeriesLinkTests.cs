using AudioYotoShelf.Core.DTOs.Audiobookshelf;
using AudioYotoShelf.Core.Tests.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

/// <summary>
/// A transfer stores the series and library IDs from the item it already reads, so the Transfers page
/// can link the series name to Series detail (#177).
/// </summary>
public partial class TransferOrchestratorTests
{
    private void ServeAnyItemAs(AbsLibraryItem item) =>
        _absService.Setup(s => s.GetLibraryItemAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(item);

    private static AbsLibraryItem BookInSeries(string seriesId, string libraryId) =>
        TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(
            TestData.CreateAbsMetadata(seriesName: "The Series", seriesSequence: "1") with
            {
                Series = [new AbsSeries(seriesId, "The Series", "1")],
            })) with
        { LibraryId = libraryId };

    [Fact]
    public async Task TransferBookAsync_BookInASeries_StoresAndReturnsTheSeriesAndLibraryIds()
    {
        var user = await SeedUserAsync();
        ServeAnyItemAs(BookInSeries("ser-42", "lib-7"));

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        result.AbsSeriesId.Should().Be("ser-42");
        result.AbsLibraryId.Should().Be("lib-7");
        var stored = await _db.CardTransfers.AsNoTracking().SingleAsync();
        stored.AbsSeriesId.Should().Be("ser-42");
        stored.AbsLibraryId.Should().Be("lib-7");
    }

    [Fact]
    public async Task TransferBookAsync_BookWithNoSeries_LeavesTheSeriesIdNull()
    {
        var user = await SeedUserAsync();
        ServeAnyItemAs(TestData.CreateAbsLibraryItem());

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        result.SeriesName.Should().BeNull();
        result.AbsSeriesId.Should().BeNull();
        result.AbsLibraryId.Should().Be("lib-1");
    }

    [Fact]
    public async Task TransferBookAsync_SeriesWithoutAnId_LeavesTheSeriesIdNullRatherThanEmpty()
    {
        var user = await SeedUserAsync();
        ServeAnyItemAs(BookInSeries(seriesId: "", libraryId: "lib-7"));

        var result = await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        result.SeriesName.Should().Be("The Series");
        result.AbsSeriesId.Should().BeNull();
    }

    [Fact]
    public async Task TransferBookAsync_ReadsTheIdsFromTheItemOnly_WithNoExtraAudiobookshelfCall()
    {
        var user = await SeedUserAsync();
        ServeAnyItemAs(BookInSeries("ser-42", "lib-7"));

        await _sut.TransferBookAsync(user.Id, TestData.CreateTransferRequest());

        _absService.Verify(s => s.GetLibraryItemAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _absService.Verify(s => s.GetSeriesDetailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TransferSeriesAsync_EveryBookTransfer_StoresTheSeriesAndLibraryIds()
    {
        var user = await SeedUserAsync();
        _absService.Setup(s => s.GetSeriesDetailAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestData.CreateAbsSeriesItem("The Series", 2));
        ServeAnyItemAs(BookInSeries("series-1", "lib-1"));

        var results = await _sut.TransferSeriesAsync(user.Id, TestData.CreateSeriesTransferRequest());

        results.Should().HaveCount(2).And.OnlyContain(r => r.AbsSeriesId == "series-1" && r.AbsLibraryId == "lib-1");
    }
}
