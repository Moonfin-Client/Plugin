using Xunit;

namespace Moonfin.Downloads.Tests;

// A file counts as saved once a response that finished sent its last byte; the half-hour
// clock before deletion starts then. A browser resuming a paused download asks for the rest.
public class PreparedDownloadDeliveryTests
{
    // The 20-second conversion of the test film: 5,371,635 bytes.
    private const long Length = 5_371_635;

    [Theory]
    [InlineData(null)]
    [InlineData("bytes=1310720-")]
    [InlineData("bytes=4000000-5371634")]
    [InlineData("bytes=-1000")]
    [InlineData("bytes=0-99, 5371000-")]
    public void ARequestForTheWholeFileOrItsEndReachesTheEnd(string? range) =>
        Assert.True(PreparedDownloadDelivery.ReachesEnd(range, Length));

    [Theory]
    [InlineData("bytes=0-1310719")]
    [InlineData("bytes=0-99, 200-299")]
    public void ARequestForAnEarlierPartDoesNot(string range) =>
        Assert.False(PreparedDownloadDelivery.ReachesEnd(range, Length));

    // The server answers a header it cannot read with the whole file.
    [Fact]
    public void AnUnreadableRangeIsAnsweredWithTheWholeFile() =>
        Assert.True(PreparedDownloadDelivery.ReachesEnd("pages=1-2", Length));
}
