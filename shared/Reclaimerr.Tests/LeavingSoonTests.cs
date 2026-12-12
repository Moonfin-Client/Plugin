using System.Net;
using System.Text;
using System.Text.Json;
using Moonfin.Reclaimerr;
using Xunit;
using static Moonfin.Reclaimerr.Tests.ReclaimerrTests;

namespace Moonfin.Reclaimerr.Tests;

/// <summary>
/// The row, item, Keep and delete request answers both plugins give, with Emby's item numbers:
/// what a user can't see is never listed, kept or requested.
/// </summary>
public class LeavingSoonTests
{
    private static readonly Guid UserId = new("11111111-2222-3333-4444-555555555555");

    private readonly List<string> _warnings = new();
    private FakeReclaimerr _handler = null!;

    // Only what changes something in Reclaimerr, so reading doesn't count.
    private IEnumerable<Sent> Posts => _handler.Requests.Where(r => r.Method == HttpMethod.Post);

    private int PendingScans => _handler.Requests.Count(r => r.Url.Contains("/api/v1/delete-requests?"));

    [Fact]
    public async Task TheRowListsOnlyWhatTheUserCanSeeUnderTheServersItemNumbers()
    {
        var row = await Leaving().RowAsync(Settings(), Viewer("10"), CancellationToken.None);

        Assert.Equal("card 10", Assert.Single(row.Items));
        var entry = Assert.Single(row.Schedule);
        Assert.Equal("10", entry.ItemId);
        Assert.True(entry.CanKeep);
    }

    [Fact]
    public async Task TheRowIsEmptyWithoutAConnectionOrAUser()
    {
        Assert.Empty((await Leaving().RowAsync(null, Viewer("10"), CancellationToken.None)).Items);
        Assert.Empty((await Leaving().RowAsync(Settings(), null, CancellationToken.None)).Items);
        Assert.Empty(_handler.Requests);
    }

    [Theory]
    [InlineData("20")]
    [InlineData("30")]
    [InlineData(null)]
    public async Task AnItemTheUserCannotSeeAnswersLikeOneThatIsNotThere(string? itemId)
    {
        var leaving = Leaving();
        var viewer = Viewer("10");
        var settings = Settings(allowDeleteRequests: true);

        var item = await leaving.ItemAsync(settings, viewer, itemId, CancellationToken.None);
        var keep = await leaving.KeepAsync(settings, viewer, itemId, CancellationToken.None);
        var delete = await leaving.RequestDeleteAsync(settings, viewer, itemId, null, CancellationToken.None);

        Assert.False(item.Leaving);
        Assert.Null(item.LeavingAt);
        Assert.False(item.CanKeep);
        Assert.False(item.CanRequestDelete);
        Assert.Equal((404, "Item not found"), (keep.Status, keep.Body.Error));
        Assert.Equal((404, "Item not found"), (delete.Status, delete.Body.Error));
        Assert.Empty(_handler.Requests);
    }

    [Theory]
    [InlineData(false, 403, false)]
    [InlineData(true, 200, true)]
    public async Task OnlyAnAdminKeepsWhenTheAdminSaysSo(bool isAdmin, int status, bool canKeep)
    {
        var leaving = Leaving();
        var viewer = Viewer("10") with { IsAdmin = isAdmin };
        var settings = Settings(keepAdminsOnly: true);

        Assert.Equal(canKeep, Assert.Single((await leaving.RowAsync(settings, viewer, CancellationToken.None)).Schedule).CanKeep);
        Assert.Equal(canKeep, (await leaving.ItemAsync(settings, viewer, "10", CancellationToken.None)).CanKeep);
        var keep = await leaving.KeepAsync(settings, viewer, "10", CancellationToken.None);

        Assert.Equal(status, keep.Status);
        Assert.Equal(isAdmin, keep.Body.Success);
        Assert.Equal(isAdmin ? 1 : 0, Posts.Count());
    }

    [Fact]
    public async Task KeepNamesTheUserAndAVisibleItemThatIsNotLeavingIsNotFound()
    {
        var leaving = Leaving();
        var viewer = Viewer("10", "40");

        var kept = await leaving.KeepAsync(Settings(), viewer, "10", CancellationToken.None);
        var other = await leaving.KeepAsync(Settings(), viewer, "40", CancellationToken.None);

        Assert.Equal(Now.AddDays(30), kept.Body.KeptUntil);
        Assert.Contains("Kept in Moonfin by sam", Assert.Single(Posts).Body);
        Assert.Equal((404, "This item is not leaving"), (other.Status, other.Body.Error));
    }

    [Fact]
    public async Task DeleteRequestsAreOffUntilTheAdminTurnsThemOn()
    {
        var leaving = Leaving();

        var item = await leaving.ItemAsync(Settings(), Viewer("10"), "10", CancellationToken.None);
        var delete = await leaving.RequestDeleteAsync(Settings(), Viewer("10"), "10", null, CancellationToken.None);

        Assert.True(item.Leaving);
        Assert.False(item.CanRequestDelete);
        Assert.Equal((403, "Delete requests are turned off"), (delete.Status, delete.Body.Error));
        Assert.Equal(0, PendingScans);
        Assert.Empty(Posts);
    }

    [Fact]
    public async Task ADeleteRequestNamesTheEmbyItemAndTheCallingUser()
    {
        var delete = await Leaving().RequestDeleteAsync(Settings(allowDeleteRequests: true), Viewer("10"), "10", "Seen it", CancellationToken.None);

        Assert.Equal(200, delete.Status);
        Assert.True(delete.Body.Success);
        var post = Assert.Single(Posts);
        Assert.Equal(BaseUrl + "/api/v1/delete-requests", post.Url);
        using var body = JsonDocument.Parse(post.Body!);
        var root = body.RootElement;
        Assert.Equal("10", root.GetProperty("source_item_id").GetString());
        Assert.Equal("movie", root.GetProperty("media_type").GetString());
        Assert.Equal("emby", root.GetProperty("requester").GetProperty("source_service").GetString());
        Assert.Equal("11111111222233334444555555555555", root.GetProperty("requester").GetProperty("source_user_id").GetString());
    }

    [Fact]
    public async Task AWaitingRequestHidesTheButtonForItsUserOnlyAndOneScanServesEveryItem()
    {
        var leaving = Leaving(pending: new[] { PendingRequest("10", UserId.ToString("N"), "emby"), PendingRequest("20", UserId.ToString("N"), "emby") });
        var settings = Settings(allowDeleteRequests: true);

        Assert.False((await leaving.ItemAsync(settings, Viewer("10"), "10", CancellationToken.None)).CanRequestDelete);
        Assert.True((await leaving.ItemAsync(settings, Viewer("40"), "40", CancellationToken.None)).CanRequestDelete);
        Assert.True((await leaving.ItemAsync(settings, Viewer("10") with { UserId = Guid.NewGuid() }, "10", CancellationToken.None)).CanRequestDelete);
        Assert.Equal(1, PendingScans);
    }

    [Fact]
    public async Task ARequestDropsTheCachedWaitingRequests()
    {
        var pending = new List<object>();
        var leaving = Leaving(pending, onPost: _ =>
        {
            pending.Add(PendingRequest("10", UserId.ToString("N"), "emby"));
            return new HttpResponseMessage(HttpStatusCode.Created);
        });
        var settings = Settings(allowDeleteRequests: true);

        Assert.True((await leaving.ItemAsync(settings, Viewer("10"), "10", CancellationToken.None)).CanRequestDelete);
        Assert.Equal(200, (await leaving.RequestDeleteAsync(settings, Viewer("10"), "10", null, CancellationToken.None)).Status);
        Assert.False((await leaving.ItemAsync(settings, Viewer("10"), "10", CancellationToken.None)).CanRequestDelete);
        Assert.Equal(2, PendingScans);
    }

    [Fact]
    public async Task ATokenThatCannotReadRequestsStillOffersTheRequestAndLogsOnce()
    {
        var leaving = Leaving(pendingStatus: HttpStatusCode.Forbidden);
        var settings = Settings(allowDeleteRequests: true);

        Assert.True((await leaving.ItemAsync(settings, Viewer("10"), "10", CancellationToken.None)).CanRequestDelete);
        Assert.True((await leaving.ItemAsync(settings, Viewer("10"), "10", CancellationToken.None)).CanRequestDelete);

        var warning = Assert.Single(_warnings);
        Assert.Contains("403", warning);
        Assert.DoesNotContain(Key, warning);
    }

    [Theory]
    [InlineData("50", false, 5, 404)]
    [InlineData("10", true, 1001, 400)]
    public async Task ADeleteRequestThatMayNotBeMadeIsNeverSent(string itemId, bool allowed, int reasonLength, int status)
    {
        var delete = await Leaving().RequestDeleteAsync(Settings(allowDeleteRequests: allowed), Viewer("10"), itemId, new string('x', reasonLength), CancellationToken.None);

        Assert.Equal(status, delete.Status);
        Assert.Empty(Posts);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 502, "doesn't know this user or title yet. Sign in to Reclaimerr once")]
    [InlineData(HttpStatusCode.Forbidden, 403, "didn't allow")]
    [InlineData(HttpStatusCode.BadRequest, 502, "already be waiting")]
    [InlineData(HttpStatusCode.Conflict, 502, "more than one")]
    [InlineData(HttpStatusCode.Unauthorized, 502, "did not confirm")]
    [InlineData(HttpStatusCode.InternalServerError, 502, "did not confirm")]
    [InlineData(HttpStatusCode.Redirect, 502, "did not confirm")]
    public async Task ARefusedDeleteRequestIsSentOnceAndExplainedInOurOwnWords(HttpStatusCode upstream, int status, string says)
    {
        var leaving = Leaving(onPost: _ => new HttpResponseMessage(upstream)
        {
            Content = new StringContent("{\"detail\":\"upstream-internals\"}", Encoding.UTF8, "application/json")
        });

        var delete = await leaving.RequestDeleteAsync(Settings(allowDeleteRequests: true), Viewer("10"), "10", null, CancellationToken.None);

        Assert.Equal(status, delete.Status);
        Assert.False(delete.Body.Success);
        Assert.Contains(says, delete.Body.Error);
        Assert.DoesNotContain("upstream-internals", delete.Body.Error);
        Assert.Single(Posts);
    }

    [Fact]
    public async Task AFailureIsSentOnceAndLoggedWithoutTheToken()
    {
        var leaving = Leaving(onPost: _ => throw new HttpRequestException("connection reset"));

        var keep = await leaving.KeepAsync(Settings(), Viewer("10"), "10", CancellationToken.None);
        var delete = await leaving.RequestDeleteAsync(Settings(allowDeleteRequests: true), Viewer("10"), "10", null, CancellationToken.None);

        Assert.Equal(502, keep.Status);
        Assert.Equal((502, "Reclaimerr did not confirm the delete request"), (delete.Status, delete.Body.Error));
        Assert.Equal(2, Posts.Count());
        Assert.Equal(2, _warnings.Count);
        Assert.All(_warnings, warning => Assert.DoesNotContain(Key, warning));
    }

    private ReclaimerrLeavingSoon Leaving(
        IEnumerable<object>? pending = null,
        HttpStatusCode pendingStatus = HttpStatusCode.OK,
        Func<HttpRequestMessage, HttpResponseMessage>? onPost = null)
    {
        var server = ReclaimerrTests.Server(new[] { Entry(1, "movie", 1, service: "emby", itemId: "10"), Entry(2, "movie", 2, service: "emby", itemId: "20") }, pending: pending, onPost: onPost);
        _handler = new FakeReclaimerr(request => pendingStatus != HttpStatusCode.OK && request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/v1/delete-requests"
            ? new HttpResponseMessage(pendingStatus)
            : server.Respond(request));
        return new ReclaimerrLeavingSoon(() => new HttpClient(_handler), "emby", _warnings.Add, () => Now);
    }

    /// <summary>Sees only the movies named, whether or not they are leaving.</summary>
    private static LeavingSoonViewer Viewer(params string[] visible) =>
        new(UserId, "sam", false, ids => ids.Where(visible.Contains).ToDictionary(id => id, id => (MediaType: (string?)"movie", Card: (Func<object>)(() => "card " + id))));
}
