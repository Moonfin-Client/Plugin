using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Reclaimerr;

/// <summary>
/// Talks to one Reclaimerr instance using its scoped API bearer token.
/// </summary>
public sealed class ReclaimerrClient
{
    private const int PageSize = 200;
    private const int MaxPages = 25;

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _token;
    private readonly Func<DateTimeOffset> _nowUtc;

    public ReclaimerrClient(HttpClient http, string baseUrl, string token, Func<DateTimeOffset>? nowUtc = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _baseUrl = baseUrl ?? throw new ArgumentNullException(nameof(baseUrl));
        _token = token ?? throw new ArgumentNullException(nameof(token));
        _nowUtc = nowUtc ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The server address as an http or https URL with no trailing slash, query, fragment or
    /// credentials, or null when the setting isn't a usable address.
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

    /// <summary>The bearer token as Reclaimerr expects it, or null when blank or containing whitespace.</summary>
    public static string? NormalizeToken(string? token)
    {
        var trimmed = token?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed!.Any(char.IsWhiteSpace) ? null : trimmed;
    }

    /// <summary>
    /// Loads Leaving Soon entries and (optionally) rule-matched cleanup candidates from Reclaimerr,
    /// merging and sorting them with earliest deletion deadlines first.
    /// </summary>
    public async Task<List<ReclaimerrEntry>> LoadAsync(bool includeCandidates, CancellationToken cancellationToken)
    {
        var nowUtc = _nowUtc();
        var leavingSoon = new List<ReclaimerrEntry>();
        var candidates = new List<ReclaimerrEntry>();

        var leavingSoonSupported = await FetchPagedAsync(
            "/api/v1/leaving-soon",
            defaultCandidate: false,
            nowUtc,
            leavingSoon,
            allowNotFound: true,
            cancellationToken).ConfigureAwait(false);

        if (includeCandidates || !leavingSoonSupported)
        {
            await FetchPagedAsync(
                "/api/v1/candidates",
                defaultCandidate: true,
                nowUtc,
                candidates,
                allowNotFound: leavingSoonSupported,
                cancellationToken).ConfigureAwait(false);
        }

        return ReclaimerrParser.MergeAndSort(leavingSoon, candidates, nowUtc);
    }

    /// <summary>
    /// Verifies connectivity and token validity for the admin Test Connection button.
    /// </summary>
    public async Task<ReclaimerrCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        string? version = null;
        try
        {
            using var versionDoc = await TryGetJsonAsync("/api/version", authorize: false, cancellationToken).ConfigureAwait(false);
            if (versionDoc != null)
            {
                version = ReclaimerrParser.ParseVersion(versionDoc.RootElement);
            }
        }
        catch
        {
            // Non-fatal: the authenticated v1 probe below decides reachability and auth.
        }

        var nowUtc = _nowUtc();
        var leavingProbe = await SendAsync("/api/v1/leaving-soon?page=1&per_page=1", authorize: true, cancellationToken).ConfigureAwait(false);
        if (leavingProbe.StatusCode == HttpStatusCode.NotFound || leavingProbe.StatusCode == HttpStatusCode.MethodNotAllowed)
        {
            leavingProbe.Dispose();
            var candProbe = await SendAsync("/api/v1/candidates?page=1&per_page=1", authorize: true, cancellationToken).ConfigureAwait(false);
            using (candProbe)
            {
                return await EvaluateProbeAsync(candProbe, version, nowUtc, defaultCandidate: true, cancellationToken).ConfigureAwait(false);
            }
        }

        using (leavingProbe)
        {
            return await EvaluateProbeAsync(leavingProbe, version, nowUtc, defaultCandidate: false, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<ReclaimerrCheckResult> EvaluateProbeAsync(
        HttpResponseMessage response,
        string? version,
        DateTimeOffset nowUtc,
        bool defaultCandidate,
        CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
        {
            return new ReclaimerrCheckResult(false, version, error: "Reclaimerr rejected the API token (" + (int)response.StatusCode + ").");
        }

        if (!response.IsSuccessStatusCode)
        {
            return new ReclaimerrCheckResult(false, version, error: "Reclaimerr returned HTTP " + (int)response.StatusCode + ".");
        }

        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var doc = JsonDocument.Parse(body);
            var page = ReclaimerrParser.ParsePage(doc.RootElement, nowUtc, defaultCandidate, 1, 1);
            return new ReclaimerrCheckResult(true, version, page.Total ?? page.Items.Count);
        }
        catch (JsonException)
        {
            return new ReclaimerrCheckResult(false, version, error: "Reclaimerr did not return valid JSON.");
        }
    }

    private async Task<bool> FetchPagedAsync(
        string path,
        bool defaultCandidate,
        DateTimeOffset nowUtc,
        List<ReclaimerrEntry> target,
        bool allowNotFound,
        CancellationToken cancellationToken)
    {
        for (var page = 1; page <= MaxPages; page++)
        {
            var url = $"{path}?page={page}&per_page={PageSize}";
            using var response = await SendAsync(url, authorize: true, cancellationToken).ConfigureAwait(false);

            if ((response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.MethodNotAllowed) &&
                page == 1 && allowNotFound)
            {
                return false;
            }

            if ((response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden) &&
                allowNotFound)
            {
                // A scoped token might allow /leaving-soon without /candidates.
                return false;
            }

            response.EnsureSuccessStatusCode();

            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            using var doc = JsonDocument.Parse(body);
            var parsed = ReclaimerrParser.ParsePage(doc.RootElement, nowUtc, defaultCandidate, page, PageSize);
            target.AddRange(parsed.Items);

            if (!parsed.HasMore || parsed.Items.Count == 0)
            {
                break;
            }
        }

        return true;
    }

    private async Task<JsonDocument?> TryGetJsonAsync(string path, bool authorize, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(path, authorize, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return string.IsNullOrWhiteSpace(body) ? null : JsonDocument.Parse(body);
    }

    private Task<HttpResponseMessage> SendAsync(string pathAndQuery, bool authorize, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + pathAndQuery);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (authorize)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        return _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}
