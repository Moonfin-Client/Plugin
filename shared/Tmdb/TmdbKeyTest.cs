using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Tmdb;

/// <summary>Checks a TMDB key from the admin page, so it can be tried before saving.</summary>
public static class TmdbKeyTest
{
    /// <summary>
    /// What's wrong with the key in words the page can show, or null when TMDB takes it. applyAuth puts
    /// the key on the request the way the server's own TMDB calls do.
    /// </summary>
    public static async Task<string?> RunAsync(
        HttpClient client,
        string? key,
        Action<HttpRequestMessage, string> applyAuth,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "Enter a TMDB API key or v4 token.";
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.themoviedb.org/3/configuration");
            applyAuth(request, key!.Trim());
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            return response.IsSuccessStatusCode ? null
                : status == 401 ? "TMDB didn't accept that key."
                : status == 429 ? "TMDB rate limit reached. Try again later."
                : $"TMDB returned status {status}.";
        }
        catch (HttpRequestException)
        {
            return "Couldn't reach TMDB.";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "TMDB didn't answer in time.";
        }
    }
}
