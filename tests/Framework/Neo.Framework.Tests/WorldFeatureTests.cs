using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Tests;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>게임이 자기 콘텐츠를 프레임워크 밖에서 붙인다 (<see cref="WorldFeature"/>): 자기 패킷 · 서버 간 메시지 · 들고 나는 때 · 플레이어마다의 상태.</summary>
public sealed class WorldFeatureTests : WorldEntryScenarios
{
    private readonly InMemoryWorldBackplane _backplane = new();

    protected override void UseBackplane(IServiceCollection services) => services.UseWorldBackplane(_backplane);

    protected override void ConfigureServer(WorldBuilder world) => world.AddFeature<Broken>().AddFeature<Waves>().AddFeature<Waves>();

    [Fact]
    public async Task A_game_adds_its_own_packets_bus_messages_and_state()
    {
        var a = await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.FromSeconds(30)); // 바쁜 CI 에서 재접속이 늦어도 유예 안
        var b = await StartServerAsync("zone-b", [2]);
        var gateway = Gateway().GetRequiredService<WorldEntryService>();
        var (ann, bob) = (await JoinAsync(gateway, a, "ann"), await JoinAsync(gateway, b, "bob", "bob@2"));

        var (wavesA, wavesB) = (a.Services.GetRequiredService<Waves>(), b.Services.GetRequiredService<Waves>());
        Assert.Single(a.Services.GetServices<WorldFeature>().OfType<Waves>()); // 두 번 붙여도 하나
        await WaitUntilAsync(() => Task.FromResult(wavesA.Running && wavesA.Log.Contains("ready ann") && wavesB.Log.Contains("ready bob")));
        Assert.Equal(["entered ann", "ready ann"], wavesA.Log); // 앞의 기능이 예외를 던져도

        // 자기 패킷 → 플레이어마다의 상태 → 다른 서버의 같은 기능 → 그쪽 플레이어
        await ann.SendAsync(new Wave { Text = "bob" });
        await ann.SendAsync(new Wave { Text = "bob" });
        Assert.Equal("ann waves (1)", (await bob.WaitForAsync<ChatMessage>()).Text);
        Assert.Equal("ann waves (2)", (await bob.WaitForAsync<ChatMessage>()).Text);
        Assert.Empty(wavesA.Received); // 받는 사람이 있는 서버에만

        // 끊김 → 재접속 → 유예가 지나 나감
        ann.Dispose();
        // "leaving" 은 유예가 시작되기 전에 불린다 — 유예 중이 된 것까지 봐야 다음 접속이 재접속이 된다 (그 전이면 중복 접속으로 새로 들어온다)
        await WaitUntilAsync(() => Task.FromResult(Host(a).TryGetPlayer("ann", out var detached) && detached));
        Assert.Contains("leaving ann", wavesA.Log);
        var again = await JoinAsync(gateway, a, "ann");
        await WaitUntilAsync(() => Task.FromResult(wavesA.Log.Contains("reattached ann")));
        a.Services.GetRequiredService<IOptions<WorldOptions>>().Value.Entry.ReconnectGrace = TimeSpan.FromMilliseconds(200);
        again.Dispose();
        await WaitUntilAsync(() => Task.FromResult(wavesA.Log.Contains("logout ann")));
    }

    [Fact]
    public void A_packet_has_one_owner()
    {
        var registry = new WorldFeatureRegistry(null!);
        registry.On<Wave>((_, _) => { });
        Assert.Throws<InvalidOperationException>(() => registry.On<Wave>((_, _) => { }));
        registry.OnBus("wave", _ => Task.CompletedTask);
        Assert.Throws<InvalidOperationException>(() => registry.OnBus("wave", _ => Task.CompletedTask));
    }

    private async Task<EntryClient> JoinAsync(WorldEntryService gateway, WebApplication server, string userId, string? characterId = null)
    {
        var client = await ConnectAsync(Port(server));
        Assert.Equal(EnterResultCodes.Ok, (await client.EnterAsync((await EnterAsync(gateway, userId, characterId)).Ticket)).Code);
        return client;
    }

    /// <summary>모든 때에 예외를 던지는 기능 — 다른 기능 · 입장을 막지 않아야 한다.</summary>
    private sealed class Broken(WorldFeatureContext context, ILogger<Broken> logger) : WorldFeature(context, logger)
    {
        protected internal override void OnEntered(WorldPlayer player) => throw new InvalidOperationException("일부러");

        protected internal override Task OnReadyAsync(WorldPlayer player) => throw new InvalidOperationException("일부러");

        protected internal override Task RunAsync(CancellationToken stopping) => throw new InvalidOperationException("일부러");

        protected internal override void OnLeaving(WorldPlayer player) => throw new InvalidOperationException("일부러");

        protected internal override void Housekeep() => throw new InvalidOperationException("일부러");
    }

    private sealed class Waves(WorldFeatureContext context, WorldInventory inventory, WorldUserRouter router, ILogger<Waves> logger) : WorldFeature(context, logger)
    {
        private const string Topic = "test.wave";

        public ConcurrentQueue<string> Log { get; } = new();

        public ConcurrentQueue<string> Received { get; } = new();

        public bool Running { get; private set; }

        protected internal override void Register(WorldFeatureRegistry registry)
        {
            Assert.NotNull(inventory); // 프레임워크의 기능을 받아 쓴다
            registry.On<Wave>((player, wave) => _ = router.SendAsync(player.CharacterId, [wave.Text], new WorldBusMessage
            {
                Kind = WorldBusMessageKind.Feature, Topic = Topic, UserId = wave.Text, Payload = $"{player.ChatName} waves ({++player.State<Count>().Value})",
            }));
            registry.OnBus(Topic, message =>
            {
                Received.Enqueue(message.Payload);
                if (Players.TryGet(message.UserId, out var player))
                {
                    Players.Send(player, new ChatMessage { Text = message.Payload });
                }

                return Task.CompletedTask;
            });
        }

        protected internal override async Task RunAsync(CancellationToken stopping)
        {
            Running = true;
            await Task.Delay(Timeout.Infinite, stopping);
        }

        protected internal override void OnEntered(WorldPlayer player) => Log.Enqueue("entered " + player.UserId);

        protected internal override void OnReattached(WorldPlayer player) => Log.Enqueue("reattached " + player.UserId);

        protected internal override void OnLeaving(WorldPlayer player) => Log.Enqueue("leaving " + player.UserId);

        protected internal override Task OnReadyAsync(WorldPlayer player)
        {
            Log.Enqueue("ready " + player.UserId);
            return Task.CompletedTask;
        }

        protected internal override Task OnLogoutAsync(WorldPlayer player)
        {
            Log.Enqueue("logout " + player.UserId);
            return Task.CompletedTask;
        }

        private sealed class Count
        {
            public int Value { get; set; }
        }
    }

    /// <summary>게임이 정한 패킷 (프레임워크 스키마에 없는 ID).</summary>
    private sealed class Wave : IWorldMessage
    {
        public string Text { get; set; } = "";

        public ushort MessageId => 0x7F01;

        public int GetSize() => WorldEncoding.StringSize(Text);

        public void Write(ref WorldWriter writer) => writer.WriteString(Text);

        public void Read(ref WorldReader reader) => Text = reader.ReadString();
    }
}
