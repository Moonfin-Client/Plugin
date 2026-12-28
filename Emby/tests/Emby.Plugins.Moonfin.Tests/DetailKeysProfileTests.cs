using System.Text.Json;
using Emby.Plugins.Moonfin.Models;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

/// <summary>
/// Details and library settings the apps sync under these keys. The profile keeps no unknown
/// keys, so each one needs a property or it never reaches the other apps.
/// </summary>
public sealed class DetailKeysProfileTests
{
    [Fact]
    public void TheFieldsSurviveARoundTrip()
    {
        const string sent = "{\"personalRatingIntervals\":21,\"detailShowFullDate\":true," +
            "\"hideDetailsMediaDescriptionMovie\":true,\"hideDetailsMediaDescriptionShow\":false," +
            "\"hideDetailsMediaDescriptionSeason\":true,\"hideDetailsMediaDescriptionEpisode\":false," +
            "\"hideDetailsMediaDescriptionBoxSet\":true,\"minimalistEpisodeDetails\":true," +
            "\"keepNavbarInLibraries\":true,\"detailOriginalTitleMode\":\"subtitle\"," +
            "\"libraryOriginalTitleMode\":\"parentheses\",\"mediaBarSortOrder\":\"releaseDateDesc\"}";

        var json = JsonSerializer.Serialize(JsonSerializer.Deserialize<MoonfinSettingsProfile>(sent));

        foreach (var pair in JsonDocument.Parse(sent).RootElement.EnumerateObject())
        {
            Assert.Contains("\"" + pair.Name + "\":" + pair.Value.GetRawText(), json);
        }
    }
}
