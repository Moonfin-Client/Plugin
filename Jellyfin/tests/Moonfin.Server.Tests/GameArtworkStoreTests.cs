using System.Diagnostics;
using System.Net;
using System.Text;
using System.Net.Http;
using Microsoft.Extensions.Logging;
using Moonfin.Games;
using Moonfin.Server.Services;
using Xunit;

namespace Moonfin.Server.Tests;

// ---- GameArtworkStore's download path: size cap, temp-file isolation, in-flight lifetime -------
//
// These drive the store directly (rather than through GameThumbService) so the byte cap can be
// dialed down to a few hundred bytes via the constructor's test seam, and so a single candidate
// name is probed per lookup: no RdbService config is supplied, so ResolveArtworkNameAsync
// short-circuits to null and the only candidate is the ROM's own file name.
public class GameArtworkStoreTests : IDisposable
{
    private const string Platform = "Sega - Master System - Mark III";
    private const string RomFileName = "Great Golf.sms";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"moonfin-artwork-store-tests-{Guid.NewGuid():N}");

    private const string RommCoverUrl = "http://romm.test:8080/assets/romm/resources/roms/9/11/cover/big.png?ts=1";

    [Fact]
    public async Task ARommCoverIsUsedBeforeAnyLibretroName()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(RommCoverUrl, HttpStatusCode.OK, new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        var store = CreateStore(handler);

        var result = await LookupRommAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(new[] { RommCoverUrl }, handler.Requested);
    }

    [Fact]
    public async Task AMissingRommCoverFallsBackToLibretro()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(RommCoverUrl, HttpStatusCode.NotFound, new ByteArrayContent(Array.Empty<byte>()));
        handler.SetResponse(ThumbUrl(RomFileName), HttpStatusCode.OK, new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        var store = CreateStore(handler);

        var result = await LookupRommAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(new[] { RommCoverUrl, ThumbUrl(RomFileName) }, handler.Requested);
    }

    [Fact]
    public async Task ARommOutageIsRetriedRatherThanRecordedMissing()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(RommCoverUrl, HttpStatusCode.ServiceUnavailable, new ByteArrayContent(Array.Empty<byte>()));
        handler.SetResponse(ThumbUrl(RomFileName), HttpStatusCode.NotFound, new ByteArrayContent(Array.Empty<byte>()));
        var store = CreateStore(handler);

        var result = await LookupRommAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.TransientFailure, result.Outcome);
    }

    // A RomM game passes its served file name where a folder game passes a path, since nothing
    // of it is on this server's disk.
    private Task<GameArtworkLookupResult> LookupRommAsync(GameArtworkStore store) =>
        store.LookupThumbAsync(
            core: "segaMS",
            coreWasDefaulted: false,
            systemName: "sms",
            romPath: RomFileName,
            title: null,
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None,
            remoteUrl: RommCoverUrl);

    [Fact]
    public async Task Download_RejectsABodyWhoseDeclaredLengthExceedsTheCap()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), HttpStatusCode.OK, new ByteArrayContent(new byte[4096]));
        var store = CreateStore(handler, maxArtworkBytes: 1024);

        var result = await LookupAsync(store);

        // Transient, not Missing: an oversized body means a broken or hostile origin, not "this
        // game has no art" -- a Missing would be negatively cached by the client forever.
        Assert.Equal(GameArtworkLookupOutcome.TransientFailure, result.Outcome);
        Assert.Null(result.Path);
        AssertNothingCached();
    }

    [Fact]
    public async Task Download_RejectsABodyThatExceedsTheCapWithNoDeclaredLength()
    {
        // Content-Length can be absent or simply lie, so the cap has to be enforced against the
        // bytes actually delivered. StreamContent over a non-seekable stream declares no length.
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(
            ThumbUrl(RomFileName),
            HttpStatusCode.OK,
            new StreamContent(new UnseekableStream(new byte[4096])));
        var store = CreateStore(handler, maxArtworkBytes: 1024);

        var result = await LookupAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.TransientFailure, result.Outcome);
        AssertNothingCached();
    }

    [Fact]
    public async Task Download_WritesToAUniquePerAttemptTempPath()
    {
        // Observed mid-transfer: whatever partial file is on disk while the body is still
        // streaming must not be the shared "<localPath>.tmp" that a concurrent attempt at the same
        // artwork would also open.
        string[] tempFilesDuringTransfer = Array.Empty<string>();
        var body = new UnseekableStream(
            new byte[64],
            afterFirstRead: () => tempFilesDuringTransfer = Directory.GetFiles(_root, "*.tmp"));
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), HttpStatusCode.OK, new StreamContent(body));
        var store = CreateStore(handler);

        var result = await LookupAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        var temp = Assert.Single(tempFilesDuringTransfer);
        Assert.NotEqual(result.Path + ".tmp", temp);
        Assert.Matches(@"\.[0-9a-f]{32}\.tmp$", temp);
        Assert.StartsWith(result.Path + ".", temp, StringComparison.Ordinal);

        // The promotion is atomic and leaves nothing behind.
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        Assert.True(File.Exists(result.Path));
    }

    [Fact]
    public async Task Download_IsNotRestartedWhileTheFirstAttemptIsStillRunning()
    {
        // The awaiter giving up (here by cancellation; in production by the 3s overall budget) must
        // not evict the in-flight entry, or the retry starts a second concurrent download of the
        // same URL -- two writers racing to promote the same cache file.
        var gate = new SemaphoreSlim(0);
        var body = new UnseekableStream(new byte[64], blockAfterFirstReadOn: gate);
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), HttpStatusCode.OK, new StreamContent(body));
        var store = CreateStore(handler);

        using var abandoned = new CancellationTokenSource();
        var first = LookupAsync(store, abandoned.Token);
        await WaitUntil(() => handler.RequestCount == 1, TimeSpan.FromSeconds(5));

        abandoned.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        // Download still running (the body is parked on the gate), so the retry must attach to it.
        Assert.Empty(Directory.GetFiles(_root, "*.png"));
        var second = LookupAsync(store);
        await Task.Delay(100);
        Assert.Equal(1, handler.RequestCount);

        gate.Release();
        var result = await second;
        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Lookup_ColdFbneoIndexWithRawShortnameMissIsRetryable()
    {
        const string fbneoPlatform = "FBNeo - Arcade Games";
        const string shortName = "gauntlet2p";
        var romPath = Path.Combine(_root, shortName + ".zip");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(romPath, [2, 3, 5, 7]);

        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(fbneoPlatform, shortName), HttpStatusCode.NotFound, new ByteArrayContent([]));
        var rdb = new RdbService(new ThrowingHttpClientFactory(), new NoOpLogger<RdbService>(), _root)
        {
            // No local RDB: the resolver starts acquisition and reports IndexPending. The raw
            // shortname really is absent upstream, but that cannot become a durable catalog miss.
            ConfigOverrideForTests = new global::Moonfin.Server.PluginConfiguration
            {
                GamesMetadataDbUrlBase = string.Empty,
            },
        };
        var store = new GameArtworkStore(
            new FakeHttpClientFactory(handler),
            new NoOpLogger<GameArtworkStore>(),
            rdb,
            _root);

        var result = await store.LookupThumbAsync(
            core: "arcade",
            coreWasDefaulted: false,
            systemName: "Arcade",
            romPath: romPath,
            title: shortName,
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None);

        Assert.Equal(GameArtworkLookupOutcome.MetadataPending, result.Outcome);
        Assert.Equal(1, handler.RequestCount);
    }

    // ---- Game Boy Color: one gb core plays both, but their art sits in separate libretro sets --

    [Theory]
    [InlineData("GBC", "Nintendo - Game Boy Color")]
    [InlineData("Nintendo - Game Boy Color", "Nintendo - Game Boy Color")]
    [InlineData("Game Boy", "Nintendo - Game Boy")]
    public void CandidatePlatforms_FollowTheSystemFolderForGameBoyColor(string systemName, string expectedPrimary)
    {
        var candidates = GameArtworkStore.CandidatePlatformsFor("gb", coreWasDefaulted: false, systemName);

        Assert.Equal(expectedPrimary, candidates[0]);
        Assert.Contains("Nintendo - Game Boy", candidates);
        Assert.Contains("Nintendo - Game Boy Color", candidates);
    }

    [Fact]
    public async Task Lookup_GbcFolder_ProbesTheGameBoyColorSetForTheFilename()
    {
        const string gbcPlatform = "Nintendo - Game Boy Color";
        const string romFileName = "Road Champs - BXS Stunt Biking (USA, Europe).gbc";
        var handler = new FakeHttpMessageHandler();
        // The handler throws on any unregistered URL, so probing the Game Boy set fails here.
        handler.SetResponse(
            ThumbUrl(gbcPlatform, Path.GetFileNameWithoutExtension(romFileName)),
            HttpStatusCode.OK,
            new ByteArrayContent(new byte[64]));
        var store = CreateStore(handler);
        File.WriteAllBytes(Path.Combine(_root, romFileName), [1, 2, 3, 4]);

        var result = await store.LookupThumbAsync(
            core: "gb",
            coreWasDefaulted: false,
            systemName: "GBC",
            romPath: Path.Combine(_root, romFileName),
            title: null,
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Lookup_GameBoyCartInAGbcFolder_StillFindsItsArtInTheGameBoySet()
    {
        const string romFileName = "Kirby's Dream Land (USA, Europe).gb";
        var thumbName = Path.GetFileNameWithoutExtension(romFileName);
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl("Nintendo - Game Boy Color", thumbName), HttpStatusCode.NotFound, new ByteArrayContent([]));
        handler.SetResponse(ThumbUrl("Nintendo - Game Boy", thumbName), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));
        var store = CreateStore(handler);
        File.WriteAllBytes(Path.Combine(_root, romFileName), [1, 2, 3, 4]);

        var result = await store.LookupThumbAsync(
            core: "gb",
            coreWasDefaulted: false,
            systemName: "GBC",
            romPath: Path.Combine(_root, romFileName),
            title: null,
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(
            new[] { ThumbUrl("Nintendo - Game Boy Color", thumbName), ThumbUrl("Nintendo - Game Boy", thumbName) },
            handler.Requested);
    }

    // ---- Candidate budget: the fallbacks must survive a maximum-sized RDB match ---------------
    //
    // MatchWithSiblings returns the primary plus up to MaxSiblingArtworkNamesPerRequest siblings,
    // so a densely cataloged title gives 7 asserted names before the 2 fallbacks. A Game Boy game
    // also tries its filename in the other Game Boy set, which makes 10, the whole budget. Lowering
    // the budget or adding a candidate ahead of the fallbacks starves them and records a terminal
    // Missing for artwork that exists.
    [Fact]
    public async Task Lookup_MaximumSiblingSet_StillProbesTheFilenameAndTitleFallbacks()
    {
        // The ROM is identified by CRC, so neither its file name nor its title collides with any
        // RDB name: 7 asserted names + 2 distinct fallbacks is 9 candidates.
        var romBytes = new byte[] { 4, 8, 15, 16, 23, 42 };
        var records = MaximumSiblingRecords(romBytes);

        var handler = new FakeHttpMessageHandler();

        // Every asserted name and the filename fallback 404. The handler throws on any unregistered
        // URL, so a candidate pass inserted ahead of the fallbacks fails loudly here.
        foreach (var (name, _) in records)
        {
            handler.SetResponse(ThumbUrl(Platform, name), HttpStatusCode.NotFound, new ByteArrayContent([]));
        }

        handler.SetResponse(ThumbUrl(Platform, "Unmatched Dump 01"), HttpStatusCode.NotFound, new ByteArrayContent([]));
        handler.SetResponse(ThumbUrl(Platform, "Unmatched Dump Title"), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));

        var store = CreateRdbBackedStore(handler, records, romFileName: "Unmatched Dump 01.sms", romBytes: romBytes);

        var result = await store.LookupThumbAsync(
            core: "segaMS",
            coreWasDefaulted: false,
            systemName: "Sega Master System",
            romPath: Path.Combine(_root, "Unmatched Dump 01.sms"),
            title: "Unmatched Dump Title",
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None);

        // The title fallback is the 9th and last candidate: it must still be probed.
        Assert.Equal(9, handler.RequestCount);
        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
    }

    [Fact]
    public async Task Lookup_MaximumSiblingSetForGameBoy_StillProbesTheOtherGameBoySet()
    {
        const string gbPlatform = "Nintendo - Game Boy";
        var romBytes = new byte[] { 4, 8, 15, 16, 23, 42 };
        var records = MaximumSiblingRecords(romBytes);

        var handler = new FakeHttpMessageHandler();
        foreach (var (name, _) in records)
        {
            handler.SetResponse(ThumbUrl(gbPlatform, name), HttpStatusCode.NotFound, new ByteArrayContent([]));
        }

        handler.SetResponse(ThumbUrl(gbPlatform, "Unmatched Dump 01"), HttpStatusCode.NotFound, new ByteArrayContent([]));
        handler.SetResponse(ThumbUrl(gbPlatform, "Unmatched Dump Title"), HttpStatusCode.NotFound, new ByteArrayContent([]));
        handler.SetResponse(ThumbUrl("Nintendo - Game Boy Color", "Unmatched Dump 01"), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));

        var store = CreateRdbBackedStore(handler, records, romFileName: "Unmatched Dump 01.gb", romBytes: romBytes, platform: gbPlatform);

        var result = await store.LookupThumbAsync(
            core: "gb",
            coreWasDefaulted: false,
            systemName: "Game Boy",
            romPath: Path.Combine(_root, "Unmatched Dump 01.gb"),
            title: "Unmatched Dump Title",
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None);

        Assert.Equal(10, handler.RequestCount);
        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
    }

    // The CRC-matched primary plus ten same-title siblings, more than the lookup keeps.
    private static List<(string Name, uint Crc)> MaximumSiblingRecords(byte[] romBytes)
    {
        var records = new List<(string Name, uint Crc)> { ("Maze Craze (USA)", Crc32(romBytes)) };
        var siblingRegions = new[] { "USA, Europe", "Europe", "Japan", "World", "Brazil", "Korea", "Italy", "Taiwan", "France", "Germany" };
        for (var i = 0; i < siblingRegions.Length; i++)
        {
            records.Add(($"Maze Craze ({siblingRegions[i]})", (uint)(0x22222222u + i)));
        }

        return records;
    }

    // ---- GitHub symlinks: raw.githubusercontent.com answers one with its target's name -------

    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private static Func<HttpResponseMessage> Link(string target) =>
        () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(target)) };

    private static Func<HttpResponseMessage> Png() =>
        () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PngBytes) };

    private static Func<HttpResponseMessage> Status(HttpStatusCode status) =>
        () => new HttpResponseMessage(status) { Content = new ByteArrayContent([]) };

    [Fact]
    public async Task Symlink_IsFollowedAndTheTargetIsCachedUnderTheRequestedName()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), Link("Great Golf (Japan).png"));
        handler.SetResponse(ThumbUrl(Platform, "Great Golf (Japan)"), Png());
        var store = CreateStore(handler);

        var result = await LookupAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(PngBytes, File.ReadAllBytes(result.Path!));
        Assert.Equal(new[] { ThumbUrl(RomFileName), ThumbUrl(Platform, "Great Golf (Japan)") }, handler.Requested);
        Assert.Single(Directory.GetFiles(_root, "*.png"));

        var again = await LookupAsync(store);
        Assert.Equal(result.Path, again.Path);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task Symlink_ChainsAreFollowedAndOddCharactersAreEscaped()
    {
        const string second = "Asuka 120% Excellent #1 (Japan, Asia).png";
        const string third = "Ghouls'n Ghosts (World) (En,Ja) (Rev A) [b] & more....png";
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), Link(second));
        handler.SetResponse(ThumbUrl(Platform, second[..^4]), Link(third));
        handler.SetResponse(ThumbUrl(Platform, third[..^4]), Png());
        var store = CreateStore(handler);

        var result = await LookupAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(PngBytes, File.ReadAllBytes(result.Path!));
        Assert.Equal(3, handler.RequestCount);
        Assert.Contains("120%25", handler.Requested[1]);
        Assert.Contains("%23", handler.Requested[1]);
    }

    [Fact]
    public async Task Symlink_LoopStopsAfterFourHopsAsAMissAndIsNotRetriedRightAway()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), Link("Loop B.png"));
        handler.SetResponse(ThumbUrl(Platform, "Loop B"), Link("Great Golf.png"));
        var store = CreateStore(handler);

        var result = await LookupAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Missing, result.Outcome);
        Assert.Equal(5, handler.RequestCount);
        AssertNothingCached();

        await LookupAsync(store);
        Assert.Equal(5, handler.RequestCount);
    }

    [Fact]
    public async Task Symlink_ThatDanglesIsAMiss()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), Link("Deleted (USA).png"));
        handler.SetResponse(ThumbUrl(Platform, "Deleted (USA)"), Status(HttpStatusCode.NotFound));
        var store = CreateStore(handler);

        Assert.Equal(GameArtworkLookupOutcome.Missing, (await LookupAsync(store)).Outcome);
        AssertNothingCached();
        await LookupAsync(store);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task Symlink_WhoseTargetFailsIsRetriedNotMissing()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), Link("Busy (USA).png"));
        handler.SetResponse(ThumbUrl(Platform, "Busy (USA)"), Status(HttpStatusCode.ServiceUnavailable));
        var store = CreateStore(handler);

        Assert.Equal(GameArtworkLookupOutcome.TransientFailure, (await LookupAsync(store)).Outcome);
        AssertNothingCached();
        await LookupAsync(store);
        Assert.Equal(4, handler.RequestCount);
    }

    [Fact]
    public async Task Symlink_WithAPathInItIsNeverFollowed()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), Link("../Named_Snaps/Great Golf.png"));
        var store = CreateStore(handler);

        await LookupAsync(store);

        Assert.Equal(new[] { ThumbUrl(RomFileName) }, handler.Requested);
    }

    [Fact]
    public async Task Symlink_FromRommIsNotFollowed()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(RommCoverUrl, Link("Other Cover.png"));
        var store = CreateStore(handler);

        var result = await LookupRommAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(new[] { RommCoverUrl }, handler.Requested);
    }

    [Theory]
    [InlineData("Super Mario World (USA).png", true)]
    [InlineData("Pokémon - Blue Version (USA, Europe) (SGB Enhanced).png", true)]
    [InlineData("Shin Megami Tensei if... (Japan).png", true)]
    [InlineData("Upper.PNG", true)]
    [InlineData("x.png", true)]
    [InlineData(".png", false)]
    [InlineData("", false)]
    [InlineData("Trailing newline.png\n", false)]
    [InlineData("../up.png", false)]
    [InlineData("a\\b.png", false)]
    [InlineData("Not an image.jpg", false)]
    public void ReadLinkTarget_AcceptsOnlyASameFolderPngName(string body, bool isLink)
    {
        var target = GameArtworkStore.ReadLinkTarget(Encoding.UTF8.GetBytes(body));

        Assert.Equal(isLink ? body : null, target);
    }

    [Fact]
    public void ReadLinkTarget_RejectsImagesAndBadUtf8()
    {
        Assert.Null(GameArtworkStore.ReadLinkTarget(PngBytes));
        Assert.Null(GameArtworkStore.ReadLinkTarget([0xFF, 0xFE, (byte)'.', (byte)'p', (byte)'n', (byte)'g']));
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public async Task Symlink_OnlyABodyUpToAKilobyteIsALink(int length, bool followed)
    {
        var target = new string('a', length - 4) + ".png";
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), Link(target));
        handler.SetResponse(ThumbUrl(Platform, target[..^4]), Png());
        var store = CreateStore(handler);

        Assert.Equal(GameArtworkLookupOutcome.Found, (await LookupAsync(store)).Outcome);
        Assert.Equal(followed ? 2 : 1, handler.RequestCount);
    }

    // ---- GitHub rate limits on the listing API -------------------------------------------------

    private static Func<HttpResponseMessage> RateLimited(DateTimeOffset reset, HttpStatusCode status = HttpStatusCode.Forbidden) =>
        () =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent("{\"message\":\"API rate limit exceeded\"}") };
            response.Headers.Add("x-ratelimit-remaining", "0");
            response.Headers.Add("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            return response;
        };

    [Fact]
    public async Task ListingStore_RateLimitIsNotCountedAsAFailure()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, RateLimited(DateTimeOffset.UtcNow.AddSeconds(-1)));
        var listings = NewListingStore(handler, _root);
        listings.FetchRetryBackoffForTests = TimeSpan.Zero;

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(ListingState.Unavailable, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
            await InFlight(listings);
        }

        var after = listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State;
        await InFlight(listings);
        Assert.Equal(ListingState.Unavailable, after);
        Assert.Equal(6, handler.RequestCount);
    }

    [Fact]
    public async Task ListingStore_RateLimitWaitsForTheReset()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, RateLimited(DateTimeOffset.UtcNow.AddMinutes(30)));
        var listings = NewListingStore(handler, _root);
        listings.FetchRetryBackoffForTests = TimeSpan.Zero;

        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(ListingState.Unavailable, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
            await InFlight(listings);
        }

        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task ListingStore_ForbiddenWithoutRateLimitHeadersStillCountsAsAFailure()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, Status(HttpStatusCode.Forbidden));
        var listings = NewListingStore(handler, _root);
        listings.FetchRetryBackoffForTests = TimeSpan.Zero;

        for (var i = 0; i < 3; i++)
        {
            listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
            await InFlight(listings);
        }

        Assert.Equal(ListingState.Absent, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
    }

    [Fact]
    public void RateLimitedUntil_ReadsGitHubsHeadersAndCapsTheWait()
    {
        var reset = DateTimeOffset.UtcNow.AddMinutes(20);
        var until = ThumbnailListingStore.RateLimitedUntil(RateLimited(reset)());
        Assert.Equal(reset.ToUnixTimeSeconds(), new DateTimeOffset(until!.Value).ToUnixTimeSeconds());

        var tooMany = ThumbnailListingStore.RateLimitedUntil(RateLimited(reset, HttpStatusCode.TooManyRequests)());
        Assert.NotNull(tooMany);

        var farAway = ThumbnailListingStore.RateLimitedUntil(RateLimited(DateTimeOffset.UtcNow.AddDays(3))());
        Assert.InRange(farAway!.Value, DateTime.UtcNow.AddMinutes(59), DateTime.UtcNow.AddMinutes(61));

        var retryAfter = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        retryAfter.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
        Assert.InRange(ThumbnailListingStore.RateLimitedUntil(retryAfter)!.Value, DateTime.UtcNow.AddSeconds(85), DateTime.UtcNow.AddSeconds(95));

        var stillHasCalls = RateLimited(reset)();
        stillHasCalls.Headers.Remove("x-ratelimit-remaining");
        stillHasCalls.Headers.Add("x-ratelimit-remaining", "12");
        Assert.Null(ThumbnailListingStore.RateLimitedUntil(stillHasCalls));

        var garbage = new HttpResponseMessage(HttpStatusCode.Forbidden);
        garbage.Headers.Add("x-ratelimit-remaining", "0");
        garbage.Headers.Add("x-ratelimit-reset", "soon");
        Assert.Null(ThumbnailListingStore.RateLimitedUntil(garbage));

        Assert.Null(ThumbnailListingStore.RateLimitedUntil(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        Assert.Null(ThumbnailListingStore.RateLimitedUntil(new HttpResponseMessage(HttpStatusCode.Forbidden)));
    }

    // ---- Provider listing: spelling discovery for checksum-identified games -------------------

    private const string DriftedRdbName = "Ariel - The Little Mermaid (USA, Europe)";
    private const string ListedName = "Ariel the Little Mermaid (USA, Europe)";
    private static readonly byte[] CrcRomBytes = [4, 8, 15, 16, 23, 42];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookup_ChecksumFailureWithANameMatch_UsesDirectHitsAndRetriesMisses(bool directHit)
    {
        var handler = ListingHandler(ListedName);
        handler.SetResponse(ThumbUrl(Platform, DriftedRdbName),
            directHit ? HttpStatusCode.OK : HttpStatusCode.NotFound, new ByteArrayContent(new byte[64]));
        handler.SetResponse(ThumbUrl(Platform, ListedName), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));
        var fileName = DriftedRdbName + ".sms";
        var calls = 0;
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], fileName, CrcRomBytes,
            configureRdb: rdb => rdb.CrcOverrideForTests = path => Interlocked.Increment(ref calls) == 1
                ? throw new IOException("Transient ROM read failure")
                : RdbMatcher.ComputeCrcCandidates(path));
        await PrimeListingAsync(store);

        var first = await LookupRdbAsync(store, fileName);
        Assert.Equal(directHit ? GameArtworkLookupOutcome.Found : GameArtworkLookupOutcome.MetadataPending, first.Outcome);
        Assert.DoesNotContain(ListedName, ProbedNames(handler));

        var second = await LookupRdbAsync(store, fileName);
        Assert.Equal(GameArtworkLookupOutcome.Found, second.Outcome);
        Assert.Equal(2, calls);
        if (!directHit)
        {
            Assert.Contains(ListedName, ProbedNames(handler));
        }
    }

    [Fact]
    public async Task Listing_EmptyCompleteDirectory_AllowsAConfirmedMiss()
    {
        var handler = ListingHandler();
        RegisterMisses(handler, DriftedRdbName, "Unmatched Dump 01");
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        await PrimeListingAsync(store);

        var result = await LookupRdbAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Missing, result.Outcome);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Listing_StaleCopy_UsesHitsButDefersMissesUntilRefreshCompletes(bool persistedCopy, bool staleAliasExists)
    {
        var handler = ListingHandler(staleAliasExists ? ListedName : "Other Game (USA)");
        RegisterMisses(handler, DriftedRdbName, "Unmatched Dump 01");
        handler.SetResponse(ThumbUrl(Platform, ListedName), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        await PrimeListingAsync(store);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson([ListedName])));
        handler.SetGate(ListingUrl, release.Task);
        if (persistedCopy)
        {
            store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        }
        else
        {
            store.ClearMissCache();
        }

        GameArtworkLookupResult first;
        try
        {
            first = await LookupRdbAsync(store);
        }
        finally
        {
            release.SetResult();
            await PrimeListingAsync(store);
        }

        var second = await LookupRdbAsync(store);
        Assert.Equal(GameArtworkLookupOutcome.Found, second.Outcome);
        Assert.Equal(staleAliasExists ? GameArtworkLookupOutcome.Found : GameArtworkLookupOutcome.MetadataPending, first.Outcome);
    }

    [Fact]
    public async Task Listing_DriftedSpelling_FindsArtThroughTheListedAlias()
    {
        var handler = ListingHandler(ListedName, "Another Game (USA)");
        handler.SetResponse(ThumbUrl(Platform, DriftedRdbName), HttpStatusCode.NotFound, new ByteArrayContent([]));
        handler.SetResponse(ThumbUrl(Platform, "Unmatched Dump 01"), HttpStatusCode.NotFound, new ByteArrayContent([]));
        handler.SetResponse(ThumbUrl(Platform, ListedName), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        await PrimeListingAsync(store);

        var result = await LookupRdbAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        Assert.Equal(
            new[] { DriftedRdbName, "Unmatched Dump 01", ListedName },
            ProbedNames(handler));
    }

    [Fact]
    public async Task Listing_NameAbsentFromAStaleListing_IsStillProbedDirectly()
    {
        var handler = ListingHandler("Another Game (USA)");
        handler.SetResponse(ThumbUrl(Platform, "Fresh Game (USA)"), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));
        var store = CreateRdbBackedStore(handler, [("Fresh Game (USA)", Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        await PrimeListingAsync(store);

        var result = await LookupRdbAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
    }

    [Fact]
    public async Task Listing_AmbiguousKey_AddsNoAlias()
    {
        var handler = ListingHandler(ListedName, "Ariel the  Little Mermaid (USA, Europe)");
        RegisterMisses(handler, DriftedRdbName, "Unmatched Dump 01");
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        await PrimeListingAsync(store);

        var result = await LookupRdbAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Missing, result.Outcome);
        Assert.Equal(new[] { DriftedRdbName, "Unmatched Dump 01" }, ProbedNames(handler));
    }

    [Fact]
    public async Task Listing_NonCrcPrimary_GetsNoAliasAndNeverFetchesTheListing()
    {
        // The ROM is found by file name, not checksum, so a differently spelled listed name is not provably the same game.
        var handler = ListingHandler(ListedName);
        RegisterMisses(handler, DriftedRdbName);
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, 0x1234u)], DriftedRdbName + ".sms", CrcRomBytes);

        var result = await LookupRdbAsync(store, DriftedRdbName + ".sms");

        Assert.Equal(GameArtworkLookupOutcome.Missing, result.Outcome);
        Assert.Equal(new[] { DriftedRdbName }, ProbedNames(handler));
        Assert.DoesNotContain(handler.Requested, u => u.EndsWith("/Named_Boxarts/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Listing_FilenameAndTitleFallbacks_GetNoAlias()
    {
        // No RDB record: the candidates are only the ROM file name and the title, each with a
        // same-key spelling in the listing that must not be probed.
        var handler = ListingHandler("Great  Golf", "Golf  Great");
        RegisterMisses(handler, "Great Golf", "Golf Great");
        var store = CreateStore(handler);
        await PrimeListingAsync(store);

        var result = await store.LookupThumbAsync(
            core: "segaMS",
            coreWasDefaulted: false,
            systemName: "Sega Master System",
            romPath: Path.Combine(_root, RomFileName),
            title: "Golf Great",
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None);

        Assert.Equal(GameArtworkLookupOutcome.Missing, result.Outcome);
        Assert.Equal(new[] { "Great Golf", "Golf Great" }, ProbedNames(handler));
    }

    [Fact]
    public async Task Listing_Absent_AllowsMissing()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.NotFound, new ByteArrayContent([]));
        RegisterMisses(handler, DriftedRdbName, "Unmatched Dump 01");
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        await PrimeListingAsync(store);

        Assert.Equal(ListingState.Absent, store.ListingsForTests.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
        var result = await LookupRdbAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.Missing, result.Outcome);
    }

    [Fact]
    public async Task Listing_NotYetAvailable_DefersMissingToTheMetadataRetry()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.InternalServerError, new ByteArrayContent([]));
        RegisterMisses(handler, DriftedRdbName, "Unmatched Dump 01");
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);

        var result = await LookupRdbAsync(store);

        Assert.Equal(GameArtworkLookupOutcome.MetadataPending, result.Outcome);
    }

    [Fact]
    public async Task Listing_ThatKeepsFailing_StopsHoldingTheGameBackFromMissing()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.InternalServerError, new ByteArrayContent([]));
        RegisterMisses(handler, DriftedRdbName, "Unmatched Dump 01");
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);
        store.ListingsForTests.FetchRetryBackoffForTests = TimeSpan.Zero;

        for (var i = 0; i < 3; i++)
        {
            await PrimeListingAsync(store);
        }

        Assert.Equal(GameArtworkLookupOutcome.Missing, (await LookupRdbAsync(store)).Outcome);
    }

    [Fact]
    public async Task ListingStore_GivesUpAfterThreeFailedFetches_ButKeepsRetrying()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.InternalServerError, new ByteArrayContent([]));
        var listings = NewListingStore(handler, _root);
        listings.FetchRetryBackoffForTests = TimeSpan.Zero;

        var states = new List<ListingState>();
        for (var i = 0; i < 3; i++)
        {
            states.Add(listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
            await InFlight(listings);
        }

        Assert.All(states, state => Assert.Equal(ListingState.Unavailable, state));
        Assert.Equal(ListingState.Absent, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);

        await InFlight(listings);
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson([ListedName])));
        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        Assert.Equal(ListingState.Available, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
    }

    [Fact]
    public async Task Listing_SlowFetch_IsNeverAwaitedByTheLookup()
    {
        var release = new TaskCompletionSource();
        var handler = ListingHandler(ListedName);
        handler.SetGate(ListingUrl, release.Task);
        RegisterMisses(handler, DriftedRdbName, "Unmatched Dump 01");
        var store = CreateRdbBackedStore(handler, [(DriftedRdbName, Crc32(CrcRomBytes))], "Unmatched Dump 01.sms", CrcRomBytes);

        var elapsed = Stopwatch.StartNew();
        var result = await LookupRdbAsync(store);
        elapsed.Stop();

        Assert.Equal(GameArtworkLookupOutcome.MetadataPending, result.Outcome);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2), $"Lookup took {elapsed.Elapsed}");

        release.SetResult();
        await PrimeListingAsync(store);
        Assert.Equal(ListingState.Available, store.ListingsForTests.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
    }

    [Fact]
    public async Task Listing_SevenAssertedNamesAndAliasAll404_StillFindsTheTitleFallback()
    {
        // 7 RDB names + the filename fallback leave the title fallback as the ninth probe; the alias
        // is only reachable after every original, so it never displaces the title.
        const string primary = "Maze - Craze (USA)";
        var records = new List<(string Name, uint Crc)> { (primary, Crc32(CrcRomBytes)) };
        var regions = new[] { "Europe", "Japan", "World", "Brazil", "Korea", "Italy" };
        for (var i = 0; i < regions.Length; i++)
        {
            records.Add(($"Maze - Craze ({regions[i]})", 0x22222222u + (uint)i));
        }

        var handler = ListingHandler("Maze Craze (USA)");
        RegisterMisses(handler, records.Select(r => r.Name).Append("Unmatched Dump 01").Append("Maze Craze (USA)").ToArray());
        handler.SetResponse(ThumbUrl(Platform, "Unmatched Dump Title"), HttpStatusCode.OK, new ByteArrayContent(new byte[64]));
        var store = CreateRdbBackedStore(handler, records, "Unmatched Dump 01.sms", CrcRomBytes);
        await PrimeListingAsync(store);

        var result = await LookupRdbAsync(store, title: "Unmatched Dump Title");

        Assert.Equal(GameArtworkLookupOutcome.Found, result.Outcome);
        var probed = ProbedNames(handler);
        Assert.Equal(9, probed.Length);
        Assert.Equal("Unmatched Dump Title", probed[^1]);
        Assert.DoesNotContain("Maze Craze (USA)", probed);
    }

    [Fact]
    public async Task ListingStore_IncompleteFirstFetch_IsNotUsedOrStored()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson(["A (USA)", "B (USA)"], complete: false)));
        var listings = NewListingStore(handler, _root);

        Assert.Equal(ListingState.Unavailable, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
        await InFlight(listings);

        Assert.Equal(ListingState.Unavailable, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
        Assert.False(Directory.Exists(Path.Combine(_root, "gamemeta", "listings")));
        // A failed fetch backs off instead of retrying on every lookup.
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task ListingStore_Digest_IsStableWhenTheHtmlOrderChanges()
    {
        var names = new[] { "Zeta (USA)", "Alpha (USA)", "Mid (USA)" };
        var firstDir = Path.Combine(_root, "a");
        var secondDir = Path.Combine(_root, "b");
        foreach (var (dir, order) in new[] { (firstDir, names), (secondDir, names.Reverse().ToArray()) })
        {
            var handler = new FakeHttpMessageHandler();
            handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson(order)));
            var listings = NewListingStore(handler, dir);
            listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
            await InFlight(listings);
        }

        string Stored(string dir, string extension) => File.ReadAllText(Path.Combine(
            dir, "gamemeta", "listings", Uri.EscapeDataString(Platform) + "__Named_Boxarts" + extension));

        string Sha(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("sha256").GetString()!;

        Assert.Equal(Sha(Stored(firstDir, ".json")), Sha(Stored(secondDir, ".json")));
        Assert.Equal(Stored(firstDir, ".txt"), Stored(secondDir, ".txt"));
        Assert.Equal("Alpha (USA)\nMid (USA)\nZeta (USA)", Stored(firstDir, ".txt"));
        Assert.Contains("\"count\":3", Stored(firstDir, ".json"));
    }

    [Fact]
    public async Task ListingStore_ConcurrentLookups_ShareOneFetchAndNeverRefetchAfterSuccess()
    {
        var release = new TaskCompletionSource();
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson(["A (USA)"])));
        handler.SetGate(ListingUrl, release.Task);
        var listings = NewListingStore(handler, _root);

        Parallel.For(0, 20, _ => listings.Get(Platform, GameThumbService.ThumbKind.Boxart));
        await WaitUntil(() => handler.RequestCount == 1, TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.Equal(1, handler.RequestCount);

        release.SetResult();
        await InFlight(listings);
        Assert.Equal(ListingState.Available, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);
        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task ListingStore_Invalidate_RefetchesAnAbsentFolder()
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.NotFound, new ByteArrayContent([]));
        var listings = NewListingStore(handler, _root);
        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        Assert.Equal(ListingState.Absent, listings.Get(Platform, GameThumbService.ThumbKind.Boxart).State);

        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson([ListedName])));
        listings.Invalidate();
        var during = listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        var after = listings.Get(Platform, GameThumbService.ThumbKind.Boxart);

        Assert.Equal(ListingState.Unavailable, during.State);
        Assert.Equal(ListingState.Available, after.State);
        Assert.Equal(new[] { ListedName }, after.Listing!.Names);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task ListingStore_FetchStartedBeforeInvalidate_ServesItsCopyButFetchesAgain()
    {
        var release = new TaskCompletionSource();
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson(["Old (USA)"])));
        handler.SetGate(ListingUrl, release.Task);
        var listings = NewListingStore(handler, _root);
        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await WaitUntil(() => handler.RequestCount == 1, TimeSpan.FromSeconds(5));

        listings.Invalidate();
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson(["New (USA)"])));
        release.SetResult();
        await InFlight(listings);
        var stale = listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        var fresh = listings.Get(Platform, GameThumbService.ThumbKind.Boxart);

        Assert.Equal(new[] { "Old (USA)" }, stale.Listing!.Names);
        Assert.Equal(new[] { "New (USA)" }, fresh.Listing!.Names);
        Assert.Equal(2, handler.RequestCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ListingStore_FetchStartedBeforeInvalidateFails_DoesNotDelayTheRefetch(HttpStatusCode staleStatus)
    {
        var release = new TaskCompletionSource();
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, staleStatus, new ByteArrayContent([]));
        handler.SetGate(ListingUrl, release.Task);
        var listings = NewListingStore(handler, _root);
        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await WaitUntil(() => handler.RequestCount == 1, TimeSpan.FromSeconds(5));

        listings.Invalidate();
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson([ListedName])));
        release.SetResult();
        await InFlight(listings);
        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        var after = listings.Get(Platform, GameThumbService.ThumbKind.Boxart);

        Assert.Equal(ListingState.Available, after.State);
        Assert.Equal(new[] { ListedName }, after.Listing!.Names);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task ListingStore_FailedRefetch_FallsBackToTheStoredListing()
    {
        var first = new FakeHttpMessageHandler();
        first.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson([ListedName])));
        var firstStore = NewListingStore(first, _root);
        firstStore.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(firstStore);

        var second = new FakeHttpMessageHandler();
        second.SetResponse(ListingUrl, HttpStatusCode.InternalServerError, new ByteArrayContent([]));
        var secondStore = NewListingStore(second, _root);

        var immediate = secondStore.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(secondStore);
        var after = secondStore.Get(Platform, GameThumbService.ThumbKind.Boxart);

        Assert.Equal(ListingState.Available, immediate.State);
        Assert.Equal(ListingState.Available, after.State);
        Assert.True(immediate.IsRefreshPending);
        Assert.True(after.IsRefreshPending);
        Assert.Equal(new[] { ListedName }, after.Listing!.Names);
        Assert.Equal(1, second.RequestCount);
    }

    [Fact]
    public async Task ListingStore_EmptyDirectory_IsPersistedAndReopenedForRefresh()
    {
        var handler = ListingHandler();
        var listings = NewListingStore(handler, _root);
        listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(listings);
        var fresh = listings.Get(Platform, GameThumbService.ThumbKind.Boxart);
        Assert.Equal(ListingState.Available, fresh.State);
        Assert.Empty(fresh.Listing!.Names);
        Assert.False(fresh.IsRefreshPending);

        var failed = new FakeHttpMessageHandler();
        failed.SetResponse(ListingUrl, HttpStatusCode.InternalServerError, new ByteArrayContent([]));
        var reopened = NewListingStore(failed, _root);
        var stored = reopened.Get(Platform, GameThumbService.ThumbKind.Boxart);
        await InFlight(reopened);
        Assert.Equal(ListingState.Available, stored.State);
        Assert.Empty(stored.Listing!.Names);
        Assert.True(stored.IsRefreshPending);
    }

    [Theory]
    [InlineData("<html><body>Service unavailable</body></html>")]
    [InlineData("{\"message\":\"API rate limit exceeded\"}")]
    [InlineData("{\"tree\":[{\"path\":\"A.png\",\"type\":\"blob\"}],\"truncated\":true}")]
    [InlineData("{\"tree\":{\"path\":\"A.png\"},\"truncated\":false}")]
    [InlineData("{\"tree\":[{\"path\":\"A.png\",\"type\":\"blob\"}")]
    [InlineData("[]")]
    public void ListingStore_Parse_ErrorOrTruncatedTree_IsNotAnEmptyDirectory(string json)
    {
        Assert.Null(ThumbnailListingStore.ParseTree(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void ListingStore_Parse_KeepsPngBlobsAndSymlinksOnly()
    {
        // The shape of GET /repos/libretro-thumbnails/<repo>/git/trees/master:Named_Boxarts.
        var json = """
            {"sha":"abc","url":"https://api.github.com/x","tree":[
              {"path":"Mario _ Luigi (USA).PNG","mode":"100644","type":"blob","sha":"1","size":10},
              {"path":"Disc 2 (Japan) (Disc 2).png","mode":"120000","type":"blob","sha":"2","size":30},
              {"path":"Cotton 100% #1 (Japan).png","mode":"100755","type":"blob","sha":"3","size":10},
              {"path":"Nested","mode":"040000","type":"tree","sha":"4"},
              {"path":"Nested.png","mode":"040000","type":"tree","sha":"5"},
              {"path":"readme.txt","mode":"100644","type":"blob","sha":"6"},
              {"path":".png","mode":"100644","type":"blob","sha":"7"},
              {"path":"Two\nLines.png","mode":"100644","type":"blob","sha":"8"},
              {"mode":"100644","type":"blob","sha":"9"},
              {"path":"Commit.png","mode":"160000","type":"commit","sha":"10"},
              "not an object"
            ],"truncated":false}
            """;

        var names = ThumbnailListingStore.ParseTree(Encoding.UTF8.GetBytes(json));

        Assert.Equal(new[] { "Mario _ Luigi (USA)", "Disc 2 (Japan) (Disc 2)", "Cotton 100% #1 (Japan)" }, names);
    }

    [Fact]
    public void ListingStore_Parse_EmptyFolderIsAnEmptyListing()
    {
        var names = ThumbnailListingStore.ParseTree(Encoding.UTF8.GetBytes("{\"sha\":\"a\",\"tree\":[],\"truncated\":false}"));

        Assert.NotNull(names);
        Assert.Empty(names!);
    }

    private static string ListingUrl =>
        new Uri("https://api.github.com/repos/libretro-thumbnails/Sega_-_Master_System_-_Mark_III/git/trees/master:Named_Boxarts").ToString();

    // A GitHub tree response. An incomplete one is cut off partway, like a dropped connection.
    private static string ListingJson(IEnumerable<string> names, bool complete = true)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            sha = "0000",
            tree = names.Select(n => new { path = n + ".png", mode = "100644", type = "blob" }),
            truncated = false,
        });
        return complete ? json : json[..(json.Length / 2)];
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static FakeHttpMessageHandler ListingHandler(params string[] names)
    {
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ListingUrl, HttpStatusCode.OK, Json(ListingJson(names)));
        return handler;
    }

    private static void RegisterMisses(FakeHttpMessageHandler handler, params string[] names)
    {
        foreach (var name in names)
        {
            handler.SetResponse(ThumbUrl(Platform, name), HttpStatusCode.NotFound, new ByteArrayContent([]));
        }
    }

    private static ThumbnailListingStore NewListingStore(FakeHttpMessageHandler handler, string dataFolder) =>
        new(new FakeHttpClientFactory(handler), new NoOpLogger<GameArtworkStore>(), () => dataFolder);

    private static Task InFlight(ThumbnailListingStore listings) =>
        listings.InFlightForTests(Platform, GameThumbService.ThumbKind.Boxart) ?? Task.CompletedTask;

    private static Task PrimeListingAsync(GameArtworkStore store)
    {
        store.ListingsForTests.Get(Platform, GameThumbService.ThumbKind.Boxart);
        return InFlight(store.ListingsForTests);
    }

    // Artwork names probed so far, in request order (listing fetches excluded).
    private static string[] ProbedNames(FakeHttpMessageHandler handler)
    {
        lock (handler.Requested)
        {
            return handler.Requested
                .Where(u => u.EndsWith(".png", StringComparison.Ordinal))
                .Select(u => Uri.UnescapeDataString(u[(u.LastIndexOf('/') + 1)..^4]))
                .ToArray();
        }
    }

    private Task<GameArtworkLookupResult> LookupRdbAsync(
        GameArtworkStore store,
        string romFileName = "Unmatched Dump 01.sms",
        string? title = null) =>
        store.LookupThumbAsync(
            core: "segaMS",
            coreWasDefaulted: false,
            systemName: "Sega Master System",
            romPath: Path.Combine(_root, romFileName),
            title: title,
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: CancellationToken.None);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private GameArtworkStore CreateStore(FakeHttpMessageHandler handler, long? maxArtworkBytes = null)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Path.Combine(_root, RomFileName), new byte[] { 9, 9, 9, 9 });

        // No ConfigOverrideForTests: ResolveArtworkNameAsync then returns null without touching
        // disk or the network, leaving the ROM filename stem as the sole artwork candidate.
        var rdb = new RdbService(new ThrowingHttpClientFactory(), new NoOpLogger<RdbService>(), _root);
        return new GameArtworkStore(
            new FakeHttpClientFactory(handler),
            new NoOpLogger<GameArtworkStore>(),
            rdb,
            _root,
            maxArtworkBytes ?? GameArtworkStore.MaxArtworkBytes);
    }

    private Task<GameArtworkLookupResult> LookupAsync(
        GameArtworkStore store,
        CancellationToken cancellationToken = default,
        TimeSpan? budget = null) =>
        store.LookupThumbAsync(
            core: "segaMS",
            coreWasDefaulted: false,
            systemName: "Sega Master System",
            romPath: Path.Combine(_root, RomFileName),
            title: null,
            kind: GameThumbService.ThumbKind.Boxart,
            cancellationToken: cancellationToken,
            budget: budget);

    // A prewarm has no client waiting on it and must be able to outlast the interactive budget,
    // which is itself the ceiling on how long a /Thumb/ response may hang for an old client and so
    // must not move.
    [Fact]
    public async Task Lookup_HonoursAnExplicitBudgetWithoutMovingTheInteractiveDefault()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), GameArtworkStore.InteractiveRequestBudget);
        Assert.True(GameArtworkStore.PrewarmRequestBudget > GameArtworkStore.InteractiveRequestBudget);

        var gate = new SemaphoreSlim(0);
        var body = new UnseekableStream(new byte[64], blockAfterFirstReadOn: gate);
        var handler = new FakeHttpMessageHandler();
        handler.SetResponse(ThumbUrl(RomFileName), HttpStatusCode.OK, new StreamContent(body));
        var store = CreateStore(handler);

        var elapsed = Stopwatch.StartNew();
        var result = await LookupAsync(store, budget: TimeSpan.FromMilliseconds(250));
        elapsed.Stop();

        // An ignored budget would instead park on the gate for the 3s default.
        Assert.True(result.TimedOut);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2), $"Lookup took {elapsed.Elapsed}");

        gate.Release();
        await WaitUntil(() => Directory.GetFiles(_root, "*.tmp").Length == 0, TimeSpan.FromSeconds(5));
    }

    private void AssertNothingCached()
    {
        Assert.Empty(Directory.GetFiles(_root, "*.png"));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    // Must match GameArtworkStore.BuildUrl's escaping and the Uri.ToString() normalization the
    // fake handler observes, or comparisons silently mismatch.
    private static string ThumbUrl(string thumbName)
        => ThumbUrl(Platform, Path.GetFileNameWithoutExtension(thumbName));

    private static string ThumbUrl(string platform, string thumbName)
    {
        var raw = "https://raw.githubusercontent.com/libretro-thumbnails/" + platform.Replace(' ', '_')
            + "/master/Named_Boxarts/" + Uri.EscapeDataString(thumbName) + ".png";
        return new Uri(raw).ToString();
    }

    private static async Task WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(5);
        }
    }

    // A response body the test can inspect or suspend partway through, so the temp-file and
    // in-flight assertions can be made while the transfer is genuinely mid-flight. Non-seekable so
    // StreamContent reports no Content-Length.
    private sealed class UnseekableStream : Stream
    {
        private readonly MemoryStream _inner;
        private readonly Action? _afterFirstRead;
        private readonly SemaphoreSlim? _blockAfterFirstReadOn;
        private bool _firstReadDone;

        public UnseekableStream(byte[] data, Action? afterFirstRead = null, SemaphoreSlim? blockAfterFirstReadOn = null)
        {
            _inner = new MemoryStream(data);
            _afterFirstRead = afterFirstRead;
            _blockAfterFirstReadOn = blockAfterFirstReadOn;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            if (!_firstReadDone)
            {
                _firstReadDone = true;
                _afterFirstRead?.Invoke();
                _blockAfterFirstReadOn?.Wait();
            }

            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // Stands in for GitHub. Throws on any unregistered URL so an unexpected extra probe fails
    // loudly instead of silently 404ing.
    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _responses = new(StringComparer.Ordinal);
        private int _requestCount;

        public int RequestCount => Volatile.Read(ref _requestCount);

        public List<string> Requested { get; } = new();

        public void SetResponse(string url, HttpStatusCode status, HttpContent content) =>
            _responses[url] = () => new HttpResponseMessage(status) { Content = content };

        // Builds a fresh response per request, for a URL asked more than once or one that needs headers.
        public void SetResponse(string url, Func<HttpResponseMessage> respond) => _responses[url] = respond;

        // A request to this URL waits for the task before it is answered.
        public void SetGate(string url, Task gate) => _gates[url] = gate;

        private readonly Dictionary<string, Task> _gates = new(StringComparer.Ordinal);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Interlocked.Increment(ref _requestCount);
            lock (Requested)
            {
                Requested.Add(url);
            }

            if (!_responses.TryGetValue(url, out var response))
            {
                throw new InvalidOperationException($"Unexpected thumbnail request to unregistered URL: {url}");
            }

            if (_gates.TryGetValue(url, out var gate))
            {
                await gate.ConfigureAwait(false);
            }

            return response();
        }
    }


    // Builds a store over a real, locally-present .rdb so the full RDB name-resolution path runs
    // (MatchWithSiblings included) rather than the short-circuit the other tests here rely on.
    // GamesMetadataDbUrlBase is empty: the file is already on disk, so nothing downloads.
    private GameArtworkStore CreateRdbBackedStore(
        FakeHttpMessageHandler handler,
        IReadOnlyList<(string Name, uint Crc)> records,
        string romFileName,
        byte[]? romBytes = null,
        Action<RdbService>? configureRdb = null,
        string platform = Platform)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Path.Combine(_root, romFileName), romBytes ?? [9, 9, 9, 9]);
        WriteMinimalRdb(Path.Combine(_root, "gamemeta", platform + ".rdb"), records);

        var rdb = new RdbService(new ThrowingHttpClientFactory(), new NoOpLogger<RdbService>(), _root)
        {
            ConfigOverrideForTests = new global::Moonfin.Server.PluginConfiguration
            {
                GamesMetadataDbUrlBase = string.Empty,
            },
        };

        configureRdb?.Invoke(rdb);
        return new GameArtworkStore(
            new FakeHttpClientFactory(handler),
            new NoOpLogger<GameArtworkStore>(),
            rdb,
            _root);
    }

    // Minimal libretro .rdb writer: 8-byte magic, 8-byte metadata offset, then one MessagePack
    // fixmap per game with "name" and "crc". Mirrors RdbServiceTests' fixture writer.
    private static void WriteMinimalRdb(string path, IReadOnlyList<(string Name, uint Crc)> games)
    {
        using var ms = new MemoryStream();
        ms.Write("RARCHDB"u8.ToArray());
        ms.WriteByte(0); // trailing NUL of the 8-byte magic
        ms.Write(new byte[8]);

        foreach (var (name, crc) in games)
        {
            ms.WriteByte(0x82); // fixmap, 2 entries
            WriteMsgPackString(ms, "name");
            WriteMsgPackString(ms, name);
            WriteMsgPackString(ms, "crc");
            ms.WriteByte(0xc4); // bin8
            ms.WriteByte(4);
            var crcBytes = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
            ms.Write(crcBytes);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static void WriteMsgPackString(MemoryStream ms, string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        if (bytes.Length <= 31)
        {
            ms.WriteByte((byte)(0xa0 | bytes.Length));
        }
        else
        {
            ms.WriteByte(0xd9);
            ms.WriteByte((byte)bytes.Length);
        }

        ms.Write(bytes);
    }

    // CRC32 (IEEE 802.3 / zlib polynomial, init and final XOR 0xFFFFFFFF) -- the same value
    // RdbMatcher.ComputeCrcCandidates derives from the ROM, so a fixture record carrying it is
    // matched by content rather than by name.
    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
