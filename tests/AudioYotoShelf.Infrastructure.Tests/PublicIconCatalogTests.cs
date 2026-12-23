using System.Text.Json;
using AudioYotoShelf.Core.DTOs.Yoto;
using AudioYotoShelf.Core.Interfaces;
using AudioYotoShelf.Infrastructure.Caching;
using AudioYotoShelf.Infrastructure.Services.IconGeneration;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace AudioYotoShelf.Infrastructure.Tests;

public class PublicIconCatalogTests
{
    private static readonly YotoPublicIcon[] Library =
    [
        new("m1", "Star", ["shape"], "https://i.example/1.png"),
        new("m2", "Moon", ["night"], "https://i.example/2.png"),
    ];

    private readonly Mock<IYotoService> _yoto = new();
    private readonly IDistributedCache _cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
    private readonly PublicIconCatalog _sut;

    public PublicIconCatalogTests() =>
        _sut = new PublicIconCatalog(_yoto.Object, _cache, Mock.Of<ILogger<PublicIconCatalog>>());

    [Fact]
    public async Task Get_OnAMiss_FetchesTheLibraryAndStoresItForTheNextCaller()
    {
        _yoto.Setup(y => y.GetPublicIconsAsync("token", It.IsAny<CancellationToken>())).ReturnsAsync(Library);

        var first = await _sut.GetAsync("token");
        var second = await _sut.GetAsync("token");

        first.Should().BeEquivalentTo(Library);
        second.Should().BeEquivalentTo(Library);
        _yoto.Verify(y => y.GetPublicIconsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Get_StoresTheListUnderTheKeyTheGeminiSearchReads()
    {
        _yoto.Setup(y => y.GetPublicIconsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(Library);

        await _sut.GetAsync("token");

        var stored = await _cache.GetStringAsync(CacheKeys.YotoPublicIcons);
        JsonSerializer.Deserialize<YotoPublicIcon[]>(stored!).Should().BeEquivalentTo(Library);
    }

    [Fact]
    public async Task Get_AnEmptyLibrary_IsNotStoredSoTheNextCallerTriesAgain()
    {
        _yoto.Setup(y => y.GetPublicIconsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        (await _sut.GetAsync("token")).Should().BeEmpty();
        await _sut.GetAsync("token");

        _yoto.Verify(y => y.GetPublicIconsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Get_AFailedFetch_GivesNoIconsInsteadOfThrowing()
    {
        _yoto.Setup(y => y.GetPublicIconsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("404"));

        (await _sut.GetAsync("token")).Should().BeEmpty();
    }

    [Fact]
    public async Task Get_ACancelledRun_StillCancels()
    {
        using var cts = new CancellationTokenSource();
        _yoto.Setup(y => y.GetPublicIconsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });

        var act = () => _sut.GetAsync("token", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
