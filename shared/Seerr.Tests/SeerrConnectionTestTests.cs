using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Moonfin.Seerr;
using Xunit;

namespace Moonfin.Seerr.Tests;

public class SeerrConnectionTestTests
{
    private const string NotSeerr = "That address answered, but not like a Seerr server.";

    [Fact]
    public async Task ReturnsTheVersionFromTheStatusPage()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{\"version\":\"3.2.0\",\"commitTag\":\"local\"}");

        var (version, error) = await SeerrConnectionTest.RunAsync("http://seerr.test:5055/sub", CancellationToken.None, handler);

        Assert.Equal("3.2.0", version);
        Assert.Null(error);
        Assert.Equal("http://seerr.test:5055/sub/api/v1/status", handler.Url);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "<html>sign in</html>", NotSeerr)]
    [InlineData(HttpStatusCode.OK, "[]", NotSeerr)]
    [InlineData(HttpStatusCode.OK, "{\"version\":4}", NotSeerr)]
    [InlineData(HttpStatusCode.NotFound, "", NotSeerr)]
    [InlineData(HttpStatusCode.BadGateway, "", "Seerr answered with status 502.")]
    public async Task SaysWhatIsWrongWithTheAnswer(HttpStatusCode status, string body, string expected)
    {
        var (version, error) = await SeerrConnectionTest.RunAsync("http://seerr.test", CancellationToken.None, new FakeHandler(status, body));

        Assert.Null(version);
        Assert.Equal(expected, error);
    }

    [Fact]
    public async Task NamesTheAddressARedirectPointsTo()
    {
        var handler = new FakeHandler(HttpStatusCode.Found, "", "https://login.test/");

        var (_, error) = await SeerrConnectionTest.RunAsync("http://seerr.test", CancellationToken.None, handler);

        Assert.Contains("redirects to https://login.test/", error);
    }

    [Fact]
    public async Task CoversNoAddressAndNoAnswer()
    {
        Assert.Contains("Enter the Seerr address", (await SeerrConnectionTest.RunAsync(null, CancellationToken.None)).Error);

        var unreachable = new FakeHandler(new HttpRequestException("refused"));
        Assert.Equal("Couldn't reach Seerr at that address.", (await SeerrConnectionTest.RunAsync("http://seerr.test", CancellationToken.None, unreachable)).Error);

        var slow = new FakeHandler(new TaskCanceledException());
        Assert.Equal("Seerr didn't answer in time.", (await SeerrConnectionTest.RunAsync("http://seerr.test", CancellationToken.None, slow)).Error);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _answer;

        public FakeHandler(HttpStatusCode status, string body, string? location = null) => _answer = () =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            if (location != null)
            {
                response.Headers.Location = new Uri(location);
            }

            return response;
        };

        public FakeHandler(Exception failure) => _answer = () => throw failure;

        public string? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri!.ToString();
            return Task.FromResult(_answer());
        }
    }
}
