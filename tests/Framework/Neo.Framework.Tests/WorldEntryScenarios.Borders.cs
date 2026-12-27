using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Neo.World;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Zones;
using Xunit;

namespace Neo.World.Tests;

/// <summary>심리스 대륙 (§13): 맵 1 · 2 가 x = 128 에서 맞닿고, 서로 다른 존 서버가 띄운다.</summary>
public abstract partial class WorldEntryScenarios
{
    private Task<WebApplication> StartLandAsync(string serverId, params ushort[] maps) => StartLandAsync(serverId, null, maps);

    private Task<WebApplication> StartLandAsync(string serverId, Action<WorldEntryOptions>? entry, ushort[] maps) => StartServerAsync(serverId, [1, 2], entry, options: o =>
    {
        o.Maps = [.. maps];
        o.Continents = [new WorldContinentDefinition { Id = 1, Zones = [new ContinentZone { MapId = 1 }, new ContinentZone { MapId = 2, X = 128 }] }];
        foreach (var zone in o.Zones)
        {
            zone.MaxSpeed = 40; // 테스트가 빨리 걷게
            zone.SpawnX = zone.MapId == 1 ? 110 : 8;
            zone.SpawnZ = 64;
        }
    });

    /// <summary>걷는 클라이언트: 연결을 바꿔도 화면(보이는 엔터티)과 틱이 이어진다 — SDK 와 같은 규칙.</summary>
    private sealed class LandWalker(EntryClient client, EnterResult entered, ZoneInfo info)
    {
        public EntryClient Client { get; private set; } = client;

        public uint Id { get; private set; } = entered.EntityId;

        public float X { get; private set; } = Q16.Decode(entered.Spawn.X, 0, info.Width);

        public ushort Seq { get; private set; }

        public async Task StepAsync(float dx)
        {
            X += dx;
            await Client.SendAsync(new MoveInput { Seq = ++Seq, X = Q16.Encode(X, 0, info.Width), Z = Q16.Encode(64, 0, info.Height) });
            await Task.Delay(50);
        }

        public async Task WalkAsync(float x)
        {
            while (MathF.Abs(x - X) > 0.01f)
            {
                await StepAsync(Math.Clamp(x - X, -1f, 1f));
            }
        }

        public void Switch(EntryClient next, EnterResult result)
        {
            (Client, Id, X) = (next, result.EntityId, Q16.Decode(result.Spawn.X, 0, info.Width));
        }
    }

    private async Task<LandWalker> EnterLandAsync(WorldEntryService entry, string userId, ushort map)
    {
        var grant = await EnterAsync(entry, userId, $"{userId}@{map}");
        var client = await ConnectAsync(grant.Port);
        var entered = await client.EnterAsync(grant.Ticket);
        Assert.True(entered.Ok);
        var info = await client.WaitForAsync<ZoneInfo>();
        Assert.Equal((map, (ushort)1, (ushort)256), (info.MapId, info.Continent, info.Width));
        return new LandWalker(client, entered, info);
    }

    private static Task SeesAsync(LandWalker who, uint id) => WaitUntilAsync(() =>
    {
        who.Client.Pump();
        var seen = false;
        foreach (var update in who.Client.Received<AoiUpdate>())
        {
            seen = (seen && !update.Disappear.Contains(id)) || update.Appear.Any(e => e.Id == id);
        }

        return Task.FromResult(seen);
    }, TimeSpan.FromSeconds(15));

    protected async Task Border_between_servers_is_visible_and_crossed_on_a_standby_connection()
    {
        var a = await StartLandAsync("zone-a", 1);
        var b = await StartLandAsync("zone-b", 2);
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();
        var sessions = gateway.GetRequiredService<IWorldSessionStore>();

        var alice = await EnterLandAsync(entry, "alice", 1);
        var bob = await EnterLandAsync(entry, "bob", 2);
        Assert.NotEqual(alice.Id, bob.Id);

        // 다른 서버에 있어도 경계 너머로 보인다
        await alice.WalkAsync(120);
        await SeesAsync(alice, bob.Id);
        await SeesAsync(bob, alice.Id);

        // 다가가면 미리 붙을 티켓이 온다 — 붙어도 아직 아무 응답이 없다
        var prepare = await alice.Client.WaitForAsync<BorderPrepare>();
        Assert.Equal((Port(b), (ushort)2), ((int)prepare.Port, prepare.MapId));
        var old = alice.Client;
        var standby = await ConnectAsync(prepare.Port);
        await standby.SendAsync(new Enter { Ticket = prepare.Ticket, SchemaHash = WorldProtocolInfo.SchemaHash, ClientVersion = "test" });
        await Task.Delay(300);
        standby.Pump();
        Assert.Empty(standby.Received<IWorldMessage>());
        Assert.True(Host(a).TryGetPlayer("alice", out _));

        // 넘는다: 세워 둔 연결로 이어진다
        await alice.WalkAsync(129.5f);
        var id = alice.Id;
        var arrived = await standby.WaitForAsync<EnterResult>();
        Assert.True(arrived.Ok);
        Assert.Equal(id, arrived.EntityId);
        Assert.InRange(Q16.Decode(arrived.Spawn.X, 0, 256), 128.9f, 129.6f);
        Assert.Equal(2, (await standby.WaitForAsync<ZoneInfo>()).MapId);
        Assert.Equal((byte)WorldDisconnectReason.Transferred, (await old.WaitForAsync<Disconnect>()).Reason);
        Assert.True(await old.WaitClosedAsync());
        Assert.Empty(old.Received<Transfer>());
        var lastTick = old.Received<AoiUpdate>().Last().Tick;
        Assert.InRange((int)(arrived.Tick - lastTick), 0, 60); // 클라이언트의 틱이 이어진다
        alice.Switch(standby, arrived);
        await SeesAsync(alice, bob.Id);

        Assert.False(Host(a).TryGetPlayer("alice", out _));
        Assert.True(Host(b).TryGetPlayer("alice", out _));
        var lease = await sessions.GetAsync("alice");
        Assert.Equal(("zone-b", (ushort)2), (lease!.ServerId, lease.MapId));

        // 보던 사람에게는 한 번도 사라지지 않았다
        await alice.WalkAsync(134);
        bob.Client.Pump();
        Assert.DoesNotContain(bob.Client.Received<AoiUpdate>(), u => u.Disappear.Contains(id));

        // 되돌아간다 (A 로) — 이번에도 같은 엔터티
        var back = await alice.Client.WaitForAsync<BorderPrepare>();
        Assert.Equal(Port(a), back.Port);
        var again = await ConnectAsync(back.Port);
        await again.SendAsync(new Enter { Ticket = back.Ticket, SchemaHash = WorldProtocolInfo.SchemaHash, ClientVersion = "test" });
        await Task.Delay(300);
        await alice.WalkAsync(126.5f);
        var returned = await again.WaitForAsync<EnterResult>();
        Assert.Equal((true, id), (returned.Ok, returned.EntityId));
        Assert.Equal("zone-a", (await sessions.GetAsync("alice"))!.ServerId);
    }

    /// <summary>
    /// 서로 반대로 동시에 넘는 두 사람: 각 서버가 자기 사용자의 잠금을 쥔 채 상대 서버의 답을 기다린다. 잠금을 남과 나눠 쓰면 두 서버가 서로를
    /// KickTimeout(5초)까지 기다렸다 (잠금 64칸을 나눠 쓰던 때의 일 — 그 칸이 겹치는 이름을 골라 다시 생기면 잡는다).
    /// </summary>
    protected async Task People_crossing_opposite_ways_do_not_wait_for_each_other()
    {
        static int Slot(string user) => (StringComparer.Ordinal.GetHashCode(user) & int.MaxValue) % 64;
        var other = Enumerable.Range(0, 10_000).Select(i => "bob" + i).First(name => Slot(name) == Slot("alice"));
        await StartLandAsync("zone-a", 1);
        await StartLandAsync("zone-b", 2);
        var entry = Gateway().GetRequiredService<WorldEntryService>();
        var alice = await EnterLandAsync(entry, "alice", 1);
        var bob = await EnterLandAsync(entry, other, 2);
        await alice.WalkAsync(121);
        await bob.WalkAsync(134);
        var (fromAlice, fromBob) = (await StandbyAsync(alice), await StandbyAsync(bob));
        await Task.Delay(300);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await Task.WhenAll(alice.WalkAsync(129.5f), bob.WalkAsync(126.5f));
        Assert.True((await fromAlice.WaitForAsync<EnterResult>()).Ok);
        Assert.True((await fromBob.WaitForAsync<EnterResult>()).Ok);
        Assert.InRange(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds, 0, 4);
        Assert.Empty(alice.Client.Received<Transfer>());
        Assert.Empty(bob.Client.Received<Transfer>());

        async Task<EntryClient> StandbyAsync(LandWalker who)
        {
            var prepare = await who.Client.WaitForAsync<BorderPrepare>();
            var standby = await ConnectAsync(prepare.Port);
            await standby.SendAsync(new Enter { Ticket = prepare.Ticket, SchemaHash = WorldProtocolInfo.SchemaHash, ClientVersion = "test" });
            return standby;
        }
    }

    protected async Task Border_without_a_standby_falls_back_to_transfer_at_the_same_place()
    {
        await StartLandAsync("zone-a", 1);
        var b = await StartLandAsync("zone-b", 2);
        var entry = Gateway().GetRequiredService<WorldEntryService>();
        var alice = await EnterLandAsync(entry, "alice", 1);
        await alice.WalkAsync(120);
        await alice.Client.WaitForAsync<BorderPrepare>(); // 무시한다 (옛 클라이언트)
        await alice.WalkAsync(133);

        var transfer = await alice.Client.WaitForAsync<Transfer>();
        Assert.Equal(Port(b), transfer.Port);
        var moved = await ConnectAsync(transfer.Port);
        var arrived = await moved.EnterAsync(transfer.Ticket);
        Assert.True(arrived.Ok);
        Assert.InRange(Q16.Decode(arrived.Spawn.X, 0, 256), 131.5f, 133.5f);
    }

    protected async Task Walking_away_cancels_the_standby_and_a_dead_neighbor_becomes_a_wall_until_replaced()
    {
        await StartLandAsync("zone-a", 1);
        var b = await StartLandAsync("zone-b", o => o.ServerLease = TimeSpan.FromSeconds(2), [2]); // 죽으면 금방 목록에서 빠지게
        var entry = Gateway().GetRequiredService<WorldEntryService>();
        var alice = await EnterLandAsync(entry, "alice", 1);
        await alice.WalkAsync(120);
        var prepare = await alice.Client.WaitForAsync<BorderPrepare>();
        var standby = await ConnectAsync(prepare.Port);
        await standby.SendAsync(new Enter { Ticket = prepare.Ticket, SchemaHash = WorldProtocolInfo.SchemaHash, ClientVersion = "test" });
        await Task.Delay(200);
        await alice.WalkAsync(80);
        Assert.Equal(2, (await alice.Client.WaitForAsync<BorderCancel>()).MapId);
        Assert.True(await standby.WaitClosedAsync());

        // 이웃 서버가 죽으면 경계는 벽
        Host(b).SimulateCrash();
        await b.StopAsync();
        await Task.Delay(2500);
        await alice.WalkAsync(131);
        var stopped = await alice.Client.WaitForAsync<MoveAck>(m => m.Corrected);
        Assert.InRange(Q16.Decode(stopped.X, 0, 256), 126, 128.01f);

        // 다른 서버가 그 맵을 이어받으면 다시 보인다
        await StartLandAsync("zone-c", 2);
        var bob = await EnterLandAsync(entry, "bob", 2);
        await SeesAsync(alice, bob.Id);
    }

    protected async Task Border_on_the_same_server_keeps_the_connection_and_moves_the_lease()
    {
        var a = await StartLandAsync("zone-a");
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();
        var alice = await EnterLandAsync(entry, "alice", 1);
        var bob = await EnterLandAsync(entry, "bob", 2);
        await alice.WalkAsync(129.5f);
        Assert.Equal(2, (await alice.Client.WaitForAsync<ZoneCrossed>()).MapId);
        await WaitUntilAsync(async () => (await gateway.GetRequiredService<IWorldSessionStore>().GetAsync("alice"))!.MapId == 2);
        await SeesAsync(alice, bob.Id);
        Assert.Single(alice.Client.Received<EnterResult>());
        Assert.Empty(alice.Client.Received<BorderPrepare>());
        Assert.True(Host(a).TryGetPlayer("alice", out _));
    }
}
