using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Moonfin.Tmdb;
using Xunit;

namespace Moonfin.Tmdb.Tests;

public class TmdbKeyTestTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.Unauthorized, "TMDB didn't accept that key.")]
    [InlineData((HttpStatusCode)429, "TMDB rate limit reached. Try again later.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "TMDB returned status 503.")]
    public async Task SaysHowTmdbTookTheKey(HttpStatusCode status, string? expected)
    {
        Assert.Equal(expected, await RunAsync(" v3key ", () => new HttpResponseMessage(status)));
    }

    [Fact]
    public async Task SignsTheRequestWithTheTrimmedKey()
    {
        string? signedWith = null;
        using var client = new HttpClient(new FakeHandler(() => new HttpResponseMessage(HttpStatusCode.OK)));

        await TmdbKeyTest.RunAsync(client, " v3key ", (_, key) => signedWith = key, CancellationToken.None);

        Assert.Equal("v3key", signedWith);
    }

    [Fact]
    public async Task CoversNoKeyAndNoAnswer()
    {
        Assert.Equal("Enter a TMDB API key or v4 token.", await RunAsync("  ", () => throw new InvalidOperationException()));
        Assert.Equal("Couldn't reach TMDB.", await RunAsync("v3key", () => throw new HttpRequestException("refused")));
        Assert.Equal("TMDB didn't answer in time.", await RunAsync("v3key", () => throw new TaskCanceledException()));
    }

    private static async Task<string?> RunAsync(string? key, Func<HttpResponseMessage> answer)
    {
        using var client = new HttpClient(new FakeHandler(answer));
        return await TmdbKeyTest.RunAsync(client, key, (_, _) => { }, CancellationToken.None);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _answer;

        public FakeHandler(Func<HttpResponseMessage> answer) => _answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_answer());
    }
}
