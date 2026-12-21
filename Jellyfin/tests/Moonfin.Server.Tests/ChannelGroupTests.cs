using MediaBrowser.Model.Dto;
using Moonfin.LiveTv;
using Xunit;

namespace Moonfin.Tests;

public class ChannelGroupTests
{
    [Fact]
    public void CancelledGuideRequestStopsProjectingChannels()
    {
        using var cancellation = new CancellationTokenSource();
        var result = new ChannelGroupResult();

        IEnumerable<BaseItemDto> Channels()
        {
            yield return new BaseItemDto();
            cancellation.Cancel();
            yield return new BaseItemDto();
        }

        var error = Assert.Throws<OperationCanceledException>(() => result.SetChannels(Channels(), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Empty(result.Channels);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AChannelWithoutAnExternalIdHasNoVerifiedGroups(string? externalId)
    {
        var snapshot = new ChannelGroupSnapshot(Array.Empty<string>());

        Assert.Null(snapshot.GetVerifiedGroups(externalId));
    }

    [Theory]
    [InlineData(256, true)]
    [InlineData(257, false)]
    public void TruncatedGroupsCannotReuseSavedLabels(int labelCount, bool verified)
    {
        const string station = "m3u_news";
        var snapshot = new ChannelGroupSnapshot([station]);
        snapshot.Add("first", station, Enumerable.Range(0, labelCount).Select(i => $"Group {i}"));

        var groups = snapshot.GetVerifiedGroups(station);
        if (verified)
            Assert.Equal(labelCount, Assert.IsType<string[]>(groups).Length);
        else
            Assert.Null(groups);
        Assert.Equal(verified, snapshot.CanReusePreviousGroups(station, null));
    }

    [Fact]
    public async Task AReadFromAnOutdatedRefreshIsDiscarded()
    {
        var reader = new ChannelGroupReader();
        var limit = TimeSpan.FromSeconds(5);
        const string station = "m3u_news";
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = true;
        var read = reader.ReadAsync([station], () => current, async (snapshot, token) =>
        {
            snapshot.Add("first", station, ["News"]);
            entered.SetResult();
            await release.Task.WaitAsync(token);
        }, default);

        try
        {
            await entered.Task.WaitAsync(limit);
            current = false;
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.Null(await read.WaitAsync(limit));
    }

    [Fact]
    public async Task ANewReadCanResolveAPreviousConflict()
    {
        var reader = new ChannelGroupReader();
        const string station = "m3u_news";
        var playlist = Guid.NewGuid();

        Task<ChannelGroupSnapshot?> Read(string secondLabel) =>
            reader.ReadAsync([station], () => true, (snapshot, _) =>
            {
                snapshot.Add("first", station, ["News"], playlist);
                snapshot.Add("second", station, [secondLabel], playlist);
                return Task.CompletedTask;
            }, default);

        var conflicted = Assert.IsType<ChannelGroupSnapshot>(await Read("Sports"));
        Assert.Null(conflicted.GetVerifiedGroups(station));
        Assert.False(conflicted.CanReusePreviousGroups(station, playlist));

        var agreed = Assert.IsType<ChannelGroupSnapshot>(await Read("News"));
        Assert.Equal(["News"], agreed.GetVerifiedGroups(station));
    }

    [Fact]
    public async Task ACancelledTunerReadKeepsTheNextRefreshFromStartingUntilItFinishes()
    {
        var reader = new ChannelGroupReader();
        const string station = "m3u_news";
        var limit = TimeSpan.FromSeconds(5);
        using var cancelled = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = reader.ReadAsync([station], () => true, async (snapshot, _) =>
        {
            entered.SetResult();
            await release.Task;
            snapshot.Add("first", station, ["News"]);
        }, cancelled.Token);

        Task<ChannelGroupSnapshot?> second;
        try
        {
            await entered.Task.WaitAsync(limit);
            cancelled.Cancel();
            second = reader.ReadAsync([station], () => true, (snapshot, _) =>
            {
                snapshot.Add("first", station, ["Sports"]);
                return Task.CompletedTask;
            }, default);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(limit));
        var completed = await second.WaitAsync(limit);
        Assert.NotNull(completed);
        Assert.Equal(["Sports"], Assert.IsType<string[]>(completed.GetVerifiedGroups(station)));
    }
}
