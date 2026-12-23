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

    [Theory]
    [InlineData("The Hobbit - 01", "The Hobbit")]
    [InlineData("01 - The Hobbit", "The Hobbit")]
    [InlineData("The Hobbit - Chapter 3", "The Hobbit")]
    [InlineData("the hobbit: part 2 of 40", "The Hobbit")]
    [InlineData("The Hobbit - 01.mp3", "The Hobbit")]
    [InlineData("Дракон - 01", "Дракон")]
    // A book whose title is a number or a label word still loses it only where it stands whole.
    [InlineData("1984 - 01", "1984")]
    [InlineData("Book 2 - Book", "Book")]
    public void IsGeneric_ATrackNamedAfterTheBookPlusANumber_IsGeneric(string title, string bookTitle) =>
        ChapterIconTitles.IsGeneric(title, bookTitle).Should().BeTrue();

    [Theory]
    [InlineData("The Hobbit - Riddles in the Dark", "The Hobbit")]
    [InlineData("Riddles in the Dark - The Hobbit", "The Hobbit")]
    // The book's words in the middle, or as part of a longer word, are not the book title.
    [InlineData("Return of The Hobbit 3", "The Hobbit")]
    [InlineData("The Hobbits - 01", "The Hobbit")]
    [InlineData("The Hobbit of Doom", "The Hobbit")]
    [InlineData("Book Thief", "Book")]
    // The title is the book's name alone: a one-track book keeps its real title.
    [InlineData("The Hobbit", "The Hobbit")]
    [InlineData("The Hobbit.m4b", "The Hobbit")]
    public void IsGeneric_ATrackThatKeepsAnotherWordAfterTheBookTitleIsRemoved_IsNotGeneric(string title, string bookTitle) =>
        ChapterIconTitles.IsGeneric(title, bookTitle).Should().BeFalse();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("---")]
    public void IsGeneric_WithoutABookTitle_UsesTheTrackTitleAlone(string? bookTitle)
    {
        ChapterIconTitles.IsGeneric("The Hobbit - 01", bookTitle).Should().BeFalse();
        ChapterIconTitles.IsGeneric("Chapter 7", bookTitle).Should().BeTrue();
    }

    [Fact]
    public void IsGeneric_ABookTitledByANumber_StillTreatsItsOwnNameAloneAsANumber() =>
        ChapterIconTitles.IsGeneric("1984", "1984").Should().BeTrue();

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
