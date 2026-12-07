using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Reclaimerr;

/// <summary>
/// Caches Reclaimerr's Leaving Soon and Candidate list in memory according to the admin's cache
/// window, automatically invalidating when the configured URL, token, or candidate toggle changes.
/// </summary>
public sealed class ReclaimerrSource
{
    private readonly Func<ReclaimerrSettings?> _settings;
    private readonly Func<HttpClient> _httpClient;
    private readonly Func<DateTimeOffset> _nowUtc;
    private readonly Func<ReclaimerrSettings, CancellationToken, Task<List<ReclaimerrEntry>>>? _loadOverride;
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

    private string? _cachedSignature;
    private DateTimeOffset _cachedAt;
    private List<ReclaimerrEntry>? _cachedEntries;

    public ReclaimerrSource(
        Func<ReclaimerrSettings?> settings,
        Func<HttpClient> httpClient,
        Func<DateTimeOffset>? nowUtc = null,
        Func<ReclaimerrSettings, CancellationToken, Task<List<ReclaimerrEntry>>>? loadOverride = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _nowUtc = nowUtc ?? (() => DateTimeOffset.UtcNow);
        _loadOverride = loadOverride;
    }

    public ReclaimerrSettings? CurrentSettings => _settings();

    public void Invalidate()
    {
        _cachedSignature = null;
        _cachedEntries = null;
    }

    public async Task<IReadOnlyList<ReclaimerrEntry>> GetEntriesAsync(CancellationToken cancellationToken)
    {
        var settings = _settings();
        if (settings == null)
        {
            return Array.Empty<ReclaimerrEntry>();
        }

        var now = _nowUtc();
        if (IsFresh(settings, now) && _cachedEntries != null)
        {
            return _cachedEntries;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            settings = _settings();
            if (settings == null)
            {
                return Array.Empty<ReclaimerrEntry>();
            }

            now = _nowUtc();
            if (IsFresh(settings, now) && _cachedEntries != null)
            {
                return _cachedEntries;
            }

            List<ReclaimerrEntry> loaded;
            if (_loadOverride != null)
            {
                loaded = await _loadOverride(settings, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var client = new ReclaimerrClient(_httpClient(), settings.BaseUrl, settings.Token, _nowUtc);
                loaded = await client.LoadAsync(settings.IncludeCandidates, cancellationToken).ConfigureAwait(false);
            }

            _cachedSignature = settings.Signature;
            _cachedAt = _nowUtc();
            _cachedEntries = loaded;
            return loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ReclaimerrCheckResult> CheckAsync(string? url, string? token, CancellationToken cancellationToken)
    {
        var settings = ReclaimerrSettings.FromConnection(url, token);
        if (settings == null)
        {
            return new ReclaimerrCheckResult(false, error: "Enter a valid http(s) Reclaimerr URL and API token.");
        }

        try
        {
            var client = new ReclaimerrClient(_httpClient(), settings.BaseUrl, settings.Token, _nowUtc);
            return await client.CheckAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ReclaimerrCheckResult(false, error: "Timed out connecting to Reclaimerr.");
        }
        catch (HttpRequestException ex)
        {
            return new ReclaimerrCheckResult(false, error: "Could not reach Reclaimerr: " + ex.Message);
        }
        catch (Exception ex)
        {
            return new ReclaimerrCheckResult(false, error: ex.Message);
        }
    }

    private bool IsFresh(ReclaimerrSettings settings, DateTimeOffset now)
    {
        if (settings.CacheMinutes <= 0 || _cachedEntries == null)
        {
            return false;
        }

        return string.Equals(_cachedSignature, settings.Signature, StringComparison.Ordinal) &&
               now - _cachedAt < TimeSpan.FromMinutes(settings.CacheMinutes);
    }
}
