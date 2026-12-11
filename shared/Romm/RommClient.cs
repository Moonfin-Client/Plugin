using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Romm;

/// <summary>
/// Talks to one RomM server with a client token. RomM only accepts the token as a bearer
/// header, never in the URL, so every request goes through here.
/// </summary>
public sealed class RommClient
{
    private static readonly TimeSpan JsonRequestTimeout = TimeSpan.FromMinutes(2);

    private const int PageSize = 500;

    // Guards a runaway listing, far past any real library.
    private const int MaxPages = 2000;

    private static readonly Regex ByteRange = new Regex(@"^bytes=[0-9]*-[0-9]*(,\s*[0-9]*-[0-9]*)*$", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _token;

    public RommClient(HttpClient http, string baseUrl, string token)
    {
        _http = http;
        _baseUrl = baseUrl;
        _token = token;
    }

    /// <summary>
    /// The server address as an http or https URL with no trailing slash, query or credentials,
    /// or null when the setting isn't a usable address.
    /// </summary>
    public static string? NormalizeBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url!.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>The token as RomM expects it, or null when it is blank or holds whitespace.</summary>
    public static string? NormalizeToken(string? token)
    {
        var trimmed = token?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed!.Any(char.IsWhiteSpace) ? null : trimmed;
    }

    /// <param name="rules">The plugin's ROM file rules, applied while the listing is read.</param>
    /// <param name="cancellationToken">Ends the listing when the request goes away.</param>
    /// <param name="streamableSlugs">
    /// RomM's streaming platforms: kept in the listing even when Moonfin has no core for them,
    /// since their games play on RomM's own containers.
    /// </param>
    public async Task<RommSnapshot> LoadAsync(
        RommFileRules rules,
        CancellationToken cancellationToken,
        ICollection<string>? streamableSlugs = null)
    {
        // shortcut: each refresh lists the whole library again (about 5 KB a game), switch to updated_after deltas if large libraries make refreshes slow.
        List<RommPlatform> platforms;
        using (var document = await GetJsonAsync("/api/platforms", cancellationToken).ConfigureAwait(false))
        {
            platforms = RommParser.ParsePlatforms(document.RootElement, streamableSlugs);
        }

        var byId = platforms.ToDictionary(platform => platform.Id);
        var games = new List<RommGame>();
        if (byId.Count == 0)
        {
            return new RommSnapshot(platforms, games, DateTime.UtcNow);
        }

        var platformFilter = string.Join("&", byId.Keys.Select(id => "platform_ids=" + id));
        for (var page = 0; page < MaxPages; page++)
        {
            var offset = page * PageSize;
            using var document = await GetJsonAsync(
                $"/api/roms?with_files=true&order_by=id&order_dir=asc&limit={PageSize}&offset={offset}&{platformFilter}",
                cancellationToken).ConfigureAwait(false);
            if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                break;
            }

            games.AddRange(RommParser.ParseRoms(items, byId, rules));
            if (items.GetArrayLength() < PageSize)
            {
                break;
            }
        }

        return new RommSnapshot(platforms, games, DateTime.UtcNow);
    }

    /// <summary>
    /// Checks the address and token the way the admin page needs: the server's version from the
    /// open heartbeat, then a platform listing, which fails when the token is wrong.
    /// </summary>
    public async Task<RommServerInfo> CheckAsync(CancellationToken cancellationToken)
    {
        var version = await GetVersionAsync(cancellationToken).ConfigureAwait(false);
        var streaming = await RommStreaming.PlatformsForTestAsync(this, version, cancellationToken).ConfigureAwait(false);

        using var platforms = await GetJsonAsync("/api/platforms", cancellationToken).ConfigureAwait(false);
        var supported = RommParser.ParsePlatforms(
            platforms.RootElement,
            streaming?.ToHashSet(StringComparer.OrdinalIgnoreCase));
        var supportedIds = new HashSet<int>(supported.Select(platform => platform.Id));
        var platformCount = 0;
        var supportedRomCount = 0;
        if (platforms.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var platform in platforms.RootElement.EnumerateArray())
            {
                platformCount++;
                if (platform.TryGetProperty("id", out var id) && id.TryGetInt32(out var platformId) &&
                    supportedIds.Contains(platformId) &&
                    platform.TryGetProperty("rom_count", out var count) && count.TryGetInt32(out var roms))
                {
                    supportedRomCount += roms;
                }
            }
        }

        return new RommServerInfo(version, platformCount, supported.Count, supportedRomCount, streaming);
    }

    /// <summary>The caller disposes the response.</summary>
    public Task<HttpResponseMessage> SendRomAsync(HttpMethod method, RommGame game, string? range, CancellationToken cancellationToken) =>
        SendAsync(
            method,
            $"/api/roms/{game.Id}/content/{Uri.EscapeDataString(game.Rom.FileName)}?file_ids={string.Join(",", game.FileIds.DefaultIfEmpty(game.Rom.Id))}&purpose=play",
            range,
            cancellationToken);

    /// <summary>The caller disposes the response.</summary>
    public Task<HttpResponseMessage> SendFirmwareAsync(HttpMethod method, RommFile firmware, string? range, CancellationToken cancellationToken) =>
        SendAsync(
            method,
            $"/api/firmware/{firmware.Id}/content/{Uri.EscapeDataString(firmware.FileName)}",
            range,
            cancellationToken);

    /// <summary>
    /// Saves a game's ROM file for the plugin to unpack. Returns RequestEntityTooLarge once the
    /// download passes <paramref name="maxBytes"/>, otherwise RomM's status.
    /// </summary>
    public async Task<HttpStatusCode> DownloadRomAsync(RommGame game, string path, long maxBytes, CancellationToken cancellationToken)
    {
        using var response = await SendRomAsync(HttpMethod.Get, game, null, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return response.StatusCode;
        }

        using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var destination = File.Create(path);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                return HttpStatusCode.RequestEntityTooLarge;
            }

            await destination.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
        }

        return HttpStatusCode.OK;
    }

    /// <summary>Starts RomM's device pairing, which needs no token yet.</summary>
    public async Task<RommDeviceLink> StartDeviceLinkAsync(string identifier, string name, IEnumerable<string> scopes, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["client_device_identifier"] = identifier,
            ["name"] = name,
            ["client"] = "Moonfin",
            ["requested_scopes"] = scopes.ToArray(),
        });
        using var request = NewRequest(HttpMethod.Post, "/api/auth/device/init", authorize: false);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new RommRequestException((int)response.StatusCode, "/api/auth/device/init");
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        var root = document.RootElement;
        var deviceCode = RommParser.Text(root, "device_code");
        var userCode = RommParser.Text(root, "user_code");
        if (deviceCode == null || userCode == null)
        {
            throw new RommRequestException(502, "/api/auth/device/init");
        }

        return new RommDeviceLink(
            deviceCode,
            userCode,
            _baseUrl + (RommParser.Text(root, "verification_path") ?? "/pair/device"),
            _baseUrl + (RommParser.Text(root, "verification_path_complete") ?? "/pair/device"),
            RommParser.Int(root, "expires_in") ?? 600,
            RommParser.Int(root, "interval") ?? 5);
    }

    /// <summary>
    /// One poll of a pairing. Returns the token once the user approved, or the reason RomM gave
    /// for not having one yet: authorization_pending, slow_down, access_denied or expired_token.
    /// </summary>
    /// <summary>
    /// The token once the user approved, with the scopes RomM actually granted: the approval page
    /// lets the user drop some of the requested ones. Scopes are null when RomM didn't say.
    /// </summary>
    public async Task<(string? Token, string[]? Scopes, string? Reason)> PollDeviceLinkAsync(string deviceCode, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["device_code"] = deviceCode });
        using var request = NewRequest(HttpMethod.Post, "/api/auth/device/token", authorize: false);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            using var error = JsonDocument.Parse(text);
            return (null, null, RommParser.Text(error.RootElement, "detail"));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new RommRequestException((int)response.StatusCode, "/api/auth/device/token");
        }

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        string[]? scopes = root.TryGetProperty("scopes", out var granted) && granted.ValueKind == JsonValueKind.Array
            ? granted.EnumerateArray().Where(scope => scope.ValueKind == JsonValueKind.String).Select(scope => scope.GetString()!).ToArray()
            : null;
        return (NormalizeToken(RommParser.Text(root, "access_token")), scopes, null);
    }

    public async Task<string?> GetUsernameAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("/api/users/me", cancellationToken).ConfigureAwait(false);
        return RommParser.Text(document.RootElement, "username");
    }

    /// <summary>The newest battery save in a slot, from any emulator, so RomM's own player shares it.</summary>
    public async Task<RommAsset?> LatestSaveAsync(int romId, string slot, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"/api/saves?rom_id={romId}&slot={Uri.EscapeDataString(slot)}", cancellationToken).ConfigureAwait(false);
        return RommParser.ParseAssets(document.RootElement).OrderByDescending(asset => asset.UpdatedUtc).FirstOrDefault();
    }

    public async Task<RommAsset?> FindStateAsync(int romId, string fileName, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"/api/states?rom_id={romId}", cancellationToken).ConfigureAwait(false);
        return RommParser.ParseAssets(document.RootElement)
            .Where(asset => asset.FileName == fileName)
            .OrderByDescending(asset => asset.UpdatedUtc)
            .FirstOrDefault();
    }

    /// <summary><paramref name="folder"/> is "saves" or "states".</summary>
    public async Task<byte[]> DownloadAssetAsync(string folder, int id, CancellationToken cancellationToken)
    {
        var path = $"/api/{folder}/{id}/content";
        using var request = NewRequest(HttpMethod.Get, path, authorize: true);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new RommRequestException((int)response.StatusCode, path);
        }

        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Files a battery save in a slot the way RomM's own player does: each upload is a new
    /// version and RomM keeps a short history.
    /// </summary>
    public Task<RommAsset> UploadSaveAsync(int romId, string emulator, string slot, string fileName, byte[] data, CancellationToken cancellationToken) =>
        UploadAsync(
            $"/api/saves?rom_id={romId}&emulator={Uri.EscapeDataString(emulator)}&slot={Uri.EscapeDataString(slot)}&overwrite=true&autocleanup=true",
            "saveFile",
            fileName,
            data,
            cancellationToken);

    /// <summary>RomM replaces a state with the same file name, so one name keeps one state.</summary>
    public Task<RommAsset> UploadStateAsync(int romId, string emulator, string fileName, byte[] data, CancellationToken cancellationToken) =>
        UploadAsync($"/api/states?rom_id={romId}&emulator={Uri.EscapeDataString(emulator)}", "stateFile", fileName, data, cancellationToken);

    /// <summary>The server's version from the open heartbeat, or null when it doesn't say.</summary>
    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken)
    {
        using var heartbeat = await GetJsonAsync("/api/heartbeat", cancellationToken, authorize: false).ConfigureAwait(false);
        return heartbeat.RootElement.ValueKind == JsonValueKind.Object &&
            heartbeat.RootElement.TryGetProperty("SYSTEM", out var system) &&
            system.ValueKind == JsonValueKind.Object
            ? RommParser.Text(system, "VERSION")
            : null;
    }

    /// <summary>Which platforms stream for the token's user. Off for a user without RomM's streaming grant.</summary>
    public async Task<RommStreamingConfig> GetStreamingConfigAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("/api/streaming/config", cancellationToken).ConfigureAwait(false);
        return RommParser.ParseStreamingConfig(document.RootElement);
    }

    /// <summary>
    /// Reserves a container for the game. RomM answers at once and launches in the background, so
    /// the room's address comes from <see cref="GetStreamStatusAsync"/> later.
    /// </summary>
    /// <summary>Claims a container; <paramref name="stateId"/> asks RomM to load that state first.</summary>
    public async Task<RommStreamClaim> ClaimStreamAsync(int romId, int? stateId, CancellationToken cancellationToken)
    {
        const string path = "/api/streaming/sessions";
        var body = new Dictionary<string, object> { ["rom_id"] = romId };
        if (stateId.HasValue)
        {
            body["state_id"] = stateId.Value;
        }

        using var document = await SendJsonAsync(HttpMethod.Post, path, body, cancellationToken).ConfigureAwait(false);
        return RommParser.ParseStreamClaim(document.RootElement) ?? throw new RommRequestException(502, path);
    }

    /// <summary>Which of a rom's states the claim would resume as they are, and which it can import.</summary>
    public async Task<RommStatePicks> GetStreamStatePicksAsync(int romId, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"/api/streaming/states/{romId}", cancellationToken).ConfigureAwait(false);
        return RommParser.ParseStatePicks(document.RootElement);
    }

    /// <summary>The current user's states for a rom.</summary>
    public async Task<IReadOnlyList<RommAsset>> ListStatesAsync(int romId, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"/api/states?rom_id={romId}", cancellationToken).ConfigureAwait(false);
        return RommParser.ParseAssets(document.RootElement);
    }

    /// <summary>Whether RomM holds a save archive the claim restores for <paramref name="emulator"/>.</summary>
    public async Task<bool> HasSavesAsync(int romId, string emulator, CancellationToken cancellationToken)
    {
        var path = $"/api/saves?rom_id={romId}" +
            (emulator.Length == 0 ? string.Empty : $"&emulator={Uri.EscapeDataString(emulator)}");
        using var document = await GetJsonAsync(path, cancellationToken).ConfigureAwait(false);
        return RommParser.ParseAssets(document.RootElement).Count > 0;
    }

    public async Task<RommStreamStatus> GetStreamStatusAsync(string platform, string? claimedAt, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync(SessionPath(platform, "/status", claimedAt), cancellationToken).ConfigureAwait(false);
        return RommParser.ParseStreamStatus(document.RootElement);
    }

    /// <summary>Keeps the session. RomM frees a container that goes three minutes without one.</summary>
    public async Task<RommStreamStatus> HeartbeatStreamAsync(string platform, string? claimedAt, CancellationToken cancellationToken)
    {
        using var document = await SendJsonAsync(HttpMethod.Post, SessionPath(platform, "/heartbeat", claimedAt), null, cancellationToken).ConfigureAwait(false);
        return RommParser.ParseStreamStatus(document.RootElement);
    }

    /// <summary>
    /// Saves and ends the session without waiting for the save, which RomM finishes on its own.
    /// False when RomM kept the container on this claim (<c>released: false</c>), which RomM
    /// says the caller has to try again.
    /// </summary>
    public async Task<bool> ExitStreamAsync(string platform, string? claimedAt, CancellationToken cancellationToken)
    {
        using var document = await SendJsonAsync(
            HttpMethod.Post,
            SessionPath(platform, "/save-and-exit", claimedAt),
            new Dictionary<string, object> { ["wait"] = false },
            cancellationToken).ConfigureAwait(false);
        return RommParser.ParseStreamReleased(document.RootElement);
    }

    /// <summary>
    /// A session route, bound to one claim when its stamp is known: RomM (5.4+) then leaves a
    /// claim that replaced it alone, so a late call for an ended game can't touch the next one.
    /// </summary>
    internal static string SessionPath(string platform, string action, string? claimedAt = null) =>
        "/api/streaming/sessions/" + Uri.EscapeDataString(platform) + action +
        (string.IsNullOrEmpty(claimedAt) ? string.Empty : "?claimed_at=" + Uri.EscapeDataString(claimedAt!));

    /// <summary>
    /// The full URL of a RomM artwork file. Only RomM's public asset folder is accepted, so a
    /// path from RomM can't point the plugin's downloader anywhere else.
    /// </summary>
    public static string? AssetUrl(string baseUrl, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path!.StartsWith("/assets/", StringComparison.Ordinal) || path.Contains(".."))
        {
            return null;
        }

        return baseUrl + path.Replace(" ", "%20");
    }

    public static string? SafeRange(string? range)
    {
        var trimmed = range?.Trim();
        return !string.IsNullOrEmpty(trimmed) && ByteRange.IsMatch(trimmed!) ? trimmed : null;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string pathAndQuery, string? range, CancellationToken cancellationToken)
    {
        var request = NewRequest(method, pathAndQuery, authorize: true);
        var safeRange = SafeRange(range);
        if (safeRange != null)
        {
            request.Headers.TryAddWithoutValidation("Range", safeRange);
        }

        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RommAsset> UploadAsync(string pathAndQuery, string field, string fileName, byte[] data, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Post, pathAndQuery, authorize: true);
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content = new MultipartFormDataContent { { file, field, fileName } };
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new RommRequestException((int)response.StatusCode, pathAndQuery);
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        return RommParser.ParseAsset(document.RootElement) ?? throw new RommRequestException(502, pathAndQuery);
    }

    private async Task<JsonDocument> SendJsonAsync(HttpMethod method, string pathAndQuery, object? body, CancellationToken cancellationToken)
    {
        using var request = NewRequest(method, pathAndQuery, authorize: true);
        request.Headers.Accept.ParseAdd("application/json");
        request.Content = new StringContent(body == null ? "{}" : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new RommRequestException((int)response.StatusCode, pathAndQuery, text);
        }

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    private async Task<JsonDocument> GetJsonAsync(string pathAndQuery, CancellationToken cancellationToken, bool authorize = true)
    {
        // HttpClient's own timeout stops at the headers when the body is streamed, so this one
        // also covers the body: a RomM that stalls mid-answer can't hold a long inventory load.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(JsonRequestTimeout);
        using var request = NewRequest(HttpMethod.Get, pathAndQuery, authorize);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new RommRequestException((int)response.StatusCode, pathAndQuery);
        }

        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token).ConfigureAwait(false);
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string pathAndQuery, bool authorize)
    {
        var request = new HttpRequestMessage(method, _baseUrl + pathAndQuery);
        if (authorize)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        return request;
    }
}

public sealed class RommServerInfo
{
    public RommServerInfo(string? version, int platformCount, int supportedPlatformCount, int supportedRomCount, string[]? streamingPlatforms = null)
    {
        Version = version;
        PlatformCount = platformCount;
        SupportedPlatformCount = supportedPlatformCount;
        SupportedRomCount = supportedRomCount;
        StreamingPlatforms = streamingPlatforms;
    }

    /// <summary>The platform slugs RomM streams, or null when its streaming is off or too old for Moonfin.</summary>
    public string[]? StreamingPlatforms { get; }

    public string? Version { get; }

    public int PlatformCount { get; }

    public int SupportedPlatformCount { get; }

    public int SupportedRomCount { get; }
}

public sealed class RommRequestException : Exception
{
    public RommRequestException(int statusCode, string pathAndQuery, string? body = null)
        : base(DescribeStatus(statusCode) + " (" + PathOnly(pathAndQuery) + ")")
    {
        StatusCode = statusCode;
        Body = body;
    }

    public int StatusCode { get; }

    /// <summary>RomM's error body, kept where its details matter, such as a busy container.</summary>
    public string? Body { get; }

    private static string DescribeStatus(int statusCode) => statusCode switch
    {
        401 => "RomM rejected the token",
        403 => "The RomM token is missing a scope this needs",
        404 => "RomM answered 404",
        _ => "RomM answered " + statusCode,
    };

    private static string PathOnly(string pathAndQuery)
    {
        var query = pathAndQuery.IndexOf('?');
        return query >= 0 ? pathAndQuery.Substring(0, query) : pathAndQuery;
    }
}
