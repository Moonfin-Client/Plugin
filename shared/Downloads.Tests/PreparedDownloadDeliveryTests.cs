using Xunit;

namespace Moonfin.Downloads.Tests;

public class PreparedDownloadDeliveryTests
{
    private const long Length = 5_371_635;

    [Theory]
    [InlineData("bytes=1310720-")]
    [InlineData("bytes=4000000-5371634")]
    [InlineData("bytes=-1000")]
    public void APartThatRunsToTheEndDelivers(string range) =>
        Assert.True(PreparedDownloadDelivery.Delivered(206, range, Length));

    [Fact]
    public void AnEarlierPartDoesNot() =>
        Assert.False(PreparedDownloadDelivery.Delivered(206, "bytes=0-1310719", Length));

    [Theory]
    [InlineData(null)]
    [InlineData("bytes=0-99")]
    [InlineData("bytes=0-99, 200-299")]
    [InlineData("pages=1-2")]
    public void TheWholeFileDeliversWhateverRangeWasAsked(string? range) =>
        Assert.True(PreparedDownloadDelivery.Delivered(200, range, Length));

    [Fact]
    public void AResponseWithoutTheFileDoesNot() =>
        Assert.False(PreparedDownloadDelivery.Delivered(416, "bytes=6000000-", Length));
}
