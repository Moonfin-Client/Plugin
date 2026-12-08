using MediaBrowser.Model.Dto;
using Moonfin.LiveTv;
using Xunit;

namespace Moonfin.Tests;

public class ChannelGroupTests
{
    private static ChannelGroupResult View(ChannelGroupSnapshot snapshot, params (string Id, string ExternalId)[] channels)
    {
        var result = new ChannelGroupResult();
        snapshot.AddVisibleChannelsTo(result, channels);
        return result;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AChannelWithoutAnExternalIdIsUnresolved(string? externalId)
    {
        var snapshot = new ChannelGroupSnapshot(Array.Empty<string>());
        var result = View(snapshot, ("viewer-channel", externalId!));

        Assert.True(result.Partial);
        Assert.Empty(result.Groups);
        Assert.Equal(["viewer-channel"], result.UnresolvedChannelIds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void TruncatedGroupsCannotResolveAStationConflict(int historyLimit)
    {
        const string station = "same";
        var known = new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);
        var conflict = new ChannelGroupSnapshot([station]);
        conflict.Add("A", station, ["Sports"]);
        conflict.Add("B", station, ["News"]);
        var overflow = conflict.UpdateConflicts(known, limit: historyLimit);
        Assert.Equal(historyLimit == 0, overflow);

        var truncated = new ChannelGroupSnapshot([station]);
        truncated.Add("A", station, Enumerable.Range(0, 257).Select(i => $"Group {i}"));
        truncated.UpdateConflicts(known, overflow, limit: historyLimit);
        var partial = View(truncated, ("visible", station));
        Assert.True(partial.Partial);
        Assert.Empty(partial.Groups);
        Assert.Equal(historyLimit, known.Count);

        var complete = new ChannelGroupSnapshot([station]);
        complete.Add("A", station, ["News"]);
        complete.UpdateConflicts(known, overflow, limit: historyLimit);
        var recovered = View(complete, ("visible", station));
        Assert.False(recovered.Partial);
        Assert.Equal(["News"], recovered.Groups["visible"]);
        Assert.Empty(known);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimedOutM3uReadRetainsGroupsOnlyForTheCurrentImport(bool importChanged)
    {
        var reader = new ChannelGroupReader();
        var limit = TimeSpan.FromSeconds(5);
        string[] visible = ["m3u_first", "m3u_second"];
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var viewer = new CancellationTokenSource();
        var current = true;
        var reads = 0;
        async Task Read(ChannelGroupSnapshot snapshot, CancellationToken token)
        {
            reads++;
            snapshot.Add("first", visible[0], ["News"]);
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            snapshot.Add("second", visible[1], ["Sports"]);
        }

        var first = reader.GetAsync(visible, (1, 1), () => current, Read, viewer.Token,
            reuseVerifiedImport: true, sourceCompletionToken: CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(limit);
            viewer.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(viewer.Token));
            Assert.False(first.IsCompleted);
            current = !importChanged;
        }
        finally
        {
            release.TrySetResult();
        }

        var completed = await first.WaitAsync(limit);
        Assert.Equal(!importChanged, completed.HasVerifiedGroups);
        var next = await reader.GetAsync(visible, importChanged ? (2, 2) : (1, 1), () => true, Read,
            default, reuseVerifiedImport: true, sourceCompletionToken: CancellationToken.None).WaitAsync(limit);
        var result = View(next, ("first", visible[0]), ("second", visible[1]));
        Assert.False(result.Partial);
        Assert.Equal(["News"], result.Groups["first"]);
        Assert.Equal(["Sports"], result.Groups["second"]);
        Assert.Equal(importChanged ? 2 : 1, reads);
    }

    [Fact]
    public async Task WaitingViewersCanShareALargePartialReadWithoutPreventingARetry()
    {
        var reader = new ChannelGroupReader();
        var verified = Enumerable.Range(0, 60_000).Select(i => $"m3u_{i}").ToArray();
        var visible = verified.Append("m3u_offline").ToArray();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        async Task Read(ChannelGroupSnapshot snapshot, CancellationToken token)
        {
            reads++;
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            foreach (var id in verified) snapshot.Add("local", id, null);
            snapshot.MissingTuner = true;
        }

        Task<ChannelGroupSnapshot> Request() => reader.GetAsync(visible, (1, 1), () => true, Read, default, reuseVerifiedImport: true);
        var first = Request();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiting = Request();
        release.SetResult();

        var results = await Task.WhenAll(first, waiting);
        Assert.Same(results[0], results[1]);
        Assert.Equal(1, reads);
        Assert.False((await Request()).HasVerifiedGroups);
        Assert.Equal(2, reads);
    }
}
