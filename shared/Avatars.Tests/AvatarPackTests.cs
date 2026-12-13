using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Moonfin.Avatars.Tests;

public class AvatarPackTests
{
    private static string[] Ids()
    {
        using var doc = JsonDocument.Parse(AvatarPack.Manifest);
        return doc.RootElement.GetProperty("avatars").EnumerateArray()
            .Select(a => a.GetProperty("id").GetString()!).ToArray();
    }

    [Fact]
    public void TheManifestListsPeopleThenAnimals()
    {
        using var doc = JsonDocument.Parse(AvatarPack.Manifest);
        Assert.Equal("1", doc.RootElement.GetProperty("version").GetString());
        var groups = doc.RootElement.GetProperty("avatars").EnumerateArray()
            .Select(a => a.GetProperty("group").GetString()).ToArray();
        Assert.Equal(185, groups.Length);
        Assert.Equal(Enumerable.Repeat("people", 140).Concat(Enumerable.Repeat("animals", 45)), groups);
        Assert.Equal(185, Ids().Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void EveryListedAvatarHasAWebpAndAPngThumb()
    {
        foreach (var id in Ids())
        {
            var full = AvatarPack.Full(id);
            Assert.NotNull(full);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(full!, 0, 4));
            Assert.Equal("WEBP", Encoding.ASCII.GetString(full, 8, 4));

            var thumb = AvatarPack.Thumb(id);
            Assert.NotNull(thumb);
            Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, thumb!.Take(4));
        }
    }

    [Fact]
    public void Base64IsTheFullPictureOnOneLine()
    {
        var bytes = AvatarPack.Base64("avatar-001");
        Assert.NotNull(bytes);
        var text = Encoding.ASCII.GetString(bytes!);
        Assert.DoesNotContain('\n', text);
        Assert.Equal(AvatarPack.Full("avatar-001"), Convert.FromBase64String(text));
        Assert.Same(bytes, AvatarPack.Base64("avatar-001"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("avatar-000")]
    [InlineData("avatar-186")]
    [InlineData("AVATAR-001")]
    [InlineData(" avatar-001")]
    [InlineData("avatar-001.webp")]
    [InlineData("../avatars")]
    [InlineData("full.avatar-001")]
    [InlineData("avatars.json")]
    public void OnlyAnExactManifestIdFindsAPicture(string? id)
    {
        Assert.Null(AvatarPack.Full(id));
        Assert.Null(AvatarPack.Thumb(id));
        Assert.Null(AvatarPack.Base64(id));
    }
}
