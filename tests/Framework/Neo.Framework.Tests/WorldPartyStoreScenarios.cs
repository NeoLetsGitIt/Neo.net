// 파티 저장소 · 인스턴스 기록 (M7) — 메모리(Neo.Framework.Tests)와 Redis(Neo.Integration.Tests, 링크한 같은 파일)에서 같이 돈다.
using Neo.World.Entry;
using Neo.World.Party;

namespace Neo.World.Tests;

public abstract class WorldPartyStoreScenarios
{
    protected abstract IWorldPartyStore Store();

    private static WorldParty Party(string id, long version, params string[] users) => new()
    {
        PartyId = id,
        Version = version,
        LeaderId = users[0],
        Members = [.. users.Select(u => new WorldPartyMember(u, u + "@c", u))],
    };

    /// <summary>버전이 같을 때만 쓰고, 다른 파티에 있는 사람은 넣지 않고, 해산은 색인까지 지운다.</summary>
    protected async Task Writes_are_versioned_and_members_cannot_join_two_parties()
    {
        var store = Store();
        var p = $"p{Guid.NewGuid():N}";
        var q = $"q{Guid.NewGuid():N}";
        string U(string name) => $"{name}-{p}";

        Assert.Equal(PartyWriteResult.Ok, await store.WritePartyAsync(Party(p, 1, U("a"), U("b")), 0, [U("a"), U("b")], []));
        Assert.Equal(PartyWriteResult.Conflict, await store.WritePartyAsync(Party(p, 1, U("a"), U("b")), 0, [U("a"), U("b")], [])); // 이미 있다
        Assert.Equal(p, await store.FindPartyAsync(U("b")));
        Assert.Equal([U("a"), U("b")], (await store.GetPartyAsync(p))!.Members.Select(m => m.UserId));

        // 다른 파티가 b 를 데려갈 수 없다
        Assert.Equal(PartyWriteResult.Taken, await store.WritePartyAsync(Party(q, 1, U("c"), U("b")), 0, [U("c"), U("b")], []));
        Assert.Null(await store.FindPartyAsync(U("c")));
        Assert.Null(await store.GetPartyAsync(q));

        // 옛 버전 위에서는 쓰지 못한다 — 새 버전에서 c 를 넣고 b 를 뺀다
        Assert.Equal(PartyWriteResult.Conflict, await store.WritePartyAsync(Party(p, 3, U("a"), U("c")), 2, [U("c")], [U("b")]));
        Assert.Equal(PartyWriteResult.Ok, await store.WritePartyAsync(Party(p, 2, U("a"), U("c")), 1, [U("c")], [U("b")]));
        Assert.Null(await store.FindPartyAsync(U("b")));
        Assert.Equal(p, await store.FindPartyAsync(U("c")));

        // 해산: 버전이 맞을 때만, 색인도
        Assert.False(await store.DeletePartyAsync(p, 1, [U("a"), U("c")]));
        Assert.True(await store.DeletePartyAsync(p, 2, [U("a"), U("c")]));
        Assert.Null(await store.GetPartyAsync(p));
        Assert.Null(await store.FindPartyAsync(U("a")));
    }

    /// <summary>초대는 한 번만 · 수명 안에서만.</summary>
    protected async Task Invites_are_taken_once_and_expire()
    {
        var store = Store();
        var to = $"to-{Guid.NewGuid():N}";
        await store.StoreInviteAsync(to, new WorldPartyInvite("from", "from@c", "From"), TimeSpan.FromSeconds(30));
        Assert.Null(await store.TakeInviteAsync(to, "other@c"));
        Assert.Equal("From", (await store.TakeInviteAsync(to, "from@c"))!.FromName);
        Assert.Null(await store.TakeInviteAsync(to, "from@c"));

        await store.StoreInviteAsync(to, new WorldPartyInvite("from", "from@c", "From"), TimeSpan.FromMilliseconds(200));
        await Task.Delay(500);
        Assert.Null(await store.TakeInviteAsync(to, "from@c"));
    }

    /// <summary>인스턴스 기록: 비었을 때만 · 같은 번호일 때만 바꾸기 · 늘리기 · 지우기, 임대가 끝나면 사라진다.</summary>
    protected async Task Instance_claims_are_compare_and_set_and_expire()
    {
        var store = (IWorldInstanceStore)Store();
        var owner = $"party:{Guid.NewGuid():N}";
        var lease = TimeSpan.FromSeconds(30);

        Assert.Null(await store.GetInstanceAsync(owner, 3));
        Assert.Equal(new WorldInstanceClaim(3, 7, "zone-a"), await store.ClaimInstanceAsync(owner, new WorldInstanceClaim(3, 7, "zone-a"), 0, lease));
        Assert.Equal(7u, (await store.ClaimInstanceAsync(owner, new WorldInstanceClaim(3, 8, "zone-b"), 0, lease))!.Instance); // 먼저 쓴 것
        Assert.Equal(7u, (await store.ClaimInstanceAsync(owner, new WorldInstanceClaim(3, 8, "zone-b"), 5, lease))!.Instance); // 다른 번호를 바꾸려 했다
        Assert.Null(await store.GetInstanceAsync(owner, 4)); // 맵마다 따로

        // 사라진 서버의 7 을 9 로
        Assert.Equal(new WorldInstanceClaim(3, 9, "zone-b"), await store.ClaimInstanceAsync(owner, new WorldInstanceClaim(3, 9, "zone-b"), 7, lease));
        Assert.False(await store.RenewInstanceAsync(owner, 3, 7, lease));
        Assert.True(await store.RenewInstanceAsync(owner, 3, 9, lease));
        await store.ReleaseInstanceAsync(owner, 3, 7); // 다른 번호 — 그대로
        Assert.Equal("zone-b", (await store.GetInstanceAsync(owner, 3))!.ServerId);
        await store.ReleaseInstanceAsync(owner, 3, 9);
        Assert.Null(await store.GetInstanceAsync(owner, 3));

        await store.ClaimInstanceAsync(owner, new WorldInstanceClaim(3, 11, "zone-a"), 0, TimeSpan.FromMilliseconds(200));
        await Task.Delay(500);
        Assert.Null(await store.GetInstanceAsync(owner, 3));
    }
}
