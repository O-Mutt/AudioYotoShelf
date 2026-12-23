using AudioYotoShelf.Core.Services;
using FluentAssertions;

namespace AudioYotoShelf.Core.Tests;

public class ChapterIconTitlesTests
{
    [Theory]
    [InlineData("Chapter 7")]
    [InlineData("chapter 12")]
    [InlineData("CHAPTER 7.")]
    [InlineData("Chapter 7 of 40")]
    [InlineData("Chapter IV")]
    [InlineData("Part II")]
    [InlineData("Part A")]
    [InlineData("Section 2b")]
    [InlineData("Track 3")]
    [InlineData("Track 03")]
    [InlineData("Disc 1 - 03")]
    [InlineData("Disc 1 Track 3")]
    [InlineData("Book One")]
    [InlineData("Chapter One")]
    [InlineData("Chapter Twenty-One")]
    [InlineData("03")]
    [InlineData("7")]
    [InlineData("1.")]
    [InlineData("One")]
    [InlineData("Twenty-One")]
    // A multi-file book with no chapter for a file is titled by the file's name.
    [InlineData("Track 03.mp3")]
    [InlineData("01.m4b")]
    [InlineData("Kapitel 7")]
    [InlineData("Capítulo 7")]
    [InlineData("Глава 7")]
    [InlineData("Opening Credits")]
    [InlineData("End Credits")]
    [InlineData("Closing Credits")]
    [InlineData("credits")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void IsGeneric_ATitleThatOnlyNumbersTheTrack_IsGeneric(string? title) =>
        ChapterIconTitles.IsGeneric(title).Should().BeTrue();

    [Theory]
    [InlineData("Chapter 7: The Dragon's Lair")]
    [InlineData("The Dragon's Lair")]
    [InlineData("Chapter 7 - Dragons")]
    [InlineData("Part of Your World")]
    [InlineData("Book of Shadows")]
    [InlineData("Act of Kindness")]
    [InlineData("Opening Credits and Dedication")]
    [InlineData("Track 3 - Intro")]
    [InlineData("The Story")]
    [InlineData("Prologue")]
    [InlineData("Introduction")]
    // Roman numerals and single letters look like words; without a label beside them they are words.
    [InlineData("Mix")]
    [InlineData("Civil")]
    [InlineData("I")]
    [InlineData("Dim")]
    // Letters outside a-z are letters: these name something and get their own icon.
    [InlineData("Дракон")]
    [InlineData("Глава 7: Дракон")]
    [InlineData("第一章 龍")]
    public void IsGeneric_ATitleThatNamesSomething_IsNotGeneric(string title) =>
        ChapterIconTitles.IsGeneric(title).Should().BeFalse();

    [Fact]
    public void Keywords_DropStopWordsLabelsNumbersAndShortWords() =>
        ChapterIconTitles.Keywords("Chapter 7: The Dragon's Lair")
            .Should().Equal("dragon", "lair");   // "the", "s" and "7" are not worth matching on

    [Fact]
    public void Keywords_KeepAccentedLettersAndDropAFileExtension() =>
        ChapterIconTitles.Keywords("Le Château.mp3").Should().Equal("château");

    [Fact]
    public void Keywords_AreStemmedAndDistinct() =>
        ChapterIconTitles.Keywords("Dragons and a dragon and glass")
            .Should().Equal("dragon", "glass");  // plural folded; "glass" keeps its double s

    [Fact]
    public void Keywords_OfANumberingTitle_AreEmpty() =>
        ChapterIconTitles.Keywords("Disc 1 - 03").Should().BeEmpty();

    [Fact]
    public void StemmedWords_SplitsOnPunctuationAndFoldsCase() =>
        ChapterIconTitles.StemmedWords("Moon-Lit Nights!").Should().Equal("moon", "lit", "night");
}
