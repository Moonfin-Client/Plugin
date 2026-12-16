using System.IO;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Moonfin.Themes.Tests;

public class ThemeUploadTests
{
    [Fact]
    public async Task Read_CountsOuterWhitespaceTowardsTheByteLimit()
    {
        var bytes = Encoding.UTF8.GetBytes("{}".PadRight(ThemeUpload.MaxBytes) + "\n");
        Assert.NotNull(await ThemeUpload.ReadAsync(new MemoryStream(bytes, 0, ThemeUpload.MaxBytes)));
        Assert.Null(await ThemeUpload.ReadAsync(new MemoryStream(bytes)));
    }
}
