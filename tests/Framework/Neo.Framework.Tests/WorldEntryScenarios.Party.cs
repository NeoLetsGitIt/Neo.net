// 파티 시나리오 (M7) — 메모리 백플레인(Neo.Framework.Tests)과 Redis(Neo.Integration.Tests, 링크한 같은 파일)에서 같이 돈다.
using Microsoft.Extensions.DependencyInjection;
using Neo.World.Chat;
using Neo.World.Entry;
using Neo.World.Party;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Tests;

public abstract partial class WorldEntryScenarios
{
    /// <summary>
    /// 서버 두 대에 걸친 파티: 이름 초대(다른 서버 · 같은 서버) → 수락 → PartyState, 파티장만 초대, 거절 알림,
    /// 파티 채팅(다른 서버의 파티원에게도), 위치 · HP(다른 맵 · 서버의 파티원도), 위임 · 강퇴 · 떠남 → 해산.
    /// </summary>
    protected async Task Party_forms_across_servers_and_routes_chat_vitals_and_leader_changes()
    {
        await StartServerAsync("zone-a", [1]);
        await StartServerAsync("zone-b", [2]);
        var entry = Gateway().GetRequiredService<WorldEntryService>();

        async Task<EntryClient> Enter(string userId, string characterId)
        {
            var grant = await EnterAsync(entry, userId, characterId);
            var client = await ConnectAsync(grant.Port);
            Assert.True((await client.EnterAsync(grant.Ticket)).Ok);
            return client;
        }

        var alice = await Enter("alice", "alice@1"); // 서버 A
        var carol = await Enter("carol", "carol@1"); // 서버 A
        var dana = await Enter("dana", "dana@1");    // 서버 A
        var bob = await Enter("bob", "bob@2");       // 서버 B

        // 파티가 없으면 파티 채팅은 거절
        await alice.SendAsync(new ChatSend { Channel = ChatChannels.Party, Text = "아무도 없나" });
        Assert.Equal(ChatResultCodes.NoParty, (await alice.WaitForAsync<ChatResult>()).Code);

        // 다른 서버의 bob 을 이름으로 (대소문자 무시) — 초대가 bob 에게 간다
        await alice.SendAsync(new PartyInvite { Target = "BOB@2" });
        var invited = await bob.WaitForAsync<PartyInvited>();
        Assert.Equal(("alice@1", "alice@1"), (invited.FromId, invited.FromName));
        Assert.Equal((PartyActions.Invite, PartyResultCodes.Ok, "bob@2"), Result(await alice.WaitForAsync<PartyResult>()));

        // 수락 → 둘 다 PartyState (파티장 alice)
        await bob.SendAsync(new PartyRespond { From = invited.FromId, Accept = true });
        Assert.Equal((PartyActions.Respond, PartyResultCodes.Ok, "alice@1"), Result(await bob.WaitForAsync<PartyResult>()));
        var state = await alice.WaitForAsync<PartyState>(s => s.Members.Count == 2);
        Assert.Equal("alice@1", state.LeaderId);
        Assert.Equal(["alice@1", "bob@2"], state.Members.Select(m => m.Id));
        Assert.Equal(state.PartyId, (await bob.WaitForAsync<PartyState>(s => s.Members.Count == 2)).PartyId);

        // 같은 초대로 두 번 들어갈 수 없다 (초대는 한 번만)
        await bob.SendAsync(new PartyRespond { From = invited.FromId, Accept = true });
        Assert.Equal(PartyResultCodes.NoInvite, (await bob.WaitForAsync<PartyResult>()).Code);

        // 파티장이 아니면 초대할 수 없다 · 없는 이름 · 자기 자신
        await bob.SendAsync(new PartyInvite { Target = "carol@1" });
        Assert.Equal(PartyResultCodes.NotLeader, (await bob.WaitForAsync<PartyResult>()).Code);
        await alice.SendAsync(new PartyInvite { Target = "nobody" });
        Assert.Equal(PartyResultCodes.NotFound, (await alice.WaitForAsync<PartyResult>()).Code);
        await alice.SendAsync(new PartyInvite { Target = "Alice@1" });
        Assert.Equal(PartyResultCodes.Self, (await alice.WaitForAsync<PartyResult>()).Code);

        // 같은 서버의 carol — 수락하면 셋
        await alice.SendAsync(new PartyInvite { Target = "carol@1" });
        await carol.SendAsync(new PartyRespond { From = (await carol.WaitForAsync<PartyInvited>()).FromId, Accept = true });
        Assert.Equal(3, (await bob.WaitForAsync<PartyState>(s => s.Members.Count == 3)).Members.Count);

        // 이미 파티에 있는 사람은 초대할 수 없다 (다른 파티를 만들려는 dana → bob)
        await dana.SendAsync(new PartyInvite { Target = "bob@2" });
        Assert.Equal(PartyResultCodes.AlreadyInParty, (await dana.WaitForAsync<PartyResult>()).Code);

        // 거절 → 초대한 사람에게 알림
        await alice.SendAsync(new PartyInvite { Target = "dana@1" });
        await dana.SendAsync(new PartyRespond { From = (await dana.WaitForAsync<PartyInvited>()).FromId, Accept = false });
        Assert.Equal((PartyActions.Invite, PartyResultCodes.Declined, "dana@1"), Result(await alice.WaitForAsync<PartyResult>(r => r.Code == PartyResultCodes.Declined)));

        // 파티 채팅: 다른 서버의 bob 이 보낸 것이 A 의 둘에게 (보낸 사람에게도)
        await bob.SendAsync(new ChatSend { Channel = ChatChannels.Party, Text = "던전 가자" });
        Assert.Equal("bob@2", (await alice.WaitForAsync<ChatMessage>(m => m.Channel == ChatChannels.Party)).From);
        Assert.Equal("던전 가자", (await carol.WaitForAsync<ChatMessage>(m => m.Channel == ChatChannels.Party)).Text);
        Assert.Equal("던전 가자", (await bob.WaitForAsync<ChatMessage>(m => m.Channel == ChatChannels.Party)).Text);
        Assert.DoesNotContain(dana.Received<ChatMessage>(), m => m.Channel == ChatChannels.Party);

        // 위치 · HP: alice 는 다른 맵(서버 B)의 bob 과 같은 서버의 carol 을 본다 (자기 것은 없다)
        // (서버마다 자기 파티원을 묶어 보낸다 — B 의 bob 과 A 의 carol 은 따로 온다)
        var fromB = await alice.WaitForAsync<PartyVitals>(v => v.Members.Any(m => m.Id == "bob@2"));
        var bobVitals = fromB.Members.Single(m => m.Id == "bob@2");
        Assert.Equal((2, 100, false), (bobVitals.MapId, bobVitals.HpPct, bobVitals.Dead));
        var fromA = await alice.WaitForAsync<PartyVitals>(v => v.Members.Any(m => m.Id == "carol@1"));
        Assert.Equal(1, fromA.Members.Single(m => m.Id == "carol@1").MapId);
        Assert.DoesNotContain(alice.Received<PartyVitals>().SelectMany(v => v.Members), m => m.Id == "alice@1");

        // 위임: bob 이 파티장
        await alice.SendAsync(new PartyPromote { MemberId = "bob@2" });
        Assert.Equal("bob@2", (await carol.WaitForAsync<PartyState>(s => s.LeaderId == "bob@2")).LeaderId);
        await alice.SendAsync(new PartySetLoot { Rule = PartyLootRules.RoundRobin });
        Assert.Equal(PartyResultCodes.NotLeader, (await alice.WaitForAsync<PartyResult>(r => r.Action == PartyActions.LootRule)).Code);
        await bob.SendAsync(new PartySetLoot { Rule = 9 });
        Assert.Equal(PartyResultCodes.InvalidRule, (await bob.WaitForAsync<PartyResult>(r => r.Action == PartyActions.LootRule)).Code);
        await bob.SendAsync(new PartySetLoot { Rule = PartyLootRules.RoundRobin });
        Assert.Equal(PartyLootRules.RoundRobin, (await alice.WaitForAsync<PartyState>(s => s.LootRule == PartyLootRules.RoundRobin)).LootRule);

        // 강퇴: carol 은 빈 PartyState + 알림, 남은 둘은 둘만
        await bob.SendAsync(new PartyKick { MemberId = "carol@1" });
        Assert.Equal(string.Empty, (await carol.WaitForAsync<PartyState>(s => s.PartyId.Length == 0)).PartyId);
        Assert.Equal((PartyActions.Kick, PartyResultCodes.Ok), (await carol.WaitForAsync<PartyResult>(r => r.Action == PartyActions.Kick)).Let(r => (r.Action, r.Code)));
        Assert.Equal(2, (await alice.WaitForAsync<PartyState>(s => s.Members.Count == 2)).Members.Count);

        // 파티장이 떠나면 둘이라 해산 — 남은 alice 도 빈 PartyState
        await bob.SendAsync(new PartyLeave());
        Assert.Equal((PartyActions.Leave, PartyResultCodes.Ok), (await bob.WaitForAsync<PartyResult>(r => r.Action == PartyActions.Leave)).Let(r => (r.Action, r.Code)));
        await alice.WaitForAsync<PartyState>(s => s.PartyId.Length == 0);
        await bob.WaitForAsync<PartyState>(s => s.PartyId.Length == 0);
        await alice.SendAsync(new PartyLeave());
        Assert.Equal(PartyResultCodes.NotInParty, (await alice.WaitForAsync<PartyResult>(r => r.Action == PartyActions.Leave)).Code);
    }

    /// <summary>존 이동(다른 서버) · 재접속 유예로는 파티가 그대로, 유예가 끝나면(로그아웃) 떠난다.</summary>
    protected async Task Party_survives_transfer_and_reconnect_but_not_logout()
    {
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 20 };
        await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.FromSeconds(2), exits: [(1, exit)]);
        await StartServerAsync("zone-b", [2], o => o.ReconnectGrace = TimeSpan.FromSeconds(2));
        var entry = Gateway().GetRequiredService<WorldEntryService>();

        var aliceGrant = await EnterAsync(entry, "alice", "alice@1");
        var alice = await ConnectAsync(aliceGrant.Port);
        var spawn = await alice.EnterAsync(aliceGrant.Ticket);
        var bobGrant = await EnterAsync(entry, "bob", "bob@1");
        var bob = await ConnectAsync(bobGrant.Port);
        Assert.True((await bob.EnterAsync(bobGrant.Ticket)).Ok);

        await alice.SendAsync(new PartyInvite { Target = "bob@1" });
        await bob.SendAsync(new PartyRespond { From = (await bob.WaitForAsync<PartyInvited>()).FromId, Accept = true });
        var partyId = (await alice.WaitForAsync<PartyState>(s => s.Members.Count == 2)).PartyId;

        // alice 가 출구로 다른 서버(B)에 — 들어가면 파티를 다시 받는다
        await alice.SendAsync(new MoveInput { Seq = 1, X = Q16.Encode(64.3f, 0, 128), Z = spawn.Spawn.Z });
        var transfer = await alice.WaitForAsync<Transfer>();
        var moved = await ConnectAsync(transfer.Port);
        Assert.True((await moved.EnterAsync(transfer.Ticket)).Ok);
        Assert.Equal(partyId, (await moved.WaitForAsync<PartyState>()).PartyId);

        // 다른 서버가 된 둘 사이의 채팅
        await bob.SendAsync(new ChatSend { Channel = ChatChannels.Party, Text = "어디야" });
        Assert.Equal("어디야", (await moved.WaitForAsync<ChatMessage>(m => m.Channel == ChatChannels.Party)).Text);

        // bob 이 끊겼다 다시 (유예 안) — 파티 그대로
        bob.Dispose();
        await Task.Delay(300);
        var bobAgain = await EnterAsync(entry, "bob", "bob@1");
        var back = await ConnectAsync(bobAgain.Port);
        Assert.True((await back.EnterAsync(bobAgain.Ticket)).Ok);
        Assert.Equal(2, (await back.WaitForAsync<PartyState>()).Members.Count);

        // 다시 끊고 유예가 끝나면 떠난다 — 둘이었으니 해산
        back.Dispose();
        Assert.Equal(string.Empty, (await moved.WaitForAsync<PartyState>(s => s.PartyId.Length == 0, TimeSpan.FromSeconds(15))).PartyId);
    }

    /// <summary>
    /// 파티 인스턴스 던전: 서버 A(맵 1, 던전 입구) · B(던전 맵 3, 인스턴스 전용).
    /// 파티원이 먼저 가면 LeaderFirst(출구 바깥으로 되돌림), 파티장이 들어가면 B 에 인스턴스가 뜨고, 파티원은 같은 인스턴스로.
    /// 파티 없는 사람은 혼자 쓰는 다른 인스턴스, 레벨 제한 출구는 LevelTooLow. 모두 나가면 비어서 닫히고(기록도), 다음 입장은 새 번호.
    /// </summary>
    protected async Task Party_instance_is_opened_by_the_leader_shared_by_members_and_closed_when_empty()
    {
        var dungeon = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 3, TargetX = 10, TargetZ = 10, Instance = ZoneInstanceMode.Party };
        var deep = new ZoneExit { X = 59.8f, Z = 60, Width = 4, Height = 8, TargetMapId = 3, Instance = ZoneInstanceMode.Solo, MinLevel = 99 };
        await StartServerAsync("zone-a", [1], exits: [(1, dungeon), (1, deep)]);
        var b = await StartServerAsync("zone-b", [3], o => o.RefreshInterval = TimeSpan.FromMilliseconds(200), options: o =>
        {
            var map = o.Zones.First(z => z.MapId == 3);
            map.InstanceOnly = true;
            map.ReturnMapId = 1;
            o.Instances.EmptyTimeout = TimeSpan.Zero;
        });
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();

        async Task<(EntryClient Client, EnterResult Entered)> Enter(string userId)
        {
            var grant = await EnterAsync(entry, userId, userId + "@1");
            var client = await ConnectAsync(grant.Port);
            var entered = await client.EnterAsync(grant.Ticket);
            Assert.True(entered.Ok);
            return (client, entered);
        }

        var (alice, aliceAt) = await Enter("alice");
        var (bob, bobAt) = await Enter("bob");
        var (carol, carolAt) = await Enter("carol");
        await alice.SendAsync(new PartyInvite { Target = "bob@1" });
        await bob.SendAsync(new PartyRespond { From = (await bob.WaitForAsync<PartyInvited>()).FromId, Accept = true });
        await alice.WaitForAsync<PartyState>(s => s.Members.Count == 2);

        static MoveInput Step(ushort seq, float x, EnterResult at) => new() { Seq = seq, X = Q16.Encode(x, 0, 128), Z = at.Spawn.Z };

        // 파티원이 먼저 — 거절, 출구 바로 바깥(A 의 맵 1)으로 되돌린다
        await bob.SendAsync(Step(1, 64.3f, bobAt));
        Assert.Equal((PartyActions.Instance, PartyResultCodes.LeaderFirst), (await bob.WaitForAsync<PartyResult>(r => r.Action == PartyActions.Instance)).Let(r => (r.Action, r.Code)));
        Assert.Equal(1, (await bob.WaitForAsync<ZoneInfo>(z => z.MapId == 1 && bob.Received<ZoneInfo>().Count() > 1)).MapId);
        Assert.Empty(bob.Received<Transfer>());

        // 레벨 제한 출구
        await carol.SendAsync(Step(1, 63.7f, carolAt));
        Assert.Equal(PartyResultCodes.LevelTooLow, (await carol.WaitForAsync<PartyResult>(r => r.Action == PartyActions.Instance)).Code);

        // 파티장 → B 에 새 인스턴스
        await alice.SendAsync(Step(1, 64.3f, aliceAt));
        var aliceTransfer = await alice.WaitForAsync<Transfer>();
        Assert.Equal((3, 0), (aliceTransfer.MapId, aliceTransfer.Channel));
        Assert.NotEqual(0u, aliceTransfer.Instance);
        var aliceIn = await ConnectAsync(aliceTransfer.Port);
        Assert.True((await aliceIn.EnterAsync(aliceTransfer.Ticket)).Ok);
        Assert.Equal(aliceTransfer.Instance, (await aliceIn.WaitForAsync<ZoneInfo>()).Instance);

        // 파티원은 같은 인스턴스로 (출구 바깥에서 다시 걸어 들어간다)
        await bob.SendAsync(Step(2, 64.3f, bobAt));
        var bobTransfer = await bob.WaitForAsync<Transfer>();
        Assert.Equal(aliceTransfer.Instance, bobTransfer.Instance);
        var bobIn = await ConnectAsync(bobTransfer.Port);
        Assert.True((await bobIn.EnterAsync(bobTransfer.Ticket)).Ok);
        await aliceIn.WaitForAsync<AoiUpdate>(u => u.Appear.Count > 0); // 같은 존 — 서로 보인다

        // 파티가 없는 사람은 혼자 쓰는 다른 인스턴스
        carol.Dispose();
        (carol, carolAt) = await Enter("carol");
        await carol.SendAsync(Step(1, 64.3f, carolAt));
        var carolTransfer = await carol.WaitForAsync<Transfer>();
        Assert.NotEqual(aliceTransfer.Instance, carolTransfer.Instance);
        var carolIn = await ConnectAsync(carolTransfer.Port);
        Assert.True((await carolIn.EnterAsync(carolTransfer.Ticket)).Ok);
        Assert.Equal(2, Host(b).InstanceCount);

        // 파티가 모두 나가면 (유예 없음) 비어서 닫힌다 — carol 의 것은 남는다
        aliceIn.Dispose();
        bobIn.Dispose();
        await WaitUntilAsync(() => Task.FromResult(Host(b).InstanceCount == 1), TimeSpan.FromSeconds(10));

        // 던전은 퇴장이 끝나기 전에 닫힐 수 있다 — 세션 잠금까지 풀려야 유예 중인 캐릭터의 서버(던전)로 돌아가지 않는다
        await WaitUntilAsync(async () => await gateway.GetRequiredService<IWorldSessionStore>().GetAsync("alice") is null, TimeSpan.FromSeconds(10));

        // 다시 들어오면 (인스턴스 밖 — 돌아갈 맵 1 에서) 파티장이 새 인스턴스를 연다
        var (again, againAt) = await Enter("alice");
        Assert.Equal(1, (await again.WaitForAsync<ZoneInfo>()).MapId);
        await again.SendAsync(Step(1, 64.3f, againAt));
        var reopened = await again.WaitForAsync<Transfer>();
        Assert.NotEqual(aliceTransfer.Instance, reopened.Instance);
        Assert.NotEqual(carolTransfer.Instance, reopened.Instance);
    }

    private static (byte Action, byte Code, string Name) Result(PartyResult r) => (r.Action, r.Code, r.Name);
}

internal static class PartyTestExtensions
{
    public static TResult Let<T, TResult>(this T value, Func<T, TResult> map) => map(value);
}
