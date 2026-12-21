using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Moonfin.Seerr;

/// <summary>Checks that an address on the admin page leads to Seerr, so it can be tried before saving.</summary>
public static class SeerrConnectionTest
{
    private const string NotSeerr = "That address answered, but not like a Seerr server.";

    /// <summary>Seerr's version, or what went wrong in words the page can show.</summary>
    public static async Task<(string? Version, string? Error)> RunAsync(
        string? url,
        CancellationToken cancellationToken,
        HttpMessageHandler? handler = null)
    {
        if (url == null)
        {
            return (null, "Enter the Seerr address, like http://192.168.1.10:5055.");
        }

        // Sign-ins don't follow a redirect either, so an address that only works through one fails here too.
        using var client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Moonfin-Server");

        try
        {
            using var response = await client.GetAsync(url + "/api/v1/status", cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status >= 300 && status < 400)
            {
                return (null, "That address redirects to " + (response.Headers.Location?.ToString() ?? "another one") +
                    ". Enter the final address, or let this server past the reverse proxy's login page.");
            }

            if (status == 404)
            {
                return (null, NotSeerr);
            }

            if (!response.IsSuccessStatusCode)
            {
                return (null, $"Seerr answered with status {status}.");
            }

            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            return body.RootElement.ValueKind == JsonValueKind.Object &&
                body.RootElement.TryGetProperty("version", out var version) &&
                version.ValueKind == JsonValueKind.String
                ? (version.GetString(), null)
                : (null, NotSeerr);
        }
        catch (JsonException)
        {
            return (null, NotSeerr);
        }
        catch (HttpRequestException)
        {
            return (null, "Couldn't reach Seerr at that address.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "Seerr didn't answer in time.");
        }
    }
}
