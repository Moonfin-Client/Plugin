using System;
using Moonfin.Notifications;
using Xunit;

namespace Moonfin.Notifications.Tests;

public sealed class KidsAskStoreTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 18, 0, 0, DateTimeKind.Utc);

    private static KidsGrownUp[] GrownUps() =>
    [
        new KidsGrownUp { UserId = "mom", Title = "Mom" },
        new KidsGrownUp { UserId = "tio", Title = "Tio" },
        new KidsGrownUp { UserId = "kid", Title = "Me" },
    ];

    [Fact]
    public void FirstAnswerStands_AndOnlyGrownUpsCanAnswer()
    {
        var store = new KidsAskStore();
        var (ask, fresh) = store.Open("kid", "Mia", GrownUps(), Now);

        Assert.True(fresh);
        Assert.Equal(2, ask.GrownUps.Count);
        Assert.Null(store.Answer(ask.Id, "kid", true, Now));
        Assert.Null(store.Answer(ask.Id, "stranger", true, Now));
        Assert.Null(store.Get(ask.Id, "stranger", Now));

        Assert.Equal("denied", store.Answer(ask.PushRequestId, "tio", false, Now)!.Status);
        var later = store.Answer(ask.Id, "mom", true, Now)!;
        Assert.Equal("denied", later.Status);
        Assert.Equal("Tio", later.AnsweredBy);
        Assert.Equal("denied", store.Get(ask.Id, "kid", Now)!.Status);
    }

    [Fact]
    public void AskingAgainSoon_ReusesTheAsk_AndOldAsksExpire()
    {
        var store = new KidsAskStore();
        var (first, _) = store.Open("kid", "Mia", GrownUps(), Now);
        var (again, fresh) = store.Open("kid", "Mia", GrownUps(), Now.AddSeconds(20));

        Assert.False(fresh);
        Assert.Same(first, again);

        var (next, nextFresh) = store.Open("kid", "Mia", GrownUps(), Now.AddMinutes(2));
        Assert.True(nextFresh);
        Assert.Null(store.Get(first.Id, "kid", Now.AddMinutes(2)));
        Assert.Null(store.Get(next.Id, "kid", Now.AddMinutes(30)));
    }
}
