using Xunit;

namespace Moonfin.Downloads.Tests;

// A file counts as saved once a response that finished sent its last byte; the half-hour
// clock before deletion starts then. A browser resuming a paused download asks for the rest.
public class PreparedDownloadDeliveryTests
{
    // The 20-second conversion of the test film: 5,371,635 bytes.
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

    // Review finding on the pull request: the server answers some range requests with the
    // whole file, such as one whose If-Range date is out of date or one asking for two parts,
    // and that whole file never started the clock.
    [Theory]
    [InlineData(null)]
    [InlineData("bytes=0-99")]
    [InlineData("bytes=0-99, 200-299")]
    [InlineData("pages=1-2")]
    public void TheWholeFileDeliversWhateverRangeWasAsked(string? range) =>
        Assert.True(PreparedDownloadDelivery.Delivered(200, range, Length));

    // A range past the end is refused with 416 and no bytes.
    [Fact]
    public void AResponseWithoutTheFileDoesNot() =>
        Assert.False(PreparedDownloadDelivery.Delivered(416, "bytes=6000000-", Length));
}
