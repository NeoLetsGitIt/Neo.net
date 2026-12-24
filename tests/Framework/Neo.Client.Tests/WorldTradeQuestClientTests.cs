using Neo.Client.World;
using Neo.World.Protocol;

namespace Neo.Client.Tests;

/// <summary>
/// 월드 SDK 의 거래 · 퀘스트 상태 (<see cref="WorldTrade"/> · <see cref="WorldQuests"/>) — 서버 메시지를 차례로 넣어 본다.
/// 실제 서버(저장 · 원장)와 붙인 흐름은 Neo Wander 샘플 테스트.
/// </summary>
public sealed class WorldTradeQuestClientTests
{
    [Fact]
    public void Trade_tracks_requests_the_latest_state_and_closes()
    {
        var trade = new WorldTrade();
        var (requested, changed) = (0, 0);
        var closed = new List<TradeClosed>();
        trade.Requested += _ => requested++;
        trade.Changed += () => changed++;
        trade.Closed += closed.Add;

        trade.Handle(new TradeRequested { TradeId = "t-1", FromId = "c-1", FromName = "Pia" });
        trade.Handle(new TradeRequested { TradeId = "t-1", FromId = "c-1", FromName = "Pia" }); // 같은 신청은 하나
        Assert.Equal(("t-1", 2), (Assert.Single(trade.Requests).TradeId, requested));
        Assert.False(trade.IsOpen);

        // 창이 열리면 신청에서 빠진다 · 오래된 버전은 버린다
        trade.Handle(State("t-1", 2, myLocked: true, theirLocked: true));
        trade.Handle(State("t-1", 1));
        Assert.Empty(trade.Requests);
        Assert.Equal(("t-1", 2u), (trade.TradeId, trade.Current!.Version));
        Assert.True(trade.CanConfirm);
        trade.Handle(State("t-1", 3, myLocked: true, theirLocked: true, myConfirmed: true));
        Assert.False(trade.CanConfirm);
        Assert.Equal(2, changed);

        // 다른 거래 ID 의 닫힘은 창을 건드리지 않는다
        trade.Handle(new TradeClosed { TradeId = "t-9", Reason = WorldTradeCloseReasons.Expired });
        Assert.True(trade.IsOpen);
        trade.Handle(new TradeClosed { TradeId = "t-1", Reason = WorldTradeCloseReasons.Completed });
        Assert.False(trade.IsOpen);
        Assert.Equal("", trade.TradeId);
        Assert.Equal([WorldTradeCloseReasons.Expired, WorldTradeCloseReasons.Completed], closed.Select(c => c.Reason));

        // 다시 들어오면 (서버는 끊길 때 닫았다) 비운다
        trade.Handle(new TradeRequested { TradeId = "t-2", FromId = "c-2", FromName = "Bo" });
        trade.Handle(State("t-3", 1));
        trade.Reset();
        Assert.False(trade.IsOpen);
        Assert.Empty(trade.Requests);
    }

    [Fact]
    public void Quests_build_definitions_and_follow_the_log_and_updates()
    {
        var quests = new WorldQuests();
        var events = new List<string>();
        quests.CatalogChanged += () => events.Add("catalog");
        quests.Updated += u => events.Add($"updated:{u.Id}:{u.State}");
        quests.DialogOpened += d => events.Add($"dialog:{d.NpcId}");
        quests.QuestCompleted += c => events.Add($"completed:{c.QuestId}:{c.Gold}");

        var catalog = new QuestCatalog();
        catalog.Quests.Add(new QuestInfo { Id = 1, Name = "늑대 사냥", Giver = 10, TurnIn = 10, Exp = 150, Gold = 30 });
        catalog.Quests.Add(new QuestInfo { Id = 2, Name = "보고", Giver = 10, TurnIn = 11 });
        catalog.Objectives.Add(new QuestObjectiveInfo { QuestId = 1, Index = 1, Kind = WorldQuestObjectiveKinds.Collect, Target = 7, Count = 3 });
        catalog.Objectives.Add(new QuestObjectiveInfo { QuestId = 1, Index = 0, Kind = WorldQuestObjectiveKinds.Kill, Target = 1, Count = 5 });
        catalog.Objectives.Add(new QuestObjectiveInfo { QuestId = 2, Index = 0, Kind = WorldQuestObjectiveKinds.Talk, Target = 11, Count = 1 });
        catalog.Rewards.Add(new QuestRewardInfo { QuestId = 1, ItemId = 1001, Count = 1 });
        catalog.Npcs.Add(new QuestNpcInfo { Id = 10, Name = "장로", MapId = 1, X = 64, Z = 70 });
        catalog.Npcs.Add(new QuestNpcInfo { Id = 11, Name = "정찰병", MapId = 2, X = 10, Z = 10 });
        quests.Handle(catalog);

        var wolves = quests.Find(1)!;
        Assert.Equal([WorldQuestObjectiveKinds.Kill, WorldQuestObjectiveKinds.Collect], wolves.Objectives.Select(o => o.Kind)); // index 순서
        Assert.Equal((ushort)1001, Assert.Single(wolves.Rewards).ItemId);
        Assert.Equal(["장로"], quests.NpcsOn(1).Select(n => n.Name));
        Assert.Equal("정찰병", quests.FindNpc(11)!.Value.Name);
        Assert.Null(quests.FindNpc(99));

        // 목록 → 진행 → 반납 가능 → 끝냄 · 버림
        var log = new QuestLog();
        log.Active.Add(new QuestEntry { Id = 1, State = WorldQuestStates.Active, P0 = 2, P1 = 1 });
        log.Completed.Add(new QuestDone { Id = 2, Times = 1 });
        quests.Handle(log);
        Assert.Equal((2, 1), (quests.Active[1].Count(0), quests.Active[1].Count(1)));
        Assert.Equal(WorldQuestStates.Completed, quests.StateOf(2));
        Assert.Equal(WorldQuestStates.None, quests.StateOf(3));

        quests.Handle(new QuestUpdated { Id = 1, State = WorldQuestStates.Ready, P0 = 5, P1 = 3 });
        Assert.True(quests.Active[1].IsReady);
        quests.Handle(new QuestDialog { NpcId = 10, TurnIns = { 1 } });
        Assert.Equal([(ushort)1], quests.Dialog!.TurnIns);
        quests.Handle(new QuestCompleted { QuestId = 1, Exp = 150, Gold = 30 });
        quests.Handle(new QuestUpdated { Id = 1, State = WorldQuestStates.Completed });
        Assert.False(quests.Active.ContainsKey(1));
        Assert.Equal(1, quests.TimesCompleted(1));

        quests.Handle(new QuestUpdated { Id = 2, State = WorldQuestStates.Active });
        quests.Handle(new QuestUpdated { Id = 2, State = WorldQuestStates.None });
        Assert.Empty(quests.Active);
        Assert.Equal(1, quests.TimesCompleted(2));
        quests.CloseDialog();
        Assert.Null(quests.Dialog);

        Assert.Equal(["catalog", "updated:1:2", "dialog:10", "completed:1:30", "updated:1:3", "updated:2:1", "updated:2:0"], events);
    }

    [Fact]
    public void Codes_match_the_server()
    {
        Assert.Equal(
            [Neo.World.Protocol.TradeActions.Cancel, Neo.World.Protocol.TradeResultCodes.PartnerBusy, Neo.World.Protocol.TradeResultCodes.Settling, Neo.World.Protocol.TradeResultCodes.BagFull, Neo.World.Protocol.TradeCloseReasons.Completed, Neo.World.Protocol.TradeCloseReasons.Left, Neo.World.Protocol.TradeCloseReasons.NotOwned],
            new[] { WorldTradeActions.Cancel, WorldTradeResultCodes.PartnerBusy, WorldTradeResultCodes.Settling, WorldTradeResultCodes.BagFull, WorldTradeCloseReasons.Completed, WorldTradeCloseReasons.Left, WorldTradeCloseReasons.NotOwned });
        Assert.Equal(
            [Neo.World.Protocol.QuestObjectiveKinds.Talk, Neo.World.Protocol.QuestStates.Ready, Neo.World.Protocol.QuestActions.Talk, Neo.World.Protocol.QuestResultCodes.Prerequisite, Neo.World.Protocol.QuestResultCodes.NotReady, Neo.World.Protocol.QuestResultCodes.Busy],
            new[] { WorldQuestObjectiveKinds.Talk, WorldQuestStates.Ready, WorldQuestActions.Talk, WorldQuestResultCodes.Prerequisite, WorldQuestResultCodes.NotReady, WorldQuestResultCodes.Busy });
    }

    private static TradeState State(string id, uint version, bool myLocked = false, bool theirLocked = false, bool myConfirmed = false)
        => new() { TradeId = id, PartnerId = "c-1", PartnerName = "Pia", Version = version, MyLocked = myLocked, TheirLocked = theirLocked, MyConfirmed = myConfirmed };
}
