using AudioYotoShelf.Core.DTOs.Audiobookshelf;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Entities;
using AudioYotoShelf.Core.Enums;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Core.Services;
using AudioYotoShelf.Core.Tests.Helpers;
using AudioYotoShelf.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

// Mutation-testing additions — the pipeline steps: track mappings, uploads and their progress arithmetic,
// icon generation, and the card content sent to Yoto.
public partial class TransferOrchestratorTests
{
    private static AbsAudioFile[] Files(params (int Index, string Ino, double Duration, long Size)[] files) =>
        files.Select(f => TestData.CreateAbsAudioFile(f.Index, f.Ino, f.Duration, f.Size)).ToArray();

    private async Task<(UserConnection User, CardTransfer Transfer)> SeedTransferAsync()
    {
        var user = await SeedUserAsync();
        var transfer = TestData.CreateCardTransfer(user.Id);
        _db.CardTransfers.Add(transfer);
        await _db.SaveChangesAsync();
        return (user, transfer);
    }

    private async Task<List<TrackMapping>> StoredMappingsAsync(Guid transferId)
    {
        await using var fresh = _dbFixture.NewContext();
        return await fresh.TrackMappings.Where(m => m.CardTransferId == transferId).OrderBy(m => m.ChapterIndex).ToListAsync();
    }

    // --- BuildTrackMappingsAsync

    [Fact]
    public async Task BuildTrackMappings_ItemWithNoAudioFiles_Throws()
    {
        var (user, transfer) = await SeedTransferAsync();
        var item = TestData.CreateAbsLibraryItem(media: TestData.CreateAbsMedia(audioFiles: [], chapters: []));

        var act = () => _sut.BuildTrackMappingsAsync(user, item, transfer, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("Item has no audio files to transfer");
    }

    [Fact]
    public async Task BuildTrackMappings_MultiFileBook_MapsEachFileInIndexOrderAndSavesThem()
    {
        var (user, transfer) = await SeedTransferAsync();
        var media = TestData.CreateAbsMedia(
            audioFiles: Files((2, "ino-b", 200, 2_000), (1, "ino-a", 100, 1_000)),
            chapters: [TestData.CreateAbsChapter(0, "Intro", 0, 100)]);

        var (mappings, chapterPaths) = await _sut.BuildTrackMappingsAsync(
            user, TestData.CreateAbsLibraryItem(media: media), transfer, CancellationToken.None);

        chapterPaths.Should().BeEmpty();
        var stored = await StoredMappingsAsync(transfer.Id);
        stored.Select(m => (m.AbsFileIno, m.ChapterTitle, m.ChapterIndex, m.StartTime, m.EndTime, m.FileSizeBytes))
            .Should().Equal(
                ("ino-a", "Intro", 1, 0.0, 100.0, 1_000L),
                ("ino-b", "chapter2.mp3", 2, 0.0, 200.0, 2_000L));   // no chapter for file 2: falls back to its filename
        mappings.Select(m => m.AbsFileIno).Should().Equal("ino-a", "ino-b");
    }

    [Fact]
    public async Task BuildTrackMappings_SingleFileWithoutChapters_IsOneTrackTitledAfterTheBook()
    {
        var (user, transfer) = await SeedTransferAsync();
        var media = TestData.CreateAbsMedia(
            audioFiles: Files((0, "ino-1", 321, 4_321)), chapters: []);

        var (returned, _) = await _sut.BuildTrackMappingsAsync(
            user, TestData.CreateAbsLibraryItem(media: media), transfer, CancellationToken.None);

        returned.Select(m => m.AbsFileIno).Should().Equal("ino-1");
        var only = (await StoredMappingsAsync(transfer.Id)).Single();
        (only.AbsFileIno, only.ChapterTitle, only.ChapterIndex, only.StartTime, only.EndTime, only.FileSizeBytes)
            .Should().Be(("ino-1", "Test Book", 0, 0.0, 321.0, 4_321L));
    }

    [Fact]
    public async Task BuildTrackMappings_SingleFileWithoutChaptersOrTitle_IsCalledTrack1()
    {
        var (user, transfer) = await SeedTransferAsync();
        var media = TestData.CreateAbsMedia(TestData.CreateAbsMetadata() with { Title = null },
            audioFiles: Files((0, "ino-1", 60, 1_000)), chapters: []);

        await _sut.BuildTrackMappingsAsync(user, TestData.CreateAbsLibraryItem(media: media), transfer, CancellationToken.None);

        (await StoredMappingsAsync(transfer.Id)).Single().ChapterTitle.Should().Be("Track 1");
    }

    [Fact]
    public async Task BuildTrackMappings_SingleFileWithChapters_DownloadsOnceAndExtractsEachChapter()
    {
        var tempDir = Directory.CreateTempSubdirectory("ays-build-").FullName;
        try
        {
            var sut = CreateSut(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Transfer:TempDirectory"] = Path.Combine(tempDir, "not-yet-created") })
                .Build());
            var (user, transfer) = await SeedTransferAsync();
            var media = TestData.CreateAbsMedia(
                audioFiles: Files((0, "ino-1", 600, 9_000)),
                chapters: [TestData.CreateAbsChapter(0, "One", 0, 250), TestData.CreateAbsChapter(1, "Two", 250, 600)]);
            _absService.Setup(s => s.DownloadAudioFileWithMetadataAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => (new MemoryStream([1, 2, 3, 4]) as Stream, 4L, "audio/mp4"));
            var seenInputs = new List<(string Path, string Hex, double Start, double End)>();
            _chapterExtractor.Setup(c => c.ExtractChapterAsync(
                    It.IsAny<string>(), It.IsAny<double>(), It.IsAny<double>(), "m4a", It.IsAny<IProgress<FfmpegProgress>>(), It.IsAny<CancellationToken>()))
                .Returns((string input, double start, double end, string _, IProgress<FfmpegProgress> _, CancellationToken _) =>
                {
                    seenInputs.Add((input, Convert.ToHexString(File.ReadAllBytes(input)), start, end));
                    return Task.FromResult(_tempChapterFile);
                });

            var (mappings, chapterPaths) = await sut.BuildTrackMappingsAsync(
                TestData.CreateUserConnection(), TestData.CreateAbsLibraryItem("book-9", media), transfer, CancellationToken.None);

            _absService.Verify(s => s.DownloadAudioFileWithMetadataAsync(
                It.IsAny<string>(), It.IsAny<string>(), "book-9", "ino-1", It.IsAny<CancellationToken>()), Times.Once);
            seenInputs.Select(s => (s.Hex, s.Start, s.End)).Should().Equal(
                ("01020304", 0.0, 250.0),
                ("01020304", 250.0, 600.0));
            seenInputs.Select(s => s.Path).Distinct().Should().ContainSingle()
                .Which.Should().StartWith(Path.Combine(tempDir, "not-yet-created", $"{transfer.Id}_"))
                .And.EndWith("_input.mp3");
            chapterPaths.Should().Equal(new Dictionary<int, string> { [0] = _tempChapterFile, [1] = _tempChapterFile });
            (await StoredMappingsAsync(transfer.Id))
                .Select(m => (m.AbsFileIno, m.ChapterTitle, m.ChapterIndex, m.StartTime, m.EndTime, m.FileSizeBytes))
                .Should().Equal(
                    ("ino-1:ch0", "One", 0, 0.0, 250.0, 100L),
                    ("ino-1:ch1", "Two", 1, 250.0, 600.0, 100L));
            mappings.Should().HaveCount(2);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    // --- UploadTracksAsync

    private static TrackMapping Mapping(Guid transferId, string ino, int index) =>
        TestData.CreateTrackMapping(transferId, ino, $"Chapter {index + 1}", index);

    /// <summary>Runs progress callbacks inline so a test can read their effect straight after each report.</summary>
    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                d(state);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    [Fact]
    public async Task UploadTracks_ReportsOverallProgressAndTheUploadOrTranscodeStep()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mappings = new List<TrackMapping> { Mapping(transfer.Id, "ino-a", 0), Mapping(transfer.Id, "ino-b", 1) };
        _db.TrackMappings.AddRange(mappings);
        await _db.SaveChangesAsync();
        var updates = CaptureNotifications();
        var seenProgress = new List<int>();
        var reports = new Queue<int>([30, 60, 50, 100]);   // track 1 at 30% then 60%; track 2 at 50% then 100%
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Stream _, long _, string _, IProgress<int>? progress, YotoTranscodeWait _, CancellationToken _) =>
            {
                for (var n = 0; n < 2; n++)
                {
                    progress!.Report(reports.Dequeue());
                    seenProgress.Add(transfer.ProgressPercent);
                }
                return new YotoTranscodeResult("sha-x", null, null, null);
            });
        var original = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        try
        {
            await _sut.UploadTracksAsync("token", mappings, new Dictionary<int, string>(), transfer, CancellationToken.None);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }

        // 20 + trunc((i + p/100) / 2 * 50): track 1 -> 27 (p=30), 35 (p=60); track 2 -> 57 (p=50), 70 (p=100).
        seenProgress.Should().Equal(27, 35, 57, 70);
        updates.Select(u => u.CurrentStep).Should().Equal(
            "Downloading track 1/2 from Audiobookshelf…", "Uploading track 1/2…", "Transcoding track 1/2 on Yoto…",
            "Track 1/2 is on Yoto",
            "Downloading track 2/2 from Audiobookshelf…", "Uploading track 2/2…", "Transcoding track 2/2 on Yoto… 100%",
            "Track 2/2 is on Yoto");
    }

    [Fact]
    public async Task UploadTracks_NeverReportsMoreThan70PercentWhileUploading()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mappings = new List<TrackMapping> { Mapping(transfer.Id, "ino-a", 0) };
        _db.TrackMappings.AddRange(mappings);
        await _db.SaveChangesAsync();
        var seen = -1;
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Stream _, long _, string _, IProgress<int>? progress, YotoTranscodeWait _, CancellationToken _) =>
            {
                progress!.Report(250);   // a runaway value: the cap must hold
                seen = transfer.ProgressPercent;
                return new YotoTranscodeResult("sha-x", null, null, null);
            });
        var original = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        try
        {
            await _sut.UploadTracksAsync("token", mappings, new Dictionary<int, string>(), transfer, CancellationToken.None);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }

        seen.Should().Be(70);
    }

    [Fact]
    public async Task UploadTracks_YotoDisconnectedDuringTheRun_StopsBeforeTheNextTrackWithAClearMessage()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mapping = Mapping(transfer.Id, "ino-1:ch0", 0);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();
        await using (var settings = _dbFixture.NewContext())
        {
            // Disconnected from Settings: another request, another context.
            var stored = await settings.UserConnections.SingleAsync(u => u.Id == user.Id);
            await Services.YotoTokens.DisconnectAsync(settings, stored, CancellationToken.None);
        }

        var act = () => _sut.UploadTracksAsync(
            "token", [mapping], new Dictionary<int, string> { [0] = _tempChapterFile }, transfer, CancellationToken.None);

        await act.Should().ThrowAsync<Services.YotoNotConnectedException>()
            .WithMessage("Yoto is not connected. Connect Yoto in Settings, then try again.");
        _yotoService.Verify(s => s.UploadAndTranscodeAsync(
            It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
            It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UploadTracks_ExtractedChapter_IsUploadedFromItsFileAsMp4AndTheStreamIsClosed()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mapping = Mapping(transfer.Id, "ino-1:ch0", 0);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();
        (long Length, string Type, Stream Stream)? sent = null;
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Stream stream, long length, string type, IProgress<int>? _, YotoTranscodeWait _, CancellationToken _) =>
            {
                sent = (length, type, stream);
                return new YotoTranscodeResult("sha-chapter", null, null, null);
            });

        await _sut.UploadTracksAsync("token", [mapping], new Dictionary<int, string> { [0] = _tempChapterFile }, transfer, CancellationToken.None);

        (sent!.Value.Length, sent.Value.Type).Should().Be((100L, "audio/mp4"));
        sent.Value.Stream.CanRead.Should().BeFalse("the stream is disposed once the upload returns");
        _absService.Verify(s => s.DownloadAudioFileWithMetadataAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UploadTracks_WholeFileTrack_IsDownloadedFirstAndUploadedAsTheContentTypeAudiobookshelfServed_SavingTheShaAndUrl()
    {
        // Yoto's transcoder is told what the bytes are, not shown them — declaring an ogg/opus file as
        // mp3 (as the code used to, unconditionally) made Yoto decode it wrong and play ~1s per track.
        var (user, transfer) = await SeedTransferAsync();
        var mapping = Mapping(transfer.Id, "ino-9", 0);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();
        _absService.Setup(s => s.DownloadAudioFileWithMetadataAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => (new MemoryStream(new byte[250]) as Stream, 250L, "audio/ogg"));
        (long Length, string Type)? sent = null;
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Stream _, long length, string type, IProgress<int>? _, YotoTranscodeWait _, CancellationToken _) =>
            {
                sent = (length, type);
                return new YotoTranscodeResult("sha-whole", null, null, null);
            });

        try
        {
            await _sut.UploadTracksAsync("token", [mapping], new Dictionary<int, string>(), transfer, CancellationToken.None);
        }
        finally
        {
            File.Delete(Path.Combine(Path.GetTempPath(), $"{transfer.Id}_track0.tmp"));
        }

        sent.Should().Be((250L, "audio/ogg"));
        _absService.Verify(s => s.DownloadAudioFileWithMetadataAsync(
            user.AudiobookshelfUrl, user.AudiobookshelfToken!, transfer.AbsLibraryItemId, "ino-9", It.IsAny<CancellationToken>()), Times.Once);
        var stored = (await StoredMappingsAsync(transfer.Id)).Single();
        (stored.YotoTranscodedSha256, stored.YotoTrackUrl).Should().Be(("sha-whole", "yoto:#sha-whole"));
    }

    [Fact]
    public async Task UploadTracks_FreshUpload_StoresWhatYotoActuallyTranscodedTo()
    {
        var (_, transfer) = await SeedTransferAsync();
        var mapping = Mapping(transfer.Id, "ino-fresh", 0);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();
        _yotoService.Setup(s => s.UploadAndTranscodeAsync(
                It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new YotoTranscodeResult("sha-fresh", "opus", 1970.4, 16_898_819));

        try
        {
            await _sut.UploadTracksAsync("token", [mapping], new Dictionary<int, string>(), transfer, CancellationToken.None);
        }
        finally
        {
            File.Delete(Path.Combine(Path.GetTempPath(), $"{transfer.Id}_track0.tmp"));
        }

        var stored = (await StoredMappingsAsync(transfer.Id)).Single();
        (stored.TranscodedFormat, stored.TranscodedDuration, stored.TranscodedFileSize)
            .Should().Be(("opus", 1970.4, 16_898_819L));
    }

    [Fact]
    public async Task UploadTracks_ReusedTrack_CopiesTheRealFormatFromTheExistingUpload()
    {
        // Not just the SHA: a reused track must also carry what Yoto really transcoded the audio to,
        // or the card falls back to "aac" and breaks playback exactly as a fresh upload would.
        var user = await SeedUserAsync();
        var earlierTransfer = TestData.CreateCardTransfer(user.Id);
        _db.CardTransfers.Add(earlierTransfer);
        var earlierMapping = Mapping(earlierTransfer.Id, "ino-shared", 0);
        earlierMapping.YotoTranscodedSha256 = "sha-shared";
        earlierMapping.YotoTrackUrl = "yoto:#sha-shared";
        earlierMapping.TranscodedFormat = "opus";
        earlierMapping.TranscodedDuration = 1970.4;
        earlierMapping.TranscodedFileSize = 16_898_819;
        _db.TrackMappings.Add(earlierMapping);
        var transfer = TestData.CreateCardTransfer(user.Id);
        _db.CardTransfers.Add(transfer);
        var mapping = Mapping(transfer.Id, "ino-shared", 0);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();
        await _sut.UploadTracksAsync("token", [mapping], new Dictionary<int, string>(), transfer, CancellationToken.None);
        // The reused-track branch sets the mapping's properties but, like the pre-existing SHA/URL
        // reuse it extends, does not save — it relies on TransferBookAsync's later save. Match that.
        await _db.SaveChangesAsync();

        var stored = (await StoredMappingsAsync(transfer.Id)).Single();
        (stored.YotoTranscodedSha256, stored.TranscodedFormat, stored.TranscodedDuration, stored.TranscodedFileSize)
            .Should().Be(("sha-shared", "opus", 1970.4, 16_898_819L));
        _yotoService.Verify(s => s.UploadAndTranscodeAsync(
            It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<long>(), It.IsAny<string>(),
            It.IsAny<IProgress<int>?>(), It.IsAny<YotoTranscodeWait>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // --- GenerateIconsAsync

    [Fact]
    public async Task GenerateIcons_BuildsThePromptFromTheFirstGenreAndTitleAndSavesTheIcon()
    {
        var (user, transfer) = await SeedTransferAsync();
        var metadata = TestData.CreateAbsMetadata("A Long Book Title Indeed", genres: ["Fantasy", "Adventure"]);
        var media = TestData.CreateAbsMedia(metadata);
        var mapping = TestData.CreateTrackMapping(transfer.Id, "ino-1", "An Extremely Long Chapter Name", 0);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();

        var icons = await _sut.GenerateIconsAsync("token", user, media, [mapping], CancellationToken.None);

        _iconService.Verify(s => s.BuildChapterIconPrompt("An Extremely Long Chapter Name", "A Long Book Title Indeed", "Fantasy"), Times.Once);
        _iconService.Verify(s => s.GenerateChapterIconAsync(
            "An Extremely Long Chapter Name", "A Long Book Title Indeed", "Fantasy", It.IsAny<CancellationToken>()), Times.Once);
        _yotoService.Verify(s => s.UploadCustomIconAsync(
            "token", It.IsAny<byte[]>(), "ch0_An Extremely Long Ch.png", It.IsAny<CancellationToken>()), Times.Once);
        await using var fresh = _dbFixture.NewContext();
        var saved = await fresh.GeneratedIcons.SingleAsync();
        (saved.UserConnectionId, saved.ContextTitle, saved.Prompt, saved.Source, saved.TimesUsed)
            .Should().Be((user.Id, "A Long Book Title Indeed - An Extremely Long Chapter Name",
                "prompt: An Extremely Long Chapter Name", IconSource.GeminiGenerated, 1));
        icons.Should().Equal(new Dictionary<int, string> { [0] = $"yoto:#{saved.YotoMediaId}" });
    }

    [Fact]
    public async Task GenerateIcons_ShortChapterTitle_IsUsedWholeInTheFileName()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mapping = TestData.CreateTrackMapping(transfer.Id, "ino-1", "Short", 2);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();

        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), [mapping], CancellationToken.None);

        _yotoService.Verify(s => s.UploadCustomIconAsync(
            "token", It.IsAny<byte[]>(), "ch0_Short.png", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GenerateIcons_BookWithoutGenresOrTitle_UsesNoGenreAndUnknown()
    {
        var (user, transfer) = await SeedTransferAsync();
        var media = TestData.CreateAbsMedia(TestData.CreateAbsMetadata() with { Title = null, Genres = [] });
        var mapping = TestData.CreateTrackMapping(transfer.Id, "ino-1", "Moonlight Walk", 0);
        _db.TrackMappings.Add(mapping);
        await _db.SaveChangesAsync();

        await _sut.GenerateIconsAsync("token", user, media, [mapping], CancellationToken.None);

        _iconService.Verify(s => s.BuildChapterIconPrompt("Moonlight Walk", "Unknown", null), Times.Once);
    }

    // --- GenerateIconsAsync: what an icon costs

    // Yoto media ids are 43 characters; the matcher refuses any other length.
    private static string PublicId(char c) => new(c, 43);

    private async Task<List<TrackMapping>> SeedMappingsAsync(CardTransfer transfer, params string[] chapterTitles)
    {
        var mappings = chapterTitles
            .Select((title, i) => TestData.CreateTrackMapping(transfer.Id, $"ino-{i}", title, i))
            .ToList();
        _db.TrackMappings.AddRange(mappings);
        await _db.SaveChangesAsync();
        return mappings;
    }

    private void PublicLibraryHolds(params YotoPublicIcon[] icons) =>
        _publicIcons.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(icons);

    private void VerifyGeminiCalls(Times chapter, Times book)
    {
        _iconService.Verify(s => s.GenerateChapterIconAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), chapter);
        _iconService.Verify(s => s.GenerateBookIconAsync(
            It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), book);
    }

    [Fact]
    public async Task GenerateIcons_ChaptersThatOnlyNumberTheTrack_ShareOneIconForTheBook()
    {
        var (user, transfer) = await SeedTransferAsync();
        var media = TestData.CreateAbsMedia(TestData.CreateAbsMetadata("Moon Book", genres: ["Fantasy"]));
        var mappings = await SeedMappingsAsync(transfer, "Chapter 1", "Chapter 2", "Disc 1 - 03");

        var icons = await _sut.GenerateIconsAsync("token", user, media, mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Once());
        _iconService.Verify(s => s.GenerateBookIconAsync("Moon Book", "Fantasy", It.IsAny<CancellationToken>()), Times.Once);
        _yotoService.Verify(s => s.UploadCustomIconAsync(
            "token", It.IsAny<byte[]>(), "book_Moon Book.png", It.IsAny<CancellationToken>()), Times.Once);
        await using var fresh = _dbFixture.NewContext();
        var saved = await fresh.GeneratedIcons.SingleAsync();
        (saved.ContextTitle, saved.Prompt, saved.Source, saved.TimesUsed)
            .Should().Be(("Moon Book", "book prompt: Moon Book", IconSource.GeminiGenerated, 3));
        icons.Should().Equal(new Dictionary<int, string>
        {
            [0] = $"yoto:#{saved.YotoMediaId}",
            [1] = $"yoto:#{saved.YotoMediaId}",
            [2] = $"yoto:#{saved.YotoMediaId}",
        });
        mappings.Select(m => m.GeneratedIconId).Should().OnlyContain(id => id == saved.Id);
    }

    [Fact]
    public async Task GenerateIcons_AFortyChapterNumberedBook_MakesOneGeminiCall()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mappings = await SeedMappingsAsync(transfer, Enumerable.Range(1, 40).Select(n => $"Chapter {n}").ToArray());

        var icons = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Once());
        icons.Should().HaveCount(40);
    }

    [Fact]
    public async Task GenerateIcons_TracksNamedAfterTheBookAndANumber_ShareTheBooksIcon()
    {
        var (user, transfer) = await SeedTransferAsync();
        var media = TestData.CreateAbsMedia(TestData.CreateAbsMetadata("The Hobbit", genres: ["Fantasy"]));
        var mappings = await SeedMappingsAsync(
            transfer, "The Hobbit - 01", "01 - The Hobbit", "The Hobbit - Chapter 3", "The Hobbit - Riddles in the Dark");

        await _sut.GenerateIconsAsync("token", user, media, mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Once(), book: Times.Once());
        _iconService.Verify(s => s.GenerateChapterIconAsync(
            "The Hobbit - Riddles in the Dark", "The Hobbit", "Fantasy", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GenerateIcons_AOneTrackBookTitledAfterItself_StoresTheIconAPlaylistLooksFor()
    {
        var (user, transfer) = await SeedTransferAsync();
        var media = TestData.CreateAbsMedia(TestData.CreateAbsMetadata("The Hobbit", genres: ["Fantasy"]));
        var mappings = await SeedMappingsAsync(transfer, "The Hobbit");

        await _sut.GenerateIconsAsync("token", user, media, mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Once());
        await using var fresh = _dbFixture.NewContext();
        (await fresh.GeneratedIcons.SingleAsync()).ContentHash
            .Should().Be(IconLookup.ComputeContentHash("book prompt: The Hobbit"));
    }

    [Fact]
    public async Task GenerateIcons_NamedChaptersKeepTheirOwnIconsBesideTheBooksNumberedOnes()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mappings = await SeedMappingsAsync(transfer, "Chapter 1", "The Dragon's Lair", "The Moon Garden");

        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Exactly(2), book: Times.Once());
        (await _db.GeneratedIcons.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task GenerateIcons_ANumberedBookTransferredAgain_MakesNoGeminiCalls()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mappings = await SeedMappingsAsync(transfer, "Chapter 1", "Chapter 2");
        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);
        _iconService.Invocations.Clear();

        var again = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Never());
        again.Should().HaveCount(2);
        (await _db.GeneratedIcons.SingleAsync()).TimesUsed.Should().Be(4);
    }

    [Fact]
    public async Task GenerateIcons_AGoodPublicLibraryMatch_IsUsedWithoutGeneratingOrUploading()
    {
        var (user, transfer) = await SeedTransferAsync();
        var dragon = new YotoPublicIcon(PublicId('d'), "Dragon", ["fantasy"], "https://icons.example/dragon.png");
        PublicLibraryHolds(new YotoPublicIcon(PublicId('t'), "Tree", [], "https://icons.example/tree.png"), dragon);
        var mappings = await SeedMappingsAsync(transfer, "The Dragon's Lair");

        var icons = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Never());
        _yotoService.Verify(s => s.UploadCustomIconAsync(
            It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        icons.Should().Equal(new Dictionary<int, string> { [0] = $"yoto:#{PublicId('d')}" });
        await using var fresh = _dbFixture.NewContext();
        var saved = await fresh.GeneratedIcons.SingleAsync();
        (saved.Source, saved.PublicIconId, saved.YotoMediaId, saved.YotoIconUrl, saved.TimesUsed, saved.ContentHash)
            .Should().Be((IconSource.YotoPublicLibrary, PublicId('d'), PublicId('d'), "https://icons.example/dragon.png", 1,
                ContentHashOf("prompt: The Dragon's Lair")));
    }

    [Fact]
    public async Task GenerateIcons_APublicMatchIsRememberedLikeAGeneratedIcon()
    {
        var (user, transfer) = await SeedTransferAsync();
        PublicLibraryHolds(new YotoPublicIcon(PublicId('d'), "Dragon", [], "https://icons.example/dragon.png"));
        var mappings = await SeedMappingsAsync(transfer, "The Dragon's Lair");
        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);
        _publicIcons.Invocations.Clear();

        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        _publicIcons.Verify(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Never());
        (await _db.GeneratedIcons.SingleAsync()).TimesUsed.Should().Be(2);
    }

    [Fact]
    public async Task GenerateIcons_AWeakPublicMatch_FallsThroughToGemini()
    {
        var (user, transfer) = await SeedTransferAsync();
        // 1 of the title's 3 keywords: a picture of a day is not a picture of this chapter.
        PublicLibraryHolds(new YotoPublicIcon(PublicId('y'), "Day", [], "https://icons.example/day.png"));
        var mappings = await SeedMappingsAsync(transfer, "Mr Dursley's Bad Day");

        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Once(), book: Times.Never());
        (await _db.GeneratedIcons.SingleAsync()).Source.Should().Be(IconSource.GeminiGenerated);
    }

    [Fact]
    public async Task GenerateIcons_ANumberedBookWithAPublicIconForItsTitle_UsesItForEveryChapter()
    {
        var (user, transfer) = await SeedTransferAsync();
        PublicLibraryHolds(new YotoPublicIcon(PublicId('m'), "Moon", [], "https://icons.example/moon.png"));
        var mappings = await SeedMappingsAsync(transfer, "Chapter 1", "Chapter 2");

        var icons = await _sut.GenerateIconsAsync("token", user,
            TestData.CreateAbsMedia(TestData.CreateAbsMetadata("Moon")), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Never());
        icons.Values.Should().OnlyContain(v => v == $"yoto:#{PublicId('m')}");
        (await _db.GeneratedIcons.SingleAsync()).TimesUsed.Should().Be(2);
    }

    [Fact]
    public async Task GenerateIcons_APublicIconWithABadMediaId_IsNeverUsed()
    {
        var (user, transfer) = await SeedTransferAsync();
        PublicLibraryHolds(new YotoPublicIcon("too-short", "Dragon", [], "https://icons.example/dragon.png"));
        var mappings = await SeedMappingsAsync(transfer, "The Dragon's Lair");

        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Once(), book: Times.Never());
    }

    [Fact]
    public async Task GenerateIcons_ARunThatDiesMidWay_KeepsTheIconsAlreadyMade()
    {
        var (user, transfer) = await SeedTransferAsync();
        var mappings = await SeedMappingsAsync(transfer, "The Dragon's Lair", "The Moon Garden", "The Sea Cave");
        using var cts = new CancellationTokenSource();
        _iconService.Setup(s => s.GenerateChapterIconAsync("The Sea Cave", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback(cts.Cancel)
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        await using var fresh = _dbFixture.NewContext();
        (await fresh.GeneratedIcons.Select(i => i.ContextTitle).ToListAsync())
            .Should().BeEquivalentTo("Test Book - The Dragon's Lair", "Test Book - The Moon Garden");
        (await fresh.TrackMappings.Where(m => m.CardTransferId == transfer.Id && m.GeneratedIconId != null).CountAsync())
            .Should().Be(2);

        // The retry pays only for the chapter that was in flight.
        _iconService.Invocations.Clear();
        _iconService.Setup(s => s.GenerateChapterIconAsync("The Sea Cave", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new byte[] { 1 });
        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);
        _iconService.Verify(s => s.GenerateChapterIconAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GenerateIcons_OverTheDailyLimit_FallsBackToTheNearestPublicIconAndStopsAskingGemini()
    {
        var (user, transfer) = await SeedTransferAsync();
        // Only a tag matches, too weak to take in place of generating but better than nothing now.
        PublicLibraryHolds(new YotoPublicIcon(PublicId('c'), "Castle", ["dragon"], "https://icons.example/castle.png"));
        _iconService.Setup(s => s.GenerateChapterIconAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IconQuotaExceededException("limit"));
        var mappings = await SeedMappingsAsync(transfer, "The Dragon's Lair", "Dragon Fire");

        var icons = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Once(), book: Times.Never());
        icons.Values.Should().OnlyContain(v => v == $"yoto:#{PublicId('c')}");
        await using var fresh = _dbFixture.NewContext();
        var rows = await fresh.GeneratedIcons.ToListAsync();
        rows.Should().HaveCount(2);
        // Stored without a hash, so a later transfer with Gemini available still makes the proper icon.
        rows.Should().OnlyContain(r => r.Source == IconSource.YotoPublicLibrary && r.ContentHash == null);
    }

    [Fact]
    public async Task GenerateIcons_OverTheDailyLimit_AChapterTakesTheBooksOwnIconWhenThereIsNoPublicOne()
    {
        var (user, transfer) = await SeedTransferAsync();
        _iconService.Setup(s => s.GenerateChapterIconAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IconQuotaExceededException("limit"));
        var mappings = await SeedMappingsAsync(transfer, "Chapter 1", "The Dragon's Lair");

        var icons = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        icons.Should().HaveCount(2);
        icons[1].Should().Be(icons[0]);
        var book = await _db.GeneratedIcons.SingleAsync();
        book.TimesUsed.Should().Be(2);
        mappings.Select(m => m.GeneratedIconId).Should().OnlyContain(id => id == book.Id);
    }

    [Fact]
    public async Task GenerateIcons_OverTheDailyLimitWithNothingToFallBackOn_LeavesTheChapterWithoutAnIcon()
    {
        var (user, transfer) = await SeedTransferAsync();
        _iconService.Setup(s => s.GenerateChapterIconAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IconQuotaExceededException("limit"));
        var mappings = await SeedMappingsAsync(transfer, "The Dragon's Lair");

        var icons = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        icons.Should().BeEmpty();
        mappings.Single().GeneratedIconId.Should().BeNull();
    }

    [Fact]
    public async Task GenerateIcons_AfterThreeGeminiFailuresInARow_StopsAskingForTheRestOfTheRun()
    {
        var (user, transfer) = await SeedTransferAsync();
        _iconService.Setup(s => s.GenerateChapterIconAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("429"));
        var mappings = await SeedMappingsAsync(transfer, "Dragon Lair", "Moon Garden", "Sea Cave", "Fire Hill", "Snow Peak");

        await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Exactly(3), book: Times.Never());
    }

    [Fact]
    public async Task GenerateIcons_OneFailedCallInANumberedBook_DoesNotGiveEveryChapterTheLooseMatch()
    {
        var (user, transfer) = await SeedTransferAsync();
        PublicLibraryHolds(new YotoPublicIcon(PublicId('c'), "Castle", ["dragon"], "https://icons.example/castle.png"));
        _iconService.SetupSequence(s => s.GenerateBookIconAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("503"))
            .ReturnsAsync([1]);
        var mappings = await SeedMappingsAsync(transfer, "Chapter 1", "Chapter 2", "Chapter 3");

        var icons = await _sut.GenerateIconsAsync("token", user,
            TestData.CreateAbsMedia(TestData.CreateAbsMetadata("Dragon Rider")), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Never(), book: Times.Exactly(2));
        icons[0].Should().Be($"yoto:#{PublicId('c')}");
        icons[1].Should().NotBe(icons[0]);
        icons[2].Should().Be(icons[1]);
    }

    [Fact]
    public async Task GenerateIcons_ASuccessBetweenFailures_StartsTheCountOver()
    {
        var (user, transfer) = await SeedTransferAsync();
        _iconService.SetupSequence(s => s.GenerateChapterIconAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("429"))
            .ThrowsAsync(new HttpRequestException("429"))
            .ReturnsAsync([1])
            .ThrowsAsync(new HttpRequestException("429"))
            .ThrowsAsync(new HttpRequestException("429"))
            .ReturnsAsync([1]);
        var mappings = await SeedMappingsAsync(transfer, "Dragon Lair", "Moon Garden", "Sea Cave", "Fire Hill", "Snow Peak", "Red Barn");

        var icons = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        VerifyGeminiCalls(chapter: Times.Exactly(6), book: Times.Never());
        icons.Keys.Should().BeEquivalentTo([2, 5]);
    }

    [Fact]
    public async Task GenerateIcons_APublicLibraryThatCannotBeRead_StillGenerates()
    {
        var (user, transfer) = await SeedTransferAsync();
        _publicIcons.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var mappings = await SeedMappingsAsync(transfer, "The Dragon's Lair");

        var icons = await _sut.GenerateIconsAsync("token", user, TestData.CreateAbsMedia(), mappings, CancellationToken.None);

        icons.Should().HaveCount(1);
        VerifyGeminiCalls(chapter: Times.Once(), book: Times.Never());
    }

    private static string ContentHashOf(string prompt) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(prompt)));

    // --- CreateYotoCardAsync

    private async Task<(YotoCardContent Content, YotoCardMetadata Metadata, string? Title, string? ExistingCardId)> BuildCardAsync(
        CardTransfer transfer, AbsBookMetadata metadata, List<TrackMapping> mappings,
        Dictionary<int, string>? icons = null, string? coverUrl = null)
    {
        YotoCardContent? content = null;
        YotoCardMetadata? sentMetadata = null;
        string? title = null;
        string? existing = null;
        _yotoService.Setup(s => s.CreateOrUpdateCardAsync(
                It.IsAny<string>(), It.IsAny<YotoCardContent>(), It.IsAny<YotoCardMetadata>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, YotoCardContent, YotoCardMetadata, string?, string?, CancellationToken>((_, c, m, t, e, _) =>
            {
                content = c;
                sentMetadata = m;
                title = t;
                existing = e;
            })
            .ReturnsAsync("card-x");

        await _sut.CreateYotoCardAsync("token", transfer, metadata, mappings, icons ?? [], coverUrl, CancellationToken.None);

        return (content!, sentMetadata!, title, existing);
    }

    private static TrackMapping CardMapping(int index, string? url = "yoto:#sha") => new()
    {
        AbsFileIno = $"ino-{index}",
        ChapterTitle = $"Chapter {index + 1}",
        ChapterIndex = index,
        StartTime = 10,
        EndTime = 70,
        FileSizeBytes = 5_000,
        YotoTrackUrl = url,
    };

    [Fact]
    public async Task CreateYotoCard_BuildsOneChapterPerTrackWithNumberedKeysAndTheStoredTrackDetails()
    {
        var transfer = TestData.CreateCardTransfer();
        var withTranscodeInfo = CardMapping(1);
        withTranscodeInfo.TranscodedDuration = 55.5;
        withTranscodeInfo.TranscodedFileSize = 4_444;

        var (content, _, _, _) = await BuildCardAsync(
            transfer, TestData.CreateAbsMetadata(), [CardMapping(0, url: null), withTranscodeInfo],
            icons: new Dictionary<int, string> { [1] = "yoto:#icon-1" });

        content.Chapters.Select(c => (c.Key, c.Title, c.Display?.Icon16X16)).Should().Equal(
            ("01", "Chapter 1", null), ("02", "Chapter 2", "yoto:#icon-1"));
        var first = content.Chapters[0].Tracks.Single();
        (first.Key, first.Title, first.TrackUrl, first.Format, first.Type, first.Channels, first.Display)
            .Should().Be(("0101", "Chapter 1", "", "aac", "audio", "stereo", null));
        (first.Duration, first.FileSize).Should().Be((60.0, 5_000L));   // no transcoded values: end - start, source size
        var second = content.Chapters[1].Tracks.Single();
        (second.Key, second.TrackUrl, second.Duration, second.FileSize, second.Display!.Icon16X16)
            .Should().Be(("0201", "yoto:#sha", 55.5, 4_444L, "yoto:#icon-1"));
    }

    [Fact]
    public async Task CreateYotoCard_ATrackTranscodedToSomethingOtherThanAac_DeclaresWhatItReallyIs()
    {
        // A declared Format that doesn't match what Yoto actually made fails on the device after a
        // couple of seconds — measured live: an opus track declared "aac" played ~1s then skipped.
        var transfer = TestData.CreateCardTransfer();
        var opusTrack = CardMapping(0);
        opusTrack.TranscodedFormat = "opus";

        var (content, _, _, _) = await BuildCardAsync(transfer, TestData.CreateAbsMetadata(), [opusTrack]);

        content.Chapters.Single().Tracks.Single().Format.Should().Be("opus");
    }

    [Fact]
    public async Task CreateYotoCard_SetsTheStandardPlaybackConfig()
    {
        var (content, _, _, _) = await BuildCardAsync(
            TestData.CreateCardTransfer(), TestData.CreateAbsMetadata(), [CardMapping(0)]);

        (content.Config, content.PlaybackType, content.Version)
            .Should().Be((new YotoCardConfig(true, true, true), "linear", "1"));
    }

    [Fact]
    public async Task CreateYotoCard_InteractiveTransfer_UsesInteractivePlayback()
    {
        var transfer = TestData.CreateCardTransfer();
        transfer.PlaybackType = PlaybackType.Interactive;

        var (content, _, _, _) = await BuildCardAsync(transfer, TestData.CreateAbsMetadata(), [CardMapping(0)]);

        content.PlaybackType.Should().Be("interactive");
    }

    [Fact]
    public async Task CreateYotoCard_UsesTheItemMetadataForTheCardDetails()
    {
        var transfer = TestData.CreateCardTransfer();
        transfer.Category = YotoCategory.Music;
        transfer.OverrideMinAge = 4;   // override wins; max keeps the suggestion (10)
        var metadata = TestData.CreateAbsMetadata("Real Title", genres: ["Fantasy"], description: "About it") with
        {
            Language = "de",
            Narrators = ["First Reader", "Second Reader"],
        };

        var (_, sent, title, _) = await BuildCardAsync(transfer, metadata, [CardMapping(0)], coverUrl: "https://cover");

        title.Should().Be("Real Title");
        (sent.Author, sent.Category, sent.Description, sent.MinAge, sent.MaxAge, sent.ReadBy)
            .Should().Be(("Test Author", "music", "About it", 4, 10, "First Reader"));
        sent.Genre.Should().Equal("Fantasy");
        sent.Languages.Should().Equal("de");
        sent.Cover.Should().Be(new YotoCover("https://cover"));
    }

    [Fact]
    public async Task CreateYotoCard_ItemWithoutTitleAuthorNarratorLanguageOrCover_FallsBackOrOmits()
    {
        var transfer = TestData.CreateCardTransfer(title: "Stored Title");
        var metadata = TestData.CreateAbsMetadata() with
        {
            Title = null,
            Authors = [],
            Narrators = [],
            Description = null,
            Subtitle = null,
            Language = null,
        };

        var (_, sent, title, _) = await BuildCardAsync(transfer, metadata, [CardMapping(0)]);

        title.Should().Be("Stored Title");
        (sent.Author, sent.ReadBy, sent.Languages, sent.Cover).Should().Be((null, null, null, null));
        sent.Description.Should().Be("Stored Title");   // description -> subtitle -> title
    }

    [Fact]
    public async Task CreateYotoCard_DescriptionFallsBackToTheSubtitleBeforeTheTitle()
    {
        var metadata = TestData.CreateAbsMetadata() with { Description = null, Subtitle = "The Subtitle" };

        var (_, sent, _, _) = await BuildCardAsync(TestData.CreateCardTransfer(), metadata, [CardMapping(0)]);

        sent.Description.Should().Be("The Subtitle");
    }

    [Fact]
    public async Task CreateYotoCard_TransferAlreadyHoldingACard_UpdatesThatCard()
    {
        var transfer = TestData.CreateCardTransfer();
        transfer.YotoCardId = "own-card";
        var earlier = TestData.CreateCardTransfer(transfer.UserConnectionId);
        earlier.YotoCardId = "earlier-card";
        _db.CardTransfers.AddRange(transfer, earlier);
        await _db.SaveChangesAsync();

        var (_, _, _, existing) = await BuildCardAsync(transfer, TestData.CreateAbsMetadata(), [CardMapping(0)]);

        existing.Should().Be("own-card");
    }

    [Fact]
    public async Task CreateYotoCard_NewTransferOfAnItemAlreadyOnACard_UpdatesTheNewestOtherCardForThatItem()
    {
        var owner = await SeedUserAsync();
        CardTransfer Make(string item, string? card, int daysAgo)
        {
            var t = TestData.CreateCardTransfer(owner.Id, item);
            t.YotoCardId = card;
            t.CreatedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo);
            return t;
        }
        var current = Make("item-123", null, 0);
        _db.CardTransfers.AddRange(
            current,
            Make("item-123", "oldest-card", 9),
            Make("item-123", "newest-card", 3),
            Make("item-123", null, 1),          // newer, but never produced a card
            Make("other-item", "other-card", 0));
        await _db.SaveChangesAsync();

        var (_, _, _, existing) = await BuildCardAsync(current, TestData.CreateAbsMetadata(), [CardMapping(0)]);

        existing.Should().Be("newest-card");
    }

    [Fact]
    public async Task CreateYotoCard_ItemNeverOnACard_CreatesANewOne()
    {
        var (_, transfer) = await SeedTransferAsync();

        var (_, _, _, existing) = await BuildCardAsync(transfer, TestData.CreateAbsMetadata(), [CardMapping(0)]);

        existing.Should().BeNull();
    }

    // --- Yoto language codes

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("en", "en")]
    [InlineData(" EN-GB ", "en-gb")]
    [InlineData("en-us", "en-us")]
    [InlineData("fr", "fr")]
    [InlineData("FR-FR", "fr-fr")]
    [InlineData("es", "es")]
    [InlineData("es-es", "es-es")]
    [InlineData("es-419", "es-419")]
    [InlineData("de", "de")]
    [InlineData("it", "it")]
    [InlineData("zh", "zh_Hans")]
    [InlineData("zh-hans", "zh_Hans")]
    [InlineData("ZH_HANS", "zh_Hans")]
    [InlineData("eng", "en")]                  // starts with "en"
    [InlineData("middle english", "en")]       // contains "english" only
    [InlineData("fra", "fr")]
    [InlineData("canadian french", "fr")]
    [InlineData("esp", "es")]
    [InlineData("spa", "es")]
    [InlineData("castilian spanish", "es")]
    [InlineData("deutsch", "de")]
    [InlineData("ger", "de")]
    [InlineData("old german", "de")]
    [InlineData("ita", "it")]
    [InlineData("modern italian", "it")]
    [InlineData("zho", "zh_Hans")]
    [InlineData("mandarin chinese", "zh_Hans")]
    [InlineData("klingon", null)]
    [InlineData("jpn", null)]
    public async Task CreateYotoCard_MapsTheBookLanguageToAYotoAcceptedCode(string? language, string? expected)
    {
        var metadata = TestData.CreateAbsMetadata() with { Language = language };

        var (_, sent, _, _) = await BuildCardAsync(TestData.CreateCardTransfer(), metadata, [CardMapping(0)]);

        if (expected is null)
            sent.Languages.Should().BeNull();
        else
            sent.Languages.Should().Equal(expected);
    }
}
