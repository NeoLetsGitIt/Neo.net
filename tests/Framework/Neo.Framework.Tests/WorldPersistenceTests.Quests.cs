using System.Collections.Concurrent;
using Neo.Economy.Contracts;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Protocol;
using Neo.World.Quest;
using Neo.World.Tests;
using Neo.World.Trade;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>
/// 퀘스트 (M8) — 실제 존 서버 · SQLite 원장. 진행은 캐릭터 진행(JSON 열)에, 반납은 원장 작업 하나(모은 아이템을 내고 보상을 받는다, 참조 ID 로 한 번만).
/// </summary>
public sealed partial class WorldPersistenceTests
{
    private const ushort Elder = 1;
    private const ushort Scout = 2;
    private const ushort Wolves = 1;
    private const ushort Report = 2;
    private const ushort Stones = 3;

    /// <summary>NPC 둘 (장로 64,64 · 정찰병 64,68), 몬스터 1 (HP 1, 돌을 떨군다), 퀘스트 셋.</summary>
    private void QuestWorld(Action<WorldOptions>? more = null) => _world = o =>
    {
        o.Combat.Items.Add(new ItemDefinition { Id = Sword, Name = "검", Slot = EquipSlots.Weapon, Attack = 10 });
        o.Combat.Items.Add(new ItemDefinition { Id = Stone, Name = "돌" });
        o.Combat.Monsters.Add(new MonsterDefinition
        {
            Id = 1, MaxHp = 1, AggroRadius = 0, Exp = 0, RespawnSeconds = 1,
            Drops = { new MonsterDrop { Item = Stone } },
        });
        var zone = o.Zones[0];
        zone.SpawnX = 64;
        zone.SpawnZ = 64;
        zone.Monsters.Add(new ZoneMonsterSpawn { Type = 1, X = 65, Z = 64, Radius = 0 });
        o.Trade.CheckInterval = TimeSpan.FromMilliseconds(100);

        var quests = o.Quests;
        quests.TalkRange = 3;
        quests.Npcs.Add(new QuestNpcDefinition { Id = Elder, Name = "장로", MapId = 1, X = 64, Z = 64 });
        quests.Npcs.Add(new QuestNpcDefinition { Id = Scout, Name = "정찰병", MapId = 1, X = 64, Z = 68 });
        quests.Quests.Add(new QuestDefinition
        {
            Id = Wolves, Name = "늑대 사냥", Giver = Elder,
            Objectives = { new QuestObjective { Kind = QuestObjectiveKinds.Kill, Target = 1, Count = 2 }, new QuestObjective { Kind = QuestObjectiveKinds.Collect, Target = Stone, Count = 2 } },
            Reward = new QuestReward { Exp = 150, Gold = 30, Items = { new QuestRewardItem { Item = Sword, Count = 1 } } },
        });
        quests.Quests.Add(new QuestDefinition
        {
            Id = Report, Name = "보고", Giver = Elder, TurnIn = Scout, MinLevel = 2, Requires = { Wolves },
            Objectives = { new QuestObjective { Kind = QuestObjectiveKinds.Talk, Target = Scout } },
            Reward = new QuestReward { Gold = 5 },
        });
        quests.Quests.Add(new QuestDefinition
        {
            Id = Stones, Name = "돌 모으기", Giver = Elder, Repeatable = true,
            Objectives = { new QuestObjective { Kind = QuestObjectiveKinds.Collect, Target = Stone, Count = 2 } },
            Reward = new QuestReward { Gold = 1, Items = { new QuestRewardItem { Item = Sword, Count = 1 } } },
        });
        more?.Invoke(o);
    };

    private static async Task<byte> QuestResultAsync(EntryClient client, byte action, ushort questId = 0)
        => (await client.WaitForAsync<QuestResult>(r => r.Action == action && r.QuestId == questId)).Code;

    private static async Task<QuestDialog> TalkAsync(EntryClient client, ushort npcId)
    {
        await client.SendAsync(new QuestTalk { NpcId = npcId });
        var dialog = await client.WaitForAsync<QuestDialog>(d => d.NpcId == npcId);
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(client, QuestActions.Talk));
        return dialog;
    }

    [Fact]
    public async Task Quests_track_kills_drops_and_talks_persist_across_reentry_and_turn_in_pays_through_the_ledger()
    {
        QuestWorld();
        var server = await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.Zero);
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "rex", "Rex");
        var completed = new ConcurrentQueue<(string, ushort)>();
        Host(server).QuestCompleted += (user, quest) => completed.Enqueue((user, quest));
        var client = await EnterWorldAsync(gateway, "rex", hero.CharacterId);

        // 입장: 정의 전체 · 빈 퀘스트 목록
        var catalog = await client.WaitForAsync<QuestCatalog>();
        Assert.Equal([Wolves, Report, Stones], catalog.Quests.Select(q => q.Id));
        Assert.Equal((Scout, (ushort)2), catalog.Quests[1].Let(q => (q.TurnIn, q.MinLevel)));
        Assert.Equal(4, catalog.Objectives.Count);
        Assert.Equal([(Wolves, Sword, 1u), (Stones, Sword, 1u)], catalog.Rewards.Select(r => (r.QuestId, r.ItemId, r.Count)));
        Assert.Equal([("장로", (ushort)64, (ushort)64), ("정찰병", (ushort)64, (ushort)68)], catalog.Npcs.Select(n => (n.Name, n.X, n.Z)));
        var log = await client.WaitForAsync<QuestLog>();
        Assert.Empty(log.Active);
        Assert.Empty(log.Completed);

        // 받을 수 없는 것: 모르는 퀘스트 · 레벨이 낮다 (선행보다 먼저) · 멀리 있는 NPC
        await client.SendAsync(new QuestAccept { QuestId = 99 });
        Assert.Equal(QuestResultCodes.UnknownQuest, await QuestResultAsync(client, QuestActions.Accept, 99));
        await client.SendAsync(new QuestAccept { QuestId = Report });
        Assert.Equal(QuestResultCodes.LevelTooLow, await QuestResultAsync(client, QuestActions.Accept, Report));
        await client.SendAsync(new QuestTalk { NpcId = 99 });
        Assert.Equal(QuestResultCodes.UnknownNpc, await QuestResultAsync(client, QuestActions.Talk));
        await client.SendAsync(new QuestTalk { NpcId = Scout });
        Assert.Equal(QuestResultCodes.TooFar, await QuestResultAsync(client, QuestActions.Talk));

        // 장로: 받을 수 있는 것만 보인다
        var dialog = await TalkAsync(client, Elder);
        Assert.Equal([Wolves, Stones], dialog.Offers);
        Assert.Empty(dialog.TurnIns);

        await client.SendAsync(new QuestAccept { QuestId = Wolves });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(client, QuestActions.Accept, Wolves));
        Assert.Equal((QuestStates.Active, (ushort)0, (ushort)0), (await client.WaitForAsync<QuestUpdated>(u => u.Id == Wolves)).Let(u => (u.State, u.P0, u.P1)));
        await client.SendAsync(new QuestAccept { QuestId = Wolves });
        Assert.Equal(QuestResultCodes.AlreadyActive, await QuestResultAsync(client, QuestActions.Accept, Wolves));
        await client.SendAsync(new QuestTurnIn { QuestId = Wolves });
        Assert.Equal(QuestResultCodes.NotReady, await QuestResultAsync(client, QuestActions.TurnIn, Wolves));

        // 둘 잡는다 — 처치는 존 틱에서, 돌은 원장에 반영된 뒤 가방에서 센다
        for (ushort seq = 1; seq <= 2; seq++)
        {
            var monster = (await client.WaitForAsync<AoiUpdate>(u => u.Appear.Any(e => e.Kind == (byte)EntityKind.Monster))).Appear.First(e => e.Kind == (byte)EntityKind.Monster);
            await client.SendAsync(new UseSkill { Seq = seq, SkillId = 1, TargetId = monster.Id });
            await client.WaitForAsync<QuestUpdated>(u => u.Id == Wolves && u.P0 == seq && u.P1 == seq);
        }

        await WaitUntilAsync(async () => await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Item, "item.7") == 2);

        // 나갔다 들어와도 진행이 남는다 (캐릭터 진행 JSON)
        client.Dispose();
        await WaitUntilAsync(async () => (await Store(gateway).GetAsync(hero.Id)) is { } saved
            && CharacterProgress.FromJson(saved.Progress).ActiveQuests.GetValueOrDefault("1") is [2, 0]);
        client = await EnterWorldAsync(gateway, "rex", hero.CharacterId);
        var again = await client.WaitForAsync<QuestLog>();
        Assert.Equal([(Wolves, QuestStates.Ready, (ushort)2, (ushort)2)], again.Active.Select(e => (e.Id, e.State, e.P0, e.P1)));

        // 반납: 돌 2 를 내고 골드 30 · 검 · 경험치 150 (레벨 2) — 원장 작업 하나
        Assert.Equal([Wolves], (await TalkAsync(client, Elder)).TurnIns);
        await client.SendAsync(new QuestTurnIn { QuestId = Wolves });
        var reward = await client.WaitForAsync<QuestCompleted>();
        Assert.Equal((Wolves, 150u, 30u), (reward.QuestId, reward.Exp, reward.Gold));
        Assert.Equal([(Sword, 1u)], reward.Items.Select(i => (i.ItemId, i.Count)));
        Assert.Equal(QuestStates.Completed, (await client.WaitForAsync<QuestUpdated>(u => u.Id == Wolves)).State);
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(client, QuestActions.TurnIn, Wolves));
        Assert.Equal(2, (await client.WaitForAsync<Progress>(p => p.Gained == 150)).Level);
        Assert.Equal(0, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Item, "item.7"));
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Item, "item.1001"));
        Assert.Equal(30, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold"));
        var page = await Ledger(gateway).GetLedgerAsync(hero.CharacterId);
        Assert.Equal([$"{hero.CharacterId}:quest:1:1"], page.Entries.Where(e => e.Reason == WorldLedgerReasons.Quest).Select(e => e.ReferenceId).Distinct());
        Assert.Equal([("rex", Wolves)], completed);

        // 한 번만 하는 퀘스트 · 이미 반납한 것
        await client.SendAsync(new QuestAccept { QuestId = Wolves });
        Assert.Equal(QuestResultCodes.AlreadyCompleted, await QuestResultAsync(client, QuestActions.Accept, Wolves));
        await client.SendAsync(new QuestTurnIn { QuestId = Wolves });
        Assert.Equal(QuestResultCodes.NotActive, await QuestResultAsync(client, QuestActions.TurnIn, Wolves));

        // 선행 · 레벨이 찼다 → 보고: 정찰병에게 가서 말하면 끝 (반납도 정찰병)
        await client.SendAsync(new QuestAccept { QuestId = Report });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(client, QuestActions.Accept, Report));
        await MoveAsync(client, 1, 64, 66);
        await WaitUntilAsync(async () =>
        {
            await client.SendAsync(new QuestTalk { NpcId = Scout });
            return await QuestResultAsync(client, QuestActions.Talk) == QuestResultCodes.Ok;
        });
        Assert.Equal((QuestStates.Ready, (ushort)1), (await client.WaitForAsync<QuestUpdated>(u => u.Id == Report && u.State == QuestStates.Ready)).Let(u => (u.State, u.P0)));
        await client.SendAsync(new QuestTurnIn { QuestId = Report });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(client, QuestActions.TurnIn, Report));
        Assert.Equal(35, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold"));

        // 끝낸 횟수는 저장되고 다시 들어오면 목록에
        client.Dispose();
        await WaitUntilAsync(async () => (await Store(gateway).GetAsync(hero.Id)) is { } saved
            && CharacterProgress.FromJson(saved.Progress) is { ActiveQuests.Count: 0 } progress && progress.Quests.GetValueOrDefault("2") == 1);
        client = await EnterWorldAsync(gateway, "rex", hero.CharacterId);
        Assert.Equal([(Wolves, (ushort)1), (Report, (ushort)1)], (await client.WaitForAsync<QuestLog>()).Completed.Select(d => (d.Id, d.Times)).OrderBy(d => d.Id));
    }

    [Fact]
    public async Task Repeatable_quest_abandons_ignores_items_in_a_trade_window_and_turns_in_once_under_double_send_and_a_lost_ledger_reply()
    {
        QuestWorld();
        var hook = _ledgerHook = new LedgerHook { Reason = WorldLedgerReasons.Quest, LoseNextReply = true };
        await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        await SeedAsync(gateway, pia.CharacterId, 0, (Stone, 5));
        await SeedAsync(gateway, bo.CharacterId, 1);
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);
        await a.WaitForAsync<QuestLog>();

        // 돌이 이미 있다 — 받자마자 다 됐다
        await a.SendAsync(new QuestAccept { QuestId = Stones });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(a, QuestActions.Accept, Stones));
        Assert.Equal((QuestStates.Ready, (ushort)2), (await a.WaitForAsync<QuestUpdated>(u => u.Id == Stones)).Let(u => (u.State, u.P0)));

        // 버린다 · 없는 것을 버린다 · 다시 받는다
        await a.SendAsync(new QuestAbandon { QuestId = Stones });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(a, QuestActions.Abandon, Stones));
        Assert.Equal(QuestStates.None, (await a.WaitForAsync<QuestUpdated>(u => u.Id == Stones)).State);
        await a.SendAsync(new QuestAbandon { QuestId = Stones });
        Assert.Equal(QuestResultCodes.NotActive, await QuestResultAsync(a, QuestActions.Abandon, Stones));
        await a.SendAsync(new QuestAccept { QuestId = Stones });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(a, QuestActions.Accept, Stones));

        // 거래 창에 돌 4 를 올리면 쓸 수 있는 것은 1 — 반납할 수 없다
        await OpenTradeAsync(a, b, "Bo");
        await a.SendAsync(Offer(0, (Stone, 4)));
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Offer));
        await a.SendAsync(new QuestTurnIn { QuestId = Stones });
        Assert.Equal(QuestResultCodes.NotReady, await QuestResultAsync(a, QuestActions.TurnIn, Stones));
        await a.SendAsync(new TradeCancel());
        await a.WaitForAsync<TradeClosed>();

        // 두 번 보낸다 + 첫 원장 응답을 잃는다 — 같은 참조 ID 로 다시 보내 한 번만 반영
        await a.SendAsync(new QuestTurnIn { QuestId = Stones });
        await a.SendAsync(new QuestTurnIn { QuestId = Stones });
        var codes = new[] { await QuestResultAsync(a, QuestActions.TurnIn, Stones), await QuestResultAsync(a, QuestActions.TurnIn, Stones) };
        Assert.Single(codes, c => c == QuestResultCodes.Ok);
        Assert.Contains(codes, c => c is QuestResultCodes.Busy or QuestResultCodes.NotActive);
        Assert.Equal(2, hook.Calls);
        Assert.Equal(3, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.7"));
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold"));
        Assert.Single((await a.WaitForAsync<QuestCompleted>()).Items);

        // 다시 할 수 있다 — 두 번째는 다른 참조 ID
        Assert.Equal([Wolves, Stones], (await TalkAsync(a, Elder)).Offers);
        await a.SendAsync(new QuestAccept { QuestId = Stones });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(a, QuestActions.Accept, Stones));
        await a.SendAsync(new QuestTurnIn { QuestId = Stones });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(a, QuestActions.TurnIn, Stones));
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.7"));
        Assert.Equal(2, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.1001"));
        var page = await Ledger(gateway).GetLedgerAsync(pia.CharacterId);
        Assert.Equal([$"{pia.CharacterId}:quest:3:1", $"{pia.CharacterId}:quest:3:2"], page.Entries.Where(e => e.Reason == WorldLedgerReasons.Quest).Select(e => e.ReferenceId).Distinct().Order());

        // 돌이 모자라다 (1 개)
        await a.SendAsync(new QuestAccept { QuestId = Stones });
        Assert.Equal(QuestResultCodes.Ok, await QuestResultAsync(a, QuestActions.Accept, Stones));
        Assert.Equal((QuestStates.Active, (ushort)1), (await a.WaitForAsync<QuestUpdated>(u => u.Id == Stones && u.State == QuestStates.Active)).Let(u => (u.State, u.P0)));
        await a.SendAsync(new QuestTurnIn { QuestId = Stones });
        Assert.Equal(QuestResultCodes.NotReady, await QuestResultAsync(a, QuestActions.TurnIn, Stones));
    }

    [Fact]
    public void Quest_definitions_are_validated()
    {
        var combat = new WorldCombatOptions();
        combat.Items.Add(new ItemDefinition { Id = Stone, Name = "돌" });
        combat.Monsters.Add(new MonsterDefinition { Id = 1 });
        WorldQuestOptions Make(Action<QuestDefinition> change)
        {
            var options = new WorldQuestOptions { Npcs = { new QuestNpcDefinition { Id = 1, MapId = 1 } } };
            var quest = new QuestDefinition { Id = 1, Giver = 1, Objectives = { new QuestObjective { Kind = QuestObjectiveKinds.Kill, Target = 1 } } };
            change(quest);
            options.Quests.Add(quest);
            return options;
        }

        Make(_ => { }).Validate(combat);
        Assert.Equal(1, Make(_ => { }).Quests[0].ResolvedTurnIn);
        Assert.Throws<InvalidOperationException>(() => Make(q => q.Giver = 2).Validate(combat));
        Assert.Throws<InvalidOperationException>(() => Make(q => q.Objectives.Clear()).Validate(combat));
        Assert.Throws<InvalidOperationException>(() => Make(q => q.Objectives[0].Target = 9).Validate(combat));
        Assert.Throws<InvalidOperationException>(() => Make(q => q.Objectives.Add(new QuestObjective { Kind = QuestObjectiveKinds.Collect, Target = 99 })).Validate(combat));
        Assert.Throws<InvalidOperationException>(() => Make(q => q.Objectives.Add(new QuestObjective { Kind = 9, Target = 1 })).Validate(combat));
        Assert.Throws<InvalidOperationException>(() => Make(q => q.Reward.Items.Add(new QuestRewardItem { Item = 99, Count = 1 })).Validate(combat));
        Assert.Throws<InvalidOperationException>(() => Make(q => q.Requires.Add(42)).Validate(combat));
        Assert.Throws<InvalidOperationException>(() => new WorldQuestOptions { TalkRange = 0 }.Validate(combat));
    }
}
