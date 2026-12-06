using Emby.Plugins.Moonfin.Api;
using Xunit;

namespace Emby.Plugins.Moonfin.Tests;

public class CompressedFileResultTests
{
    [Theory]
    [InlineData("gzip, deflate, br, zstd", "br")]
    [InlineData("gzip, deflate", "gzip")]
    [InlineData("GZIP", "gzip")]
    [InlineData("br;q=0, gzip;q=0.5", "gzip")]
    [InlineData("br;q=0,gzip;q=0.0", null)]
    [InlineData("gzip;q=1, br;q=0.1", "br")]
    [InlineData("br;q=oops, gzip", "gzip")]
    [InlineData("*", null)]
    [InlineData("identity", null)]
    [InlineData("zstd", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void PicksBrotliThenGzipThenNothing(string? acceptEncoding, string? expected)
    {
        Assert.Equal(expected, CompressedFileResult.PickEncoding(acceptEncoding));
    }
}
