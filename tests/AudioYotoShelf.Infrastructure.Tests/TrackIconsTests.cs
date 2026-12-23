using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;

namespace AudioYotoShelf.Infrastructure.Tests;

// What the transfer's track list says about each icon is worked out from the stored row, with no new column (#251).
public class TrackIconsTests
{
    private const string BookTitle = "The Moon Book";

    private static GeneratedIcon Icon(
        IconSource source, string contextTitle = $"{BookTitle} - The Dragon", string? contentHash = "hash") => new()
        {
            Prompt = "p",
            ContextTitle = contextTitle,
            Source = source,
            YotoMediaId = "media",
            YotoIconUrl = "https://icons.example/a.png",
            ContentHash = contentHash,
        };

    [Theory]
    [InlineData(IconSource.GeminiGenerated, "GeminiGenerated")]
    [InlineData(IconSource.YotoPublicLibrary, "YotoPublicLibrary")]
    [InlineData(IconSource.AudiobookshelfCover, "AudiobookshelfCover")]
    [InlineData(IconSource.UserUploaded, "UserUploaded")]
    public void SourceOf_AChapterIcon_IsItsStoredSource(IconSource source, string expected) =>
        TrackIcons.SourceOf(Icon(source), BookTitle).Should().Be(expected);

    [Theory]
    [InlineData(IconSource.GeminiGenerated)]
    [InlineData(IconSource.YotoPublicLibrary)]
    public void SourceOf_AnIconMadeForTheBookTitle_IsTheBookIcon(IconSource source) =>
        TrackIcons.SourceOf(Icon(source, contextTitle: BookTitle), BookTitle).Should().Be("BookIcon");

    [Fact]
    public void SourceOf_ALooseLibraryMatch_IsReportedAsOne_EvenForTheBookTitle()
    {
        var loose = Icon(IconSource.YotoPublicLibrary, contextTitle: BookTitle, contentHash: null);

        TrackIcons.SourceOf(loose, BookTitle).Should().Be("YotoLibraryLoose");
    }

    [Fact]
    public void SourceOf_ALooseLibraryMatchForAChapter_IsReportedAsOne() =>
        TrackIcons.SourceOf(Icon(IconSource.YotoPublicLibrary, contentHash: null), BookTitle)
            .Should().Be("YotoLibraryLoose");

    [Fact]
    public void SourceOf_NoIcon_IsNull() => TrackIcons.SourceOf(null, BookTitle).Should().BeNull();

    [Fact]
    public void From_ReportsEachTracksIconUrlAndDerivedSource()
    {
        var transfer = TestData.CreateCardTransfer(title: BookTitle);
        var book = Icon(IconSource.GeminiGenerated, contextTitle: BookTitle);
        var withIcon = TestData.CreateTrackMapping(transfer.Id, "a", "Chapter 1", 0);
        withIcon.GeneratedIcon = book;
        var without = TestData.CreateTrackMapping(transfer.Id, "b", "Chapter 2", 1);
        transfer.TrackMappings = [withIcon, without];

        var tracks = TransferResponses.From(transfer).Tracks;

        tracks.Select(t => (t.IconUrl, t.IconSource)).Should().Equal(
            ("https://icons.example/a.png", "BookIcon"),
            (null, null));
    }

    [Fact]
    public void From_AnIconYotoHoldsWithNoUrl_StillReportsItsSourceAndId()
    {
        var transfer = TestData.CreateCardTransfer(title: BookTitle);
        var noUrl = Icon(IconSource.GeminiGenerated);
        noUrl.YotoIconUrl = null;
        var first = TestData.CreateTrackMapping(transfer.Id, "a", "Chapter 1", 0);
        var second = TestData.CreateTrackMapping(transfer.Id, "b", "Chapter 2", 1);
        foreach (var mapping in new[] { first, second })
        {
            mapping.GeneratedIcon = noUrl;
            mapping.GeneratedIconId = noUrl.Id;
        }
        transfer.TrackMappings = [first, second];

        var tracks = TransferResponses.From(transfer).Tracks;

        tracks.Select(t => (t.IconUrl, t.IconSource, t.IconId)).Should().Equal(
            (null, "GeminiGenerated", noUrl.Id),
            (null, "GeminiGenerated", noUrl.Id));
    }
}
