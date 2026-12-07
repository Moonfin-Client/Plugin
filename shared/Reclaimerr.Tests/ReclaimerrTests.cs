using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Moonfin.Reclaimerr;
using Xunit;

namespace Moonfin.Reclaimerr.Tests;

public class ReclaimerrTests
{
    private static readonly DateTimeOffset FixedNow = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Settings_ValidatesUrlAndToken()
    {
        Assert.Null(ReclaimerrSettings.From(false, "http://reclaimerr:8000", "tok"));
        Assert.Null(ReclaimerrSettings.From(true, "ftp://reclaimerr:8000", "tok"));
        Assert.Null(ReclaimerrSettings.From(true, "http://reclaimerr:8000?a=1", "tok"));
        Assert.Null(ReclaimerrSettings.From(true, "http://reclaimerr:8000", "tok with space"));
        Assert.Null(ReclaimerrSettings.From(true, "http://reclaimerr:8000", "  "));

        var ok = ReclaimerrSettings.From(true, " https://reclaimerr.example.com/app/ ", " secret-token ", cacheMinutes: 9999);
        Assert.NotNull(ok);
        Assert.Equal("https://reclaimerr.example.com/app", ok!.BaseUrl);
        Assert.Equal("secret-token", ok.Token);
        Assert.Equal(1440, ok.CacheMinutes);
    }

    [Fact]
    public void Parser_ParsesLeavingSoonAndMergesCandidatesOrderedByDeadline()
    {
        const string leavingSoonJson = """
        {
          "items": [
            {
              "id": "sched_1",
              "source_type": "scheduled_deletion",
              "title": "Dune",
              "media_type": "movie",
              "delete_at": "2026-12-12T02:00:00Z",
              "size_bytes": 21474836480,
              "rule_name": "Unwatched 90 days",
              "scope": {
                "tmdb_id": 438631,
                "media_server_item_id": "jellyfin://11111111-1111-1111-1111-111111111111"
              }
            },
            {
              "id": "cand_urgent",
              "source_type": "cleanup_candidate",
              "title": "The Expanse",
              "media_type": "season",
              "season_number": 2,
              "delete_at": "2026-12-07T23:00:00Z",
              "size_bytes": 5000000000,
              "tmdb_id": 63639,
              "tvdb_id": 280619,
              "media_server_items": [
                { "server_type": "plex", "item_id": "4242" }
              ]
            },
            {
              "id": "protected_one",
              "title": "Protected Movie",
              "media_type": "movie",
              "is_protected": true,
              "tmdb_id": 999999
            }
          ],
          "total": 3,
          "page": 1,
          "pages": 1
        }
        """;

        const string candidatesJson = """
        {
          "candidates": [
            {
              "title": "Dune",
              "media_type": "movie",
              "tmdb_id": 438631,
              "rule_name": "Duplicate candidate"
            },
            {
              "title": "Alpha Movie",
              "media_type": "movie",
              "tmdb_id": 12345,
              "rule_name": "Low rating",
              "size_bytes": 4000000000
            }
          ]
        }
        """;

        using var leavingDoc = JsonDocument.Parse(leavingSoonJson);
        using var candDoc = JsonDocument.Parse(candidatesJson);

        var leaving = ReclaimerrParser.ParsePage(leavingDoc.RootElement, FixedNow, defaultCandidate: false, 1, 200);
        var cands = ReclaimerrParser.ParsePage(candDoc.RootElement, FixedNow, defaultCandidate: true, 1, 200);

        Assert.False(leaving.HasMore);
        Assert.Equal(2, leaving.Items.Count); // Protected Movie skipped

        var merged = ReclaimerrParser.MergeAndSort(leaving.Items, cands.Items, FixedNow);
        Assert.Equal(3, merged.Count);

        // 1st: The Expanse (leaving today => 0 days)
        Assert.Equal("The Expanse", merged[0].Title);
        Assert.Equal(ReclaimerrEntry.MediaTypeSeries, merged[0].MediaType);
        Assert.Equal(ReclaimerrEntry.StatusScheduled, merged[0].Status);
        Assert.Equal(0, merged[0].DaysRemaining);
        Assert.Equal("S02", merged[0].Scope);
        Assert.Contains("4242", merged[0].ItemIdsForServer("plex"));

        // 2nd: Dune (5 days, deduplicated with candidate)
        Assert.Equal("Dune", merged[1].Title);
        Assert.Equal(ReclaimerrEntry.MediaTypeMovie, merged[1].MediaType);
        Assert.Equal(ReclaimerrEntry.StatusScheduled, merged[1].Status);
        Assert.Equal(5, merged[1].DaysRemaining);
        Assert.Equal("Unwatched 90 days", merged[1].RuleName);
        Assert.Contains("11111111-1111-1111-1111-111111111111", merged[1].ItemIdsForServer("jellyfin"));

        // 3rd: Alpha Movie (unscheduled candidate)
        Assert.Equal("Alpha Movie", merged[2].Title);
        Assert.Equal(ReclaimerrEntry.StatusCandidate, merged[2].Status);
        Assert.Null(merged[2].DaysRemaining);
        Assert.Equal("Low rating", merged[2].RuleName);
    }

    [Fact]
    public async Task Client_FallsBackToCandidatesWhenLeavingSoonReturns404()
    {
        var seenPaths = new List<string>();
        var handler = new FakeHandler(req =>
        {
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal("my-token", req.Headers.Authorization?.Parameter);
            seenPaths.Add(req.RequestUri!.AbsolutePath);

            if (req.RequestUri.AbsolutePath == "/api/v1/leaving-soon")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (req.RequestUri.AbsolutePath == "/api/v1/candidates")
            {
                return JsonResponse("""{"items":[{"title":"Fallback Film","media_type":"movie","tmdb_id":777}]}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var client = new ReclaimerrClient(http, "http://reclaimerr:8000", "my-token", () => FixedNow);

        var items = await client.LoadAsync(includeCandidates: false, CancellationToken.None);

        Assert.Equal(new[] { "/api/v1/leaving-soon", "/api/v1/candidates" }, seenPaths);
        Assert.Single(items);
        Assert.Equal("Fallback Film", items[0].Title);
        Assert.Equal(ReclaimerrEntry.StatusCandidate, items[0].Status);
    }

    [Fact]
    public async Task Source_CachesBySignatureAndRefreshesWhenInvalidated()
    {
        var calls = 0;
        var now = FixedNow;
        var includeCandidates = true;
        var source = new ReclaimerrSource(
            () => ReclaimerrSettings.From(true, "http://reclaimerr:8000", "tok", cacheMinutes: 5, includeCandidates: includeCandidates),
            () => new HttpClient(),
            () => now,
            (_, _) =>
            {
                calls++;
                return Task.FromResult(new List<ReclaimerrEntry>());
            });

        await source.GetEntriesAsync(CancellationToken.None);
        await source.GetEntriesAsync(CancellationToken.None);
        Assert.Equal(1, calls);

        // Changing includeCandidates changes signature and invalidates cache.
        includeCandidates = false;
        await source.GetEntriesAsync(CancellationToken.None);
        Assert.Equal(2, calls);

        // Advancing past TTL triggers refresh.
        now = now.AddMinutes(6);
        await source.GetEntriesAsync(CancellationToken.None);
        Assert.Equal(3, calls);

        source.Invalidate();
        await source.GetEntriesAsync(CancellationToken.None);
        Assert.Equal(4, calls);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
