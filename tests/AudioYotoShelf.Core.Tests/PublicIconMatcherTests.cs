using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Services;
using FluentAssertions;

namespace AudioYotoShelf.Core.Tests;

public class PublicIconMatcherTests
{
    // Yoto wants media ids of exactly 43 characters.
    private static string Id(char c) => new(c, PublicIconMatcher.YotoMediaIdLength);

    private static YotoPublicIcon Icon(char id, string title, params string[] tags) =>
        new(Id(id), title, tags, $"https://icons.example/{id}.png");

    [Fact]
    public void FindStrict_AnIconNamedForATitleWord_Matches()
    {
        var dragon = Icon('a', "Dragon", "fantasy", "animal");

        PublicIconMatcher.FindStrict("The Dragon's Lair", [Icon('b', "Tree"), dragon]).Should().Be(dragon);
    }

    [Fact]
    public void FindStrict_APluralTitleWord_FindsTheSingularIcon()
    {
        var dragon = Icon('a', "Dragon");

        PublicIconMatcher.FindStrict("Dragons", [dragon]).Should().Be(dragon);
    }

    [Fact]
    public void FindStrict_OneTagHitAlone_IsNotEnough()
    {
        var icons = new[] { Icon('a', "Castle", "dragon") };

        PublicIconMatcher.FindStrict("Dragon", icons).Should().BeNull();
        PublicIconMatcher.FindRelaxed("Dragon", icons).Should().Be(icons[0]);
    }

    [Fact]
    public void FindStrict_TwoTagHits_AreEnough()
    {
        var icon = Icon('a', "Castle", "dragon", "lair");

        PublicIconMatcher.FindStrict("The Dragon's Lair", [icon]).Should().Be(icon);
    }

    [Fact]
    public void FindStrict_AnIconThatCoversLittleOfALongTitle_IsRefused()
    {
        var day = Icon('a', "Day");

        // 1 of 3 keywords (dursley, bad, day): a picture of a day is not a picture of this chapter.
        PublicIconMatcher.FindStrict("Mr Dursley's Bad Day", [day]).Should().BeNull();
        PublicIconMatcher.FindRelaxed("Mr Dursley's Bad Day", [day]).Should().Be(day);
    }

    // Real names from Yoto's published icon list.
    [Theory]
    [InlineData("The Open Road", "Rocky Road - Bag of Marshmallows")]
    [InlineData("A Day with the Beavers", "Yoto Daily - Word of the Day")]
    public void FindStrict_OneWordOfALongIconName_IsNotEnough(string title, string iconTitle)
    {
        var icon = Icon('a', iconTitle);

        PublicIconMatcher.FindStrict(title, [icon]).Should().BeNull();
        PublicIconMatcher.FindRelaxed(title, [icon]).Should().Be(icon);
    }

    [Fact]
    public void Find_PrefersTheHigherScoreThenTheShorterTitle()
    {
        var tagOnly = Icon('a', "Castle", "dragon", "lair");        // score 2
        var titled = Icon('b', "Dragon Lair");                       // score 4
        var shorter = Icon('c', "Lair Dragon");                      // score 4, same length: first one wins
        var longer = Icon('d', "Big Red Dragon Lair");               // score 4, longer title

        PublicIconMatcher.FindStrict("Dragon Lair", [tagOnly, longer, titled, shorter]).Should().Be(titled);
    }

    [Fact]
    public void Find_AnIconWithoutAWellFormedMediaId_IsNeverOffered()
    {
        var shortId = new YotoPublicIcon("abc", "Dragon", [], "https://icons.example/x.png");
        var noId = new YotoPublicIcon(null!, "Dragon", [], "https://icons.example/y.png");

        PublicIconMatcher.FindStrict("Dragon", [shortId, noId]).Should().BeNull();
        PublicIconMatcher.FindRelaxed("Dragon", [shortId, noId]).Should().BeNull();
    }

    [Fact]
    public void Find_AnIconWithNoTags_IsStillMatchedOnItsTitle()
    {
        var untagged = new YotoPublicIcon(Id('a'), "Dragon", null!, "https://icons.example/a.png");

        PublicIconMatcher.FindStrict("Dragon", [untagged]).Should().Be(untagged);
    }

    [Theory]
    [InlineData("Chapter 7")]
    [InlineData("Disc 1 - 03")]
    [InlineData("")]
    [InlineData(null)]
    public void Find_ATitleWithNothingToMatchOn_FindsNothing(string? title)
    {
        var icons = new[] { Icon('a', "Chapter", "seven", "track") };

        PublicIconMatcher.FindStrict(title, icons).Should().BeNull();
        PublicIconMatcher.FindRelaxed(title, icons).Should().BeNull();
    }

    [Fact]
    public void Find_AnEmptyLibrary_FindsNothing() =>
        PublicIconMatcher.FindStrict("Dragon", []).Should().BeNull();
}
