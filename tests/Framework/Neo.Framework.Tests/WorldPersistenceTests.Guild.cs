using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Chat;
using Neo.World.Entry;
using Neo.World.Guild;
using Neo.World.Protocol;
using Neo.World.Tests;

namespace Neo.Framework.Tests;

/// <summary>
/// 길드 (M9) — 실제 존 서버 두 대 · SQLite 길드 저장소 · 원장. 길드는 DB 에, 금고 골드는 원장(소유자 guild:{ID})에 —
/// 서버 여러 대에 걸친 초대 · 채팅 · 접속 상태, 등급별 권한, 동시 수락 · 동시 꺼내기, 응답을 잃은 원장 작업.
/// </summary>
public sealed partial class WorldPersistenceTests
{
    private static async Task<CharacterRecord> CreateOnMapAsync(ServiceProvider gateway, string userId, string name, int mapId)
    {
        var result = await gateway.GetRequiredService<ICharacterStore>().CreateAsync(userId, name, mapId, -1, -1, 5);
        Assert.True(result.IsSuccess, result.Error?.Code);
        return result.Value!;
    }

    private static async Task<GuildResult> GuildResultAsync(EntryClient client, byte action)
        => await client.WaitForAsync<GuildResult>(r => r.Action == action);

    private static async Task<byte> GuildCodeAsync(EntryClient client, byte action) => (await GuildResultAsync(client, action)).Code;

    /// <summary>초대 → 수락 (둘 다 결과를 받아 둔다).</summary>
    private static async Task JoinAsync(EntryClient inviter, EntryClient invitee, string inviteeName)
    {
        await inviter.SendAsync(new GuildInvite { Target = inviteeName });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(inviter, GuildActions.Invite));
        var invited = await invitee.WaitForAsync<GuildInvited>();
        await invitee.SendAsync(new GuildRespond { GuildId = invited.GuildId, Accept = true });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(invitee, GuildActions.Respond));
    }

    private static Func<GuildState, bool> HasMembers(int count) => s => s.Members.Count == count;

    [Fact]
    public async Task Guild_lifecycle_across_two_zone_servers_with_ranks_chat_presence_and_bank()
    {
        _world = o => o.Guild.CreateCost = 100;
        var a = await StartServerAsync("zone-a", [1]);
        var b = await StartServerAsync("zone-b", [2], o => o.ReconnectGrace = TimeSpan.FromMilliseconds(200));
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");           // zone-a
        var bo = await CreateOnMapAsync(gateway, "bo", "Bo", 2);      // zone-b
        var cy = await CreateAsync(gateway, "cy", "Cy");              // zone-a
        await SeedAsync(gateway, pia.CharacterId, 250);
        await SeedAsync(gateway, bo.CharacterId, 50);
        await SeedAsync(gateway, cy.CharacterId, 110);
        var changes = new ConcurrentQueue<byte>();
        Host(a).GuildChanged += (_, action) => changes.Enqueue(action);
        var p = await TraderAsync(gateway, "pia", pia);
        var q = await TraderAsync(gateway, "bo", bo);
        var c = await TraderAsync(gateway, "cy", cy);
        Assert.True(Host(b).TryGetPlayer("bo", out _));

        // 만들기: 이름 규칙 · 비용 모자람 · 성공(원장에서 100) · 이름 고유(대소문자 무시) · 이미 길드에
        await p.SendAsync(new GuildCreate { Name = " x" });
        Assert.Equal(GuildResultCodes.InvalidName, await GuildCodeAsync(p, GuildActions.Create));
        await q.SendAsync(new GuildCreate { Name = "Poor" });
        Assert.Equal(GuildResultCodes.NotEnoughGold, await GuildCodeAsync(q, GuildActions.Create));
        await p.SendAsync(new GuildCreate { Name = "Lions 길드" });
        Assert.Equal((GuildResultCodes.Ok, "Lions 길드"), (await GuildResultAsync(p, GuildActions.Create)).Let(r => (r.Code, r.Name)));
        var state = await p.WaitForAsync<GuildState>(HasMembers(1));
        var guildId = state.GuildId;
        Assert.Equal(("Lions 길드", GuildRanks.Master, true, 0u), (state.Name, state.Members[0].Rank, state.Members[0].Online, state.Bank));
        Assert.Equal(150u, (await p.WaitForAsync<Inventory>(i => i.Gold == 150)).Gold);
        Assert.Equal(150, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold"));
        await c.SendAsync(new GuildCreate { Name = "LIONS 길드" });
        Assert.Equal(GuildResultCodes.NameTaken, await GuildCodeAsync(c, GuildActions.Create));
        Assert.Equal(110, await Ledger(gateway).GetBalanceAsync(cy.CharacterId, AssetKinds.Currency, "gold")); // 이름을 못 잡으면 비용도 없다
        await p.SendAsync(new GuildCreate { Name = "Second" });
        Assert.Equal(GuildResultCodes.AlreadyInGuild, await GuildCodeAsync(p, GuildActions.Create));

        // 초대: 자기 · 없는 이름 · 다른 서버의 캐릭터 (백플레인으로 묻는다) → 수락 → 양쪽 서버의 길드원 모두 GuildState
        await p.SendAsync(new GuildInvite { Target = "PIA" });
        Assert.Equal(GuildResultCodes.Self, await GuildCodeAsync(p, GuildActions.Invite));
        await p.SendAsync(new GuildInvite { Target = "nobody" });
        Assert.Equal(GuildResultCodes.NotFound, await GuildCodeAsync(p, GuildActions.Invite));
        await c.SendAsync(new GuildInvite { Target = "bo" });
        Assert.Equal(GuildResultCodes.NotInGuild, await GuildCodeAsync(c, GuildActions.Invite));
        await p.SendAsync(new GuildInvite { Target = "bo" });
        Assert.Equal((GuildResultCodes.Ok, "Bo"), (await GuildResultAsync(p, GuildActions.Invite)).Let(r => (r.Code, r.Name)));
        var invited = await q.WaitForAsync<GuildInvited>();
        Assert.Equal((guildId, "Lions 길드", "Pia"), (invited.GuildId, invited.GuildName, invited.FromName));
        await q.SendAsync(new GuildRespond { GuildId = "other", Accept = true });
        Assert.Equal(GuildResultCodes.NoInvite, await GuildCodeAsync(q, GuildActions.Respond));
        await q.SendAsync(new GuildRespond { GuildId = guildId, Accept = true });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(q, GuildActions.Respond));
        var two = await p.WaitForAsync<GuildState>(HasMembers(2));
        Assert.Equal([(pia.CharacterId, GuildRanks.Master, true), (bo.CharacterId, GuildRanks.Member, true)], two.Members.Select(m => (m.Id, m.Rank, m.Online)));
        Assert.Equal(guildId, (await q.WaitForAsync<GuildState>(HasMembers(2))).GuildId);
        Assert.Equal(guildId, await gateway.GetRequiredService<IWorldGuildStore>().FindAsync(bo.CharacterId));

        // 거절은 초대한 사람에게 알린다 · 길드원은 초대 권한이 없다 (기본 간부 이상)
        await p.SendAsync(new GuildInvite { Target = "cy" });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(p, GuildActions.Invite));
        await c.SendAsync(new GuildRespond { GuildId = (await c.WaitForAsync<GuildInvited>()).GuildId, Accept = false });
        Assert.Equal((GuildResultCodes.Declined, "Cy"), (await GuildResultAsync(p, GuildActions.Invite)).Let(r => (r.Code, r.Name)));
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(c, GuildActions.Respond)); // 거절했다
        await c.SendAsync(new GuildRespond { GuildId = guildId, Accept = true });
        Assert.Equal(GuildResultCodes.NoInvite, await GuildCodeAsync(c, GuildActions.Respond)); // 한 번만
        await q.SendAsync(new GuildInvite { Target = "cy" });
        Assert.Equal(GuildResultCodes.NoPermission, await GuildCodeAsync(q, GuildActions.Invite));

        // 길드 채팅 — 다른 서버의 길드원에게도, 길드가 없으면 거절
        await q.SendAsync(new ChatSend { Channel = ChatChannels.Guild, Text = "안녕 길드" });
        var heard = await p.WaitForAsync<ChatMessage>(m => m.Channel == ChatChannels.Guild);
        Assert.Equal(("Bo", "안녕 길드"), (heard.From, heard.Text));
        await c.SendAsync(new ChatSend { Channel = ChatChannels.Guild, Text = "나도" });
        Assert.Equal(ChatResultCodes.NoGuild, (await c.WaitForAsync<ChatResult>()).Code);
        Assert.DoesNotContain(c.Received<ChatMessage>(), m => m.Channel == ChatChannels.Guild);

        // 금고: 넣기는 누구나 (캐릭터 → 길드 한 작업), 모두에게 GuildBank. 꺼내기는 간부 이상
        await q.SendAsync(new GuildDeposit { Gold = 0 });
        Assert.Equal(GuildResultCodes.InvalidAmount, await GuildCodeAsync(q, GuildActions.Deposit));
        await q.SendAsync(new GuildDeposit { Gold = 51 });
        Assert.Equal(GuildResultCodes.NotEnoughGold, await GuildCodeAsync(q, GuildActions.Deposit));
        await q.SendAsync(new GuildDeposit { Gold = 30 });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(q, GuildActions.Deposit));
        Assert.Equal((30u, "Bo", 30), (await p.WaitForAsync<GuildBank>()).Let(g => (g.Gold, g.By, g.Delta)));
        Assert.Equal(30u, (await q.WaitForAsync<GuildBank>()).Gold);
        Assert.Equal(20u, (await q.WaitForAsync<Inventory>(i => i.Gold == 20)).Gold);
        await q.SendAsync(new GuildWithdraw { Gold = 5 });
        Assert.Equal(GuildResultCodes.NoPermission, await GuildCodeAsync(q, GuildActions.Withdraw));

        // 등급: 길드장만 · 간부/길드원만 → 간부는 꺼낼 수 있다, 금고보다 많이는 못
        await q.SendAsync(new GuildSetRank { MemberId = pia.CharacterId, Rank = GuildRanks.Member });
        Assert.Equal(GuildResultCodes.NoPermission, await GuildCodeAsync(q, GuildActions.SetRank));
        await p.SendAsync(new GuildSetRank { MemberId = bo.CharacterId, Rank = GuildRanks.Master });
        Assert.Equal(GuildResultCodes.InvalidRank, await GuildCodeAsync(p, GuildActions.SetRank));
        await p.SendAsync(new GuildSetRank { MemberId = bo.CharacterId, Rank = GuildRanks.Officer });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(p, GuildActions.SetRank));
        await q.WaitForAsync<GuildState>(s => s.Members.Any(m => m.Id == bo.CharacterId && m.Rank == GuildRanks.Officer));
        await q.SendAsync(new GuildWithdraw { Gold = 31 });
        Assert.Equal(GuildResultCodes.NotEnoughGold, await GuildCodeAsync(q, GuildActions.Withdraw));
        await q.SendAsync(new GuildWithdraw { Gold = 10 });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(q, GuildActions.Withdraw));
        Assert.Equal((20u, -10), (await p.WaitForAsync<GuildBank>()).Let(g => (g.Gold, g.Delta)));
        Assert.Equal(30u, (await q.WaitForAsync<Inventory>(i => i.Gold == 30)).Gold);
        Assert.Equal(20, await Ledger(gateway).GetBalanceAsync(WorldGuild.BankOwner(guildId), AssetKinds.Currency, "gold"));

        // 길드장은 혼자가 아니면 떠날 수 없고, 금고가 차 있으면 해산할 수 없다 · 간부는 길드장을 내보낼 수 없다
        await p.SendAsync(new GuildLeave());
        Assert.Equal(GuildResultCodes.MasterMustTransfer, await GuildCodeAsync(p, GuildActions.Leave));
        await p.SendAsync(new GuildDisband());
        Assert.Equal(GuildResultCodes.BankNotEmpty, await GuildCodeAsync(p, GuildActions.Disband));
        await q.SendAsync(new GuildKick { MemberId = pia.CharacterId });
        Assert.Equal(GuildResultCodes.NoPermission, await GuildCodeAsync(q, GuildActions.Kick));

        // 접속 상태: bo 가 끊겨 유예가 끝나면 퇴장 → pia 에게 GuildPresence(false), 다시 들어오면 (true) · GuildState
        q.Dispose();
        Assert.False((await p.WaitForAsync<GuildPresence>(g => g.Id == bo.CharacterId)).Online);
        q = await EnterWorldAsync(gateway, "bo", bo.CharacterId);
        Assert.True((await p.WaitForAsync<GuildPresence>(g => g.Id == bo.CharacterId)).Online);
        var back = await q.WaitForAsync<GuildState>(HasMembers(2));
        Assert.Equal(20u, back.Bank);
        Assert.All(back.Members, m => Assert.True(m.Online));

        // 길드원이 있는 캐릭터는 지울 수 없다 (게이트웨이 — 접속 안 한 캐릭터라도)
        var dee = await CreateAsync(gateway, "dee", "Dee");
        Assert.Equal(GuildCreateResult.Created, await gateway.GetRequiredService<IWorldGuildStore>().CreateAsync(new WorldGuild
        {
            GuildId = Guid.NewGuid().ToString("N"), Name = "Dee 길드", Version = 1,
            Members = [new WorldGuildMember(dee.CharacterId, "dee", "Dee", GuildRanks.Master)],
        }));
        Assert.Equal(WorldCharacterErrors.InGuild, (await gateway.GetRequiredService<WorldCharacterService>().DeleteAsync("dee", dee.CharacterId)).Error.Code);

        // 넘기기 → 이전 길드장은 간부, 새 길드장(다른 서버)이 이전 길드장을 내보낸다 → 빈 GuildState
        await p.SendAsync(new GuildTransfer { MemberId = bo.CharacterId });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(p, GuildActions.Transfer));
        var handed = await q.WaitForAsync<GuildState>(s => s.Members.Any(m => m.Id == bo.CharacterId && m.Rank == GuildRanks.Master));
        Assert.Equal(GuildRanks.Officer, handed.Members.Single(m => m.Id == pia.CharacterId).Rank);
        await q.SendAsync(new GuildKick { MemberId = pia.CharacterId });
        Assert.Equal((GuildResultCodes.Ok, "Pia"), (await GuildResultAsync(q, GuildActions.Kick)).Let(r => (r.Code, r.Name)));
        await p.WaitForAsync<GuildState>(s => s.GuildId.Length == 0);
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(p, GuildActions.Kick)); // 내보내졌다는 알림
        await q.WaitForAsync<GuildState>(HasMembers(1));
        await p.SendAsync(new ChatSend { Channel = ChatChannels.Guild, Text = "아직?" });
        Assert.Equal(ChatResultCodes.NoGuild, (await p.WaitForAsync<ChatResult>()).Code);

        // 해산: 금고를 비우고 → 길드가 지워지고 이름이 풀린다
        await q.SendAsync(new GuildWithdraw { Gold = 20 });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(q, GuildActions.Withdraw));
        await q.SendAsync(new GuildDisband());
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(q, GuildActions.Disband));
        await q.WaitForAsync<GuildState>(s => s.GuildId.Length == 0);
        Assert.Null(await gateway.GetRequiredService<IWorldGuildStore>().GetAsync(guildId));
        Assert.Null(await gateway.GetRequiredService<IWorldGuildStore>().FindAsync(bo.CharacterId));
        Assert.Equal(50, await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Currency, "gold")); // 넣은 30 · 꺼낸 10 + 20
        Assert.Equal([GuildActions.Create, GuildActions.SetRank, GuildActions.Transfer], changes); // zone-a 가 쓴 것만 (수락 · 강퇴 · 해산은 zone-b)

        // 금고 원장 기록: 사유 world.guild, 참조 = 캐릭터:동작:요청 (한 번만)
        var entries = (await Ledger(gateway).GetLedgerAsync(bo.CharacterId)).Entries.Where(e => e.Reason == WorldLedgerReasons.Guild).ToList();
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Matches($"^{bo.CharacterId}:guild-(deposit|withdraw):[0-9a-f]{{32}}$", e.ReferenceId));
    }

    [Fact]
    public async Task Guild_concurrent_accepts_respect_capacity_concurrent_withdrawals_never_overdraw_and_a_lost_ledger_reply_deposits_once()
    {
        _world = o =>
        {
            o.Guild.CreateCost = 0;
            o.Guild.MaxMembers = 3;
        };
        var hook = _ledgerHook = new LedgerHook { Reason = WorldLedgerReasons.Guild };
        var server = await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var heroes = new List<CharacterRecord>();
        var clients = new List<EntryClient>();
        foreach (var name in new[] { "Ma", "Ob", "Oc", "Xd", "Xe" })
        {
            var hero = await CreateAsync(gateway, name.ToLowerInvariant(), name);
            await SeedAsync(gateway, hero.CharacterId, 40);
            heroes.Add(hero);
            clients.Add(await TraderAsync(gateway, name.ToLowerInvariant(), hero));
        }

        var master = clients[0];
        await master.SendAsync(new GuildCreate { Name = "Few" });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(master, GuildActions.Create));
        var guildId = (await master.WaitForAsync<GuildState>(HasMembers(1))).GuildId;
        Assert.Equal(0, hook.Calls); // 무료 — 원장 작업 없음

        // 넷을 초대해 두고 동시에 수락 — 정원 3 (길드장 포함): 둘만 들어온다
        foreach (var name in new[] { "ob", "oc", "xd", "xe" })
        {
            await master.SendAsync(new GuildInvite { Target = name });
            Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(master, GuildActions.Invite));
        }

        var invites = await Task.WhenAll(clients.Skip(1).Select(cl => cl.WaitForAsync<GuildInvited>()));
        await Task.WhenAll(clients.Skip(1).Select(cl => cl.SendAsync(new GuildRespond { GuildId = guildId, Accept = true })));
        var codes = await Task.WhenAll(clients.Skip(1).Select(cl => GuildCodeAsync(cl, GuildActions.Respond)));
        Assert.Equal(2, codes.Count(code => code == GuildResultCodes.Ok));
        Assert.Equal(2, codes.Count(code => code == GuildResultCodes.Full));
        var stored = (await gateway.GetRequiredService<IWorldGuildStore>().GetAsync(guildId))!;
        Assert.Equal(3, stored.Members.Count);
        Assert.Equal(3, stored.Version);
        var joined = stored.Members.Where(m => m.Rank == GuildRanks.Member).Select(m => heroes.FindIndex(h => h.CharacterId == m.CharacterId)).ToArray();

        // 응답을 잃은 넣기: 원장에는 반영됐다 → 같은 참조로 다시 → 한 번만
        hook.LoseNextReply = true;
        await master.SendAsync(new GuildDeposit { Gold = 40 });
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(master, GuildActions.Deposit));
        Assert.Equal(2, hook.Calls);
        Assert.Equal(40u, (await master.WaitForAsync<GuildBank>()).Gold);
        Assert.Equal(0, await Ledger(gateway).GetBalanceAsync(heroes[0].CharacterId, AssetKinds.Currency, "gold"));
        Assert.Equal(40, await Ledger(gateway).GetBalanceAsync(WorldGuild.BankOwner(guildId), AssetKinds.Currency, "gold"));

        // 간부 둘이 동시에 30 씩 — 금고 40: 하나만 된다 (원장 잔액이 정본, 0 아래로 가지 않는다)
        foreach (var index in joined)
        {
            await master.SendAsync(new GuildSetRank { MemberId = heroes[index].CharacterId, Rank = GuildRanks.Officer });
            Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(master, GuildActions.SetRank));
            await clients[index].WaitForAsync<GuildState>(s => s.Members.Any(m => m.Id == heroes[index].CharacterId && m.Rank == GuildRanks.Officer));
        }

        await Task.WhenAll(joined.Select(i => clients[i].SendAsync(new GuildWithdraw { Gold = 30 })));
        var withdrawn = await Task.WhenAll(joined.Select(i => GuildCodeAsync(clients[i], GuildActions.Withdraw)));
        Assert.Equal([GuildResultCodes.Ok, GuildResultCodes.NotEnoughGold], withdrawn.Order());
        Assert.Equal(10, await Ledger(gateway).GetBalanceAsync(WorldGuild.BankOwner(guildId), AssetKinds.Currency, "gold"));
        Assert.Equal(110, (await Task.WhenAll(joined.Select(i => Ledger(gateway).GetBalanceAsync(heroes[i].CharacterId, AssetKinds.Currency, "gold")))).Sum());

        // 동시에 떠나고 · 내보내도 버전 충돌을 다시 시도해 둘 다 반영된다
        var leaver = joined[0];
        var kicked = joined[1];
        await Task.WhenAll(
            clients[leaver].SendAsync(new GuildLeave()),
            master.SendAsync(new GuildKick { MemberId = heroes[kicked].CharacterId }));
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(clients[leaver], GuildActions.Leave));
        Assert.Equal(GuildResultCodes.Ok, await GuildCodeAsync(master, GuildActions.Kick));
        await master.WaitForAsync<GuildState>(HasMembers(1));
        Assert.Single((await gateway.GetRequiredService<IWorldGuildStore>().GetAsync(guildId))!.Members);
        GC.KeepAlive(invites);
        GC.KeepAlive(server);
    }
}
