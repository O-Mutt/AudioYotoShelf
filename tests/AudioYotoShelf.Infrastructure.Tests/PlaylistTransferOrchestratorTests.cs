using AudioYotoShelf.Core.Configuration;
using AudioYotoShelf.Core.DTOs.CardSet;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using AudioYotoShelf.Infrastructure.Tests.Fixtures;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

public partial class PlaylistTransferOrchestratorTests : IDisposable
{
    private readonly InMemoryDbFixture _fixture;
    private readonly Mock<IAudiobookshelfService> _absService = new();
    private readonly Mock<IYotoService> _yotoService = new();
    private readonly Mock<IIconGenerationService> _iconService = new();
    private readonly Mock<IPublicIconCatalog> _publicIcons = new();
    private readonly Mock<IChapterExtractor> _chapterExtractor = new();
    private readonly TransferRuns _runs = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly Mock<IProgressHeartbeat> _heartbeat = new();
    private readonly Mock<ICardSetProgressNotifier> _cardSetNotifier = new();
    private readonly PlaylistTransferOrchestrator _sut;
    private readonly string _tempDir = Directory.CreateTempSubdirectory("ays-playlist-").FullName;

    public PlaylistTransferOrchestratorTests()
    {
        _fixture = new InMemoryDbFixture();
        _sut = CreateSut(_tempDir);

        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new YotoTranscodeResult("sha-123", null, null, null));
        _yotoService.Setup(s => s.UploadCustomIconAsync(
                It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestData.CreateYotoIconUpload());
        _iconService.Setup(s => s.GenerateBookIconAsync(
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        _iconService.Setup(s => s.BuildBookIconPrompt(It.IsAny<string>(), It.IsAny<string?>()))
            .Returns((string bookTitle, string? genre) => $"book prompt: {bookTitle}");
        _publicIcons.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<YotoPublicIcon>());
        _absService.Setup(s => s.DownloadAudioFileAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(new byte[100]));
    }

    private PlaylistTransferOrchestrator CreateSut(string tempDirectory, YotoCardLimits? limits = null) => new(
        _fixture.DbContext, _absService.Object, _yotoService.Object,
        new IconLookup(_fixture.DbContext, _iconService.Object, _yotoService.Object, _publicIcons.Object, Mock.Of<ILogger<IconLookup>>()),
        _chapterExtractor.Object,
        new TrackSplitter(_chapterExtractor.Object, new CardCapacityCalculator(limits ?? new YotoCardLimits()), Mock.Of<ILogger<TrackSplitter>>()),
        new TrackPlanner(limits ?? new YotoCardLimits()), new CardCapacityCalculator(limits ?? new YotoCardLimits()),
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Transfer:TempDirectory"] = tempDirectory })
            .Build(),
        _runs, _heartbeat.Object, _cardSetNotifier.Object, new TransferTimeouts(), _clock,
        Mock.Of<ILogger<PlaylistTransferOrchestrator>>());

    public void Dispose()
    {
        _fixture.Dispose();
        Directory.Delete(_tempDir, recursive: true);
    }

    private async Task<Guid> SeedPlaylistAsync(PlaylistStatus status = PlaylistStatus.Draft,
        TrackGrouping grouping = TrackGrouping.Chapters, params PlaylistItem[] items)
    {
        var user = TestData.CreateUserConnection();
        _fixture.DbContext.UserConnections.Add(user);

        var playlist = new Playlist
        {
            UserConnectionId = user.Id,
            Name = "Mix",
            DefaultGrouping = grouping,
            Status = status
        };
        foreach (var item in items)
        {
            item.PlaylistId = playlist.Id;
            playlist.Items.Add(item);
        }
        _fixture.DbContext.Playlists.Add(playlist);
        await _fixture.DbContext.SaveChangesAsync();
        return playlist.Id;
    }

    private void SetupBook(string itemId, AudioYotoShelf.Core.DTOs.Audiobookshelf.AbsBookMedia media) =>
        _absService.Setup(s => s.GetLibraryItemAsync(
                It.IsAny<string>(), It.IsAny<string>(), itemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(TestData.CreateAbsLibraryItem(itemId, media));

    [Fact]
    public async Task TransferPlaylist_BuildsOneCardWithChapterPerBook()
    {
        YotoCardContent? captured = null;
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, YotoCardContent, YotoCardMetadata, string?, string?, CancellationToken>(
                (_, content, _, _, _, _) => captured = content)
            .ReturnsAsync("card-abc");

        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.Chapters,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "book-1", Position = 0, BookTitle = "Book 1",
                    TrackDurations = [300, 300], TrackBytes = [1_000_000, 1_000_000] },
                new PlaylistItem { AbsLibraryItemId = "book-2", Position = 1, BookTitle = "Book 2",
                    TrackDurations = [300], TrackBytes = [1_000_000] },
            ]);

        SetupBook("book-1", TestData.CreateAbsMedia(audioFiles:
        [
            TestData.CreateAbsAudioFile(0, "ino-1", duration: 300),
            TestData.CreateAbsAudioFile(1, "ino-2", duration: 300),
        ]));
        SetupBook("book-2", TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-3", duration: 300)], chapters: []));

        await _sut.TransferPlaylistAsync(playlistId);

        var playlist = await _fixture.DbContext.Playlists.FirstAsync(p => p.Id == playlistId);
        playlist.Status.Should().Be(PlaylistStatus.Transferred);
        playlist.YotoCardId.Should().Be("card-abc");

        captured.Should().NotBeNull();
        captured!.Chapters.Should().HaveCount(2);                 // one chapter per book
        captured.Chapters.Sum(c => c.Tracks.Length).Should().Be(3); // 2 + 1 tracks
    }

    private async Task<Guid> SeedTwoBookSetCardAsync(Guid cardSetId)
    {
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("card-abc");
        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.Chapters,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "book-1", Position = 0, BookTitle = "Book 1",
                    TrackDurations = [300, 300], TrackBytes = [1_000_000, 1_000_000] },
                new PlaylistItem { AbsLibraryItemId = "book-2", Position = 1, BookTitle = "Book 2",
                    TrackDurations = [300], TrackBytes = [1_000_000] },
            ]);
        var playlist = await _fixture.DbContext.Playlists.SingleAsync(p => p.Id == playlistId);
        playlist.CardSetId = cardSetId;
        playlist.SetIndex = 2;
        playlist.CurrentStep = "left from an earlier send";
        await _fixture.DbContext.SaveChangesAsync();
        SetupBook("book-1", TestData.CreateAbsMedia(audioFiles:
        [
            TestData.CreateAbsAudioFile(0, "ino-1", duration: 300),
            TestData.CreateAbsAudioFile(1, "ino-2", duration: 300),
        ]));
        SetupBook("book-2", TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-3", duration: 300)], chapters: []));
        return playlistId;
    }

    [Fact]
    public async Task TransferPlaylist_ACardOfASet_PushesEachNewStepToTheSetAsTransferring()
    {
        var cardSetId = Guid.NewGuid();
        var pushed = new List<CardSetProgressUpdate>();
        _cardSetNotifier.Setup(n => n.CardChangedAsync(It.IsAny<CardSetProgressUpdate>(), It.IsAny<CancellationToken>()))
            .Callback<CardSetProgressUpdate, CancellationToken>((u, _) => pushed.Add(u))
            .Returns(Task.CompletedTask);
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Stream _, long _, string _, IProgress<int>? progress, CancellationToken _) =>
            {
                progress!.Report(30);
                progress.Report(30);   // the same words again: not pushed twice
                progress.Report(80);
                return new YotoTranscodeResult("sha-123", null, null, null);
            });
        var playlistId = await SeedTwoBookSetCardAsync(cardSetId);

        await _sut.TransferPlaylistAsync(playlistId);

        pushed.Should().OnlyContain(u => u.CardSetId == cardSetId && u.PlaylistId == playlistId
            && u.CardIndex == 2 && u.Status == PlaylistStatus.Transferring && u.ErrorMessage == null);
        pushed.Select(u => u.CurrentStep).Should().Equal(
            "Book 1 of 2: downloading from Audiobookshelf",
            "Book 1 of 2: uploading track 1 of 2",
            "Book 1 of 2: transcoding track 1 of 2 on Yoto… 50%",
            "Book 1 of 2: uploading track 2 of 2",
            "Book 1 of 2: transcoding track 2 of 2 on Yoto… 50%",
            "Book 2 of 2: downloading from Audiobookshelf",
            "Book 2 of 2: uploading track 1 of 1",
            "Book 2 of 2: transcoding track 1 of 1 on Yoto… 50%",
            "Creating the Yoto card");
        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, "Book 2 of 2: uploading track 1 of 1"), Times.AtLeastOnce);
        (await _fixture.DbContext.Playlists.SingleAsync(p => p.Id == playlistId)).CurrentStep.Should().BeNull();
    }

    [Fact]
    public async Task TransferPlaylist_ACardOutsideASet_PushesNoStep()
    {
        var playlistId = await SeedPlaylistAsync(items:
            new PlaylistItem
            {
                AbsLibraryItemId = "book-1",
                Position = 0,
                BookTitle = "Book 1",
                TrackDurations = [300],
                TrackBytes = [1_000_000]
            });
        SetupBook("book-1", TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-1", duration: 300)], chapters: []));
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("card-abc");

        await _sut.TransferPlaylistAsync(playlistId);

        _cardSetNotifier.VerifyNoOtherCalls();
        // One book: no "Book 1 of 1" in front.
        _heartbeat.Verify(h => h.PlaylistProgressedAsync(playlistId, "Uploading track 1 of 1"), Times.AtLeastOnce);
    }

    [Theory]
    [InlineData(0, "uploading track 2 of 5")]
    [InlineData(59, "uploading track 2 of 5")]
    [InlineData(60, "transcoding track 2 of 5 on Yoto… 0%")]
    [InlineData(100, "transcoding track 2 of 5 on Yoto… 100%")]
    public void DescribeUpload_SaysUploadingThenYotosTranscodePercent(int progress, string expected) =>
        PlaylistTransferOrchestrator.DescribeUpload("track 2 of 5", progress).Should().Be(expected);

    [Fact]
    public async Task TransferPlaylist_DeletesEachBooksTempFilesBeforeTheNextBookDownloads()
    {
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("card-abc");

        string[]? onDiskWhenBook2Starts = null;
        _absService.Setup(s => s.DownloadAudioFileAsync(
                It.IsAny<string>(), It.IsAny<string>(), "book-2", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                onDiskWhenBook2Starts ??= Directory.GetFiles(_tempDir);
                return new MemoryStream(new byte[100]);
            });

        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.Chapters,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "book-1", Position = 0, BookTitle = "Book 1",
                    TrackDurations = [300, 300], TrackBytes = [1_000_000, 1_000_000] },
                new PlaylistItem { AbsLibraryItemId = "book-2", Position = 1, BookTitle = "Book 2",
                    TrackDurations = [300], TrackBytes = [1_000_000] },
            ]);

        SetupBook("book-1", TestData.CreateAbsMedia(audioFiles:
        [
            TestData.CreateAbsAudioFile(0, "ino-1", duration: 300),
            TestData.CreateAbsAudioFile(1, "ino-2", duration: 300),
        ]));
        SetupBook("book-2", TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-3", duration: 300)], chapters: []));

        await _sut.TransferPlaylistAsync(playlistId);

        onDiskWhenBook2Starts.Should().NotBeNull().And.BeEmpty();
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    [Fact]
    public async Task TransferPlaylist_DeletesABooksMergedAndSplitFilesBeforeTheNextBookDownloads()
    {
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("card-abc");

        // The extractor mock writes real files so the test sees what ffmpeg would leave behind.
        string WriteTempFile(string name)
        {
            var path = Path.Combine(_tempDir, name);
            File.WriteAllBytes(path, new byte[100]);
            return path;
        }
        _chapterExtractor.Setup(e => e.ConcatenateAsync(
                It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => WriteTempFile("merged.m4a"));
        _chapterExtractor.Setup(e => e.SplitAtAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (IReadOnlyList<string>)[WriteTempFile("segment_000.m4a"), WriteTempFile("segment_001.m4a")]);

        string[]? onDiskWhenBook2Starts = null;
        _absService.Setup(s => s.DownloadAudioFileAsync(
                It.IsAny<string>(), It.IsAny<string>(), "book-2", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                onDiskWhenBook2Starts ??= Directory.GetFiles(_tempDir);
                return new MemoryStream(new byte[100]);
            });

        // Book 1 merges to one 4000 s track, over the 1 h per-track limit, so it is also split.
        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.SingleTrack,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "book-1", Position = 0, BookTitle = "Book 1",
                    TrackDurations = [2000, 2000], TrackBytes = [1_000_000, 1_000_000] },
                new PlaylistItem { AbsLibraryItemId = "book-2", Position = 1, BookTitle = "Book 2",
                    TrackDurations = [300], TrackBytes = [1_000_000] },
            ]);

        SetupBook("book-1", TestData.CreateAbsMedia(audioFiles:
        [
            TestData.CreateAbsAudioFile(0, "ino-1", duration: 2000),
            TestData.CreateAbsAudioFile(1, "ino-2", duration: 2000),
        ]));
        SetupBook("book-2", TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-3", duration: 300)], chapters: []));

        await _sut.TransferPlaylistAsync(playlistId);

        _chapterExtractor.Verify(e => e.ConcatenateAsync(
            It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()), Times.Once);
        _chapterExtractor.Verify(e => e.SplitAtAsync(
            It.IsAny<string>(), It.IsAny<IReadOnlyList<double>>(), It.IsAny<string>(), It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()), Times.Once);
        onDiskWhenBook2Starts.Should().NotBeNull().And.BeEmpty();
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    [Fact]
    public async Task TransferPlaylist_BookThatFailsMidway_StillDeletesItsTempFiles()
    {
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("upload failed"));

        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.Chapters,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "book-1", Position = 0, BookTitle = "Book 1",
                    TrackDurations = [300, 300], TrackBytes = [1_000_000, 1_000_000] },
            ]);
        SetupBook("book-1", TestData.CreateAbsMedia(audioFiles:
        [
            TestData.CreateAbsAudioFile(0, "ino-1", duration: 300),
            TestData.CreateAbsAudioFile(1, "ino-2", duration: 300),
        ]));

        var act = () => _sut.TransferPlaylistAsync(playlistId);

        await act.Should().ThrowAsync<HttpRequestException>();
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    [Fact]
    public async Task TransferPlaylist_DownloadThatFailsPartway_DeletesThePartialFile()
    {
        string[]? onDiskWhenItFailed = null;
        _absService.Setup(s => s.DownloadAudioFileAsync(
                It.IsAny<string>(), It.IsAny<string>(), "book-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new FailsAfterFirstChunkStream(() =>
            {
                onDiskWhenItFailed = Directory.GetFiles(_tempDir);
                return new HttpRequestException("connection reset");
            }));
        var playlistId = await SeedSingleFileBookAsync();

        var act = () => _sut.TransferPlaylistAsync(playlistId);

        await act.Should().ThrowAsync<HttpRequestException>();
        onDiskWhenItFailed.Should().ContainSingle();
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    [Fact]
    public async Task TransferPlaylist_DownloadCancelledPartway_DeletesThePartialFile()
    {
        using var cts = new CancellationTokenSource();
        string[]? onDiskWhenCancelled = null;
        _absService.Setup(s => s.DownloadAudioFileAsync(
                It.IsAny<string>(), It.IsAny<string>(), "book-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new FailsAfterFirstChunkStream(() =>
            {
                onDiskWhenCancelled = Directory.GetFiles(_tempDir);
                cts.Cancel();
                return new OperationCanceledException(cts.Token);
            }));
        var playlistId = await SeedSingleFileBookAsync();

        var act = () => _sut.TransferPlaylistAsync(playlistId, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        onDiskWhenCancelled.Should().ContainSingle();
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    private async Task<Guid> SeedSingleFileBookAsync()
    {
        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.Chapters,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "book-1", Position = 0, BookTitle = "Book 1",
                    TrackDurations = [300], TrackBytes = [1_000_000] },
            ]);
        SetupBook("book-1", TestData.CreateAbsMedia(
            audioFiles: [TestData.CreateAbsAudioFile(0, "ino-1", duration: 300)], chapters: []));
        return playlistId;
    }

    [Fact]
    public async Task TransferPlaylist_MultiFileBook_TitlesEachTrackFromTheMatchingChapter()
    {
        // Audiobookshelf's AudioFile.Index is 1-based (confirmed live against a real book) —
        // file 1 is the first file, and lines up with chapters[0].
        YotoCardContent? captured = null;
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, YotoCardContent, YotoCardMetadata, string?, string?, CancellationToken>(
                (_, content, _, _, _, _) => captured = content)
            .ReturnsAsync("card-abc");

        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.Chapters,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "book-1", Position = 0, BookTitle = "Book 1",
                    TrackDurations = [300, 300], TrackBytes = [1_000_000, 1_000_000] },
            ]);
        SetupBook("book-1", TestData.CreateAbsMedia(
            audioFiles:
            [
                TestData.CreateAbsAudioFile(1, "ino-1", duration: 300),
                TestData.CreateAbsAudioFile(2, "ino-2", duration: 300),
            ],
            chapters:
            [
                TestData.CreateAbsChapter(0, "The Boy Who Lived", 0, 300),
                TestData.CreateAbsChapter(1, "The Vanishing Glass", 300, 600),
            ]));

        await _sut.TransferPlaylistAsync(playlistId);

        captured.Should().NotBeNull();
        captured!.Chapters.Single().Tracks.Select(t => t.Title)
            .Should().Equal("The Boy Who Lived", "The Vanishing Glass");
    }

    [Fact]
    public async Task TransferPlaylist_OverCapacity_FailsWithoutBuildingCard()
    {
        var playlistId = await SeedPlaylistAsync(
            grouping: TrackGrouping.Chapters,
            items:
            [
                new PlaylistItem { AbsLibraryItemId = "huge", Position = 0, BookTitle = "Huge",
                    TrackDurations = [43200], TrackBytes = [50_000_000] }, // 12 h ≈ 515 MB transcoded > 500 MB
            ]);

        var act = () => _sut.TransferPlaylistAsync(playlistId);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*capacity*");

        var playlist = await _fixture.DbContext.Playlists.FirstAsync(p => p.Id == playlistId);
        playlist.Status.Should().Be(PlaylistStatus.Failed);
        playlist.YotoCardId.Should().BeNull();
        _yotoService.Verify(s => s.CreateOrUpdateCardAsync(
            It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Serves one chunk of audio, then fails the way a dropped connection or a cancelled job does mid-download.</summary>
    private sealed class FailsAfterFirstChunkStream(Func<Exception> fail) : Stream
    {
        private bool _served;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(Span<byte> buffer)
        {
            if (_served) throw fail();
            _served = true;
            var count = Math.Min(100, buffer.Length);
            buffer[..count].Clear();
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Task.FromResult(Read(buffer, offset, count));

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
