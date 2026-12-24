using Microsoft.Extensions.DependencyInjection;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World;
using Neo.World.Protocol;
using Neo.World.Quest;
using Neo.World.Tests;
using Neo.World.Trade;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>심리스 대륙 (§13.5) — 거래 · NPC 의 거리는 대륙 좌표로 잰다. 거래는 같은 서버에서만: 다른 서버로 넘어가면 닫힌다.</summary>
#pragma warning disable xUnit1000 // Neo.Integration.Tests 에서는 일부러 internal (WorldPersistenceTests.cs)
partial class WorldPersistenceTests
{
    /// <summary>맵 1 · 2 가 x = 128 에서 맞닿고, 맵 1 의 x = 125 에서 시작한다. 맵 2 의 (2, 64) 에 장로.</summary>
    private void LandWorld() => TradeWorld(o =>
    {
        o.Continents = [new WorldContinentDefinition { Id = 1, Zones = [new ContinentZone { MapId = 1 }, new ContinentZone { MapId = 2, X = 128 }] }];
        foreach (var zone in o.Zones)
        {
            zone.MaxSpeed = 40;
            zone.SpawnX = 125;
            zone.SpawnZ = 64;
        }

        o.Quests.TalkRange = 6;
        o.Quests.Npcs.Add(new QuestNpcDefinition { Id = Elder, Name = "장로", MapId = 2, X = 2, Z = 64 });
        o.Quests.Quests.Add(new QuestDefinition
        {
            Id = Wolves, Name = "인사", Giver = Elder,
            Objectives = { new QuestObjective { Kind = QuestObjectiveKinds.Talk, Target = Elder } },
            Reward = new QuestReward { Gold = 1 },
        });
    });

    /// <summary>입장한 자리에서 옆으로만 걷는다 (시작점은 조금씩 흩어진다). 돌려주는 것: 그 위치 · 다음 입력 번호.</summary>
    private static async Task<(float X, float Z, ushort Seq)> WalkLandAsync(EntryClient client, (float X, float Z, ushort Seq) at, float to)
    {
        while (MathF.Abs(to - at.X) > 0.01f)
        {
            at.X += Math.Clamp(to - at.X, -1f, 1f);
            await client.SendAsync(new MoveInput { Seq = ++at.Seq, X = Q16.Encode(at.X, 0, 256), Z = Q16.Encode(at.Z, 0, 128) });
            await Task.Delay(50);
        }

        return at;
    }

    private static (float X, float Z, ushort Seq) SpawnOf(EntryClient client)
    {
        var spawn = client.Received<EnterResult>().Last().Spawn;
        return (Q16.Decode(spawn.X, 0, 256), Q16.Decode(spawn.Z, 0, 128), 0);
    }

    [Fact]
    public async Task Trade_and_npcs_reach_across_a_seamless_border_on_the_same_server()
    {
        LandWorld();
        await StartServerAsync("zone-a", [1, 2]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        await SeedAsync(gateway, pia.CharacterId, 10);
        await SeedAsync(gateway, bo.CharacterId, 0, (Stone, 3));
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);

        // NPC 자리는 대륙 좌표로 온다, 5m 앞의 이웃 맵 NPC 에게 말할 수 있다
        var catalog = await a.WaitForAsync<QuestCatalog>();
        Assert.Equal((2, 130, 64), catalog.Npcs.Single(n => n.Id == Elder).Let(n => ((int)n.MapId, (int)n.X, (int)n.Z)));
        await a.SendAsync(new QuestTalk { NpcId = Elder });
        Assert.Equal(Elder, (await a.WaitForAsync<QuestDialog>()).NpcId);

        var at = await WalkLandAsync(b, SpawnOf(b), 130);
        Assert.Equal(2, (await b.WaitForAsync<ZoneCrossed>()).MapId);

        // 맵 1 의 Pia 와 맵 2 의 Bo 가 경계를 사이에 두고
        await OpenTradeAsync(a, b, "Bo");
        await a.SendAsync(Offer(4));
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Offer));
        await b.SendAsync(Offer(0, (Stone, 2)));
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(b, TradeActions.Offer));
        foreach (var client in new[] { a, b })
        {
            await client.SendAsync(new TradeLock());
            Assert.Equal(TradeResultCodes.Ok, await ResultAsync(client, TradeActions.Lock));
        }

        await a.SendAsync(new TradeConfirm());
        await b.SendAsync(new TradeConfirm());
        Assert.Equal(TradeCloseReasons.Completed, (await a.WaitForAsync<TradeClosed>()).Reason);
        Assert.Equal(4, await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Currency, "gold"));
        Assert.Equal(2, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, $"item.{Stone}"));

        // 열린 채로 멀어지면 닫힌다 (경계 너머에서도 거리로)
        await OpenTradeAsync(a, b, "Bo");
        await WalkLandAsync(b, at, 150);
        Assert.Equal(TradeCloseReasons.TooFar, (await a.WaitForAsync<TradeClosed>()).Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Crossing_to_another_server_closes_the_trade_and_loses_nothing(bool standby)
    {
        LandWorld();
        await StartServerAsync("zone-a", [1, 2], options: o => o.Maps = [1]);
        await StartServerAsync("zone-b", [1, 2], options: o => o.Maps = [2]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        await SeedAsync(gateway, pia.CharacterId, 10);
        await SeedAsync(gateway, bo.CharacterId, 0, (Stone, 3));
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);
        await OpenTradeAsync(a, b, "Bo");
        await b.SendAsync(Offer(0, (Stone, 2)));
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(b, TradeActions.Offer));

        var prepare = await b.WaitForAsync<BorderPrepare>();
        EntryClient? next = null;
        if (standby)
        {
            next = await ConnectAsync(prepare.Port);
            await next.SendAsync(new Enter { Ticket = prepare.Ticket, SchemaHash = WorldProtocolInfo.SchemaHash, ClientVersion = "test" });
            await Task.Delay(300);
        }

        await WalkLandAsync(b, SpawnOf(b), standby ? 130 : 133);
        Assert.Equal(TradeCloseReasons.Left, (await a.WaitForAsync<TradeClosed>()).Reason);
        if (next is null)
        {
            var transfer = await b.WaitForAsync<Transfer>();
            next = await ConnectAsync(transfer.Port);
            Assert.True((await next.EnterAsync(transfer.Ticket)).Ok);
        }
        else
        {
            Assert.True((await next.WaitForAsync<EnterResult>()).Ok);
        }

        // 넘어간 서버에서도 가방 · 원장은 그대로
        Assert.Equal(3u, (await next.WaitForAsync<Inventory>(i => i.Items.Count > 0)).Items.Single(i => i.ItemId == Stone).Count);
        Assert.Equal(3, await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Item, $"item.{Stone}"));

        // 다른 서버의 사람에게는 신청할 수 없다 (바로 옆에 보여도)
        await a.SendAsync(new TradeRequest { Target = "Bo" });
        Assert.NotEqual(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Request));
    }
}
