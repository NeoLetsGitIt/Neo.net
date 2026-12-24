// 월드 입장 시나리오 (M3) — 메모리 백플레인(Neo.Framework.Tests)과 Redis(Neo.Integration.Tests, 링크한 같은 파일)에서 같이 돈다.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Realtime;
using Neo.World;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Tests;

/// <summary>
/// 게이트웨이 + 존 서버 여러 대 (실제 Kestrel · TCP): 티켓 일회용 · 만료 · 다른 서버, 서버 간 중복 접속 kick, 제재 kick,
/// 디렉터리 임대 만료, 채널 정원 → 새 채널, 서버 간 존 이동, 재접속 유예 안 · 밖.
/// 백플레인(디렉터리 · 티켓 · 세션 잠금 · 메시지)은 파생 클래스가 정한다.
/// </summary>
public abstract partial class WorldEntryScenarios : IAsyncDisposable
{
    private readonly List<WebApplication> _servers = [];
    private readonly List<ServiceProvider> _providers = [];
    private readonly List<EntryClient> _clients = [];

    /// <summary>디렉터리 · 티켓 · 세션 잠금 · 메시지 저장소를 붙인다 (게이트웨이 · 존 서버 모두 같은 것을 보게).</summary>
    protected abstract void UseBackplane(IServiceCollection services);

    /// <summary>게이트웨이에 더 붙일 것 (캐릭터 저장소 등).</summary>
    protected virtual void ConfigureGateway(IServiceCollection services)
    {
    }

    /// <summary>존 서버에 더 붙일 것 (저장 등).</summary>
    protected virtual void ConfigureServer(WorldBuilder world)
    {
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        foreach (var server in _servers)
        {
            await server.StopAsync();
            await server.DisposeAsync();
        }

        foreach (var provider in _providers)
        {
            await provider.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    // ── 시나리오 ───────────────────────────────────────────────

    protected async Task Ticket_is_single_use_expires_and_is_bound_to_its_server()
    {
        var a = await StartServerAsync("zone-a", [1]);
        var b = await StartServerAsync("zone-b", [2]);
        // 수명은 넉넉히 — 느린 CI 에서 서버 둘을 띄우고 붙는 동안 앞 티켓들이 만료되지 않게
        var gateway = Gateway(o => o.TicketLifetime = TimeSpan.FromSeconds(3));
        var entry = gateway.GetRequiredService<WorldEntryService>();

        // 정상 입장
        var grant = await EnterAsync(entry, "alice");
        Assert.Equal(Port(a), grant.Port);
        var first = await ConnectAsync(grant.Port);
        Assert.Equal(EnterResultCodes.Ok, (await first.EnterAsync(grant.Ticket)).Code);

        // 같은 티켓 다시 — 이미 사용
        var again = await ConnectAsync(grant.Port);
        Assert.Equal(EnterResultCodes.InvalidTicket, (await again.EnterAsync(grant.Ticket)).Code);

        // 다른 서버에 들고 가면 거절 (티켓은 서버 전용)
        var other = await EnterAsync(entry, "bob");
        var wrong = await ConnectAsync(Port(b));
        Assert.Equal(EnterResultCodes.WrongServer, (await wrong.EnterAsync(other.Ticket)).Code);

        // 만료
        var late = await EnterAsync(entry, "carol");
        await Task.Delay(TimeSpan.FromSeconds(3.5));
        var expired = await ConnectAsync(late.Port);
        Assert.Equal(EnterResultCodes.InvalidTicket, (await expired.EnterAsync(late.Ticket)).Code);
    }

    protected async Task Duplicate_login_on_another_server_kicks_the_first_session()
    {
        var a = await StartServerAsync("zone-a", [1]);
        var b = await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();
        var sessions = gateway.GetRequiredService<IWorldSessionStore>();

        var grantA = await EnterAsync(entry, "dana", "dana@1");
        var onA = await ConnectAsync(grantA.Port);
        Assert.True((await onA.EnterAsync(grantA.Ticket)).Ok);
        Assert.Equal("zone-a", (await sessions.GetAsync("dana"))!.ServerId);

        // 같은 계정 · 다른 캐릭터로 다른 서버(맵 2)에 — A 의 세션이 정리된 뒤에 들어간다
        var grantB = await EnterAsync(entry, "dana", "dana@2");
        Assert.Equal(Port(b), grantB.Port);
        var onB = await ConnectAsync(grantB.Port);
        Assert.True((await onB.EnterAsync(grantB.Ticket)).Ok);

        Assert.Equal(WorldKickReasons.Duplicate, (await onA.WaitForAsync<Kicked>()).Reason);
        Assert.Equal((byte)WorldDisconnectReason.Duplicate, (await onA.WaitForAsync<Disconnect>()).Reason);
        Assert.True(await onA.WaitClosedAsync());
        Assert.False(Host(a).TryGetPlayer("dana", out _));
        Assert.True(Host(b).TryGetPlayer("dana", out _));
        var lease = (await sessions.GetAsync("dana"))!;
        Assert.Equal("zone-b", lease.ServerId);
        Assert.Equal("dana@2", lease.CharacterId);
    }

    protected async Task Sanction_kicks_world_sessions_on_every_server()
    {
        var a = await StartServerAsync("zone-a", [1]);
        await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();

        var grant = await EnterAsync(entry, "erin");
        var client = await ConnectAsync(grant.Port);
        Assert.True((await client.EnterAsync(grant.Ticket)).Ok);

        // 제재(SanctionService)가 부르는 것과 같은 경로
        foreach (var manager in gateway.GetServices<IAdditionalConnectionManager>())
        {
            await manager.DisconnectUserAsync("erin", WorldKickReasons.Sanctioned);
        }

        Assert.Equal(WorldKickReasons.Sanctioned, (await client.WaitForAsync<Kicked>()).Reason);
        Assert.Equal((byte)WorldDisconnectReason.Sanctioned, (await client.WaitForAsync<Disconnect>()).Reason);
        await WaitUntilAsync(async () => await gateway.GetRequiredService<IWorldSessionStore>().GetAsync("erin") is null);
        Assert.False(Host(a).TryGetPlayer("erin", out _));
    }

    protected async Task Directory_drops_servers_whose_lease_expired_and_frees_their_channels()
    {
        var gateway = Gateway();
        var directory = gateway.GetRequiredService<IWorldDirectory>();
        var placement = gateway.GetRequiredService<WorldPlacement>();

        // 죽을 서버: 짧은 임대로 올리고 채널 1 을 잡는다 (갱신하지 않는다)
        await directory.RegisterAsync(new WorldServerInfo { ServerId = "dead", Host = "127.0.0.1", TcpPort = 1, Maps = [1] }, TimeSpan.FromMilliseconds(500));
        Assert.True(await directory.TryClaimChannelAsync(1, 1, "dead"));
        Assert.Contains(await directory.GetServersAsync(), s => s.ServerId == "dead");
        Assert.False(await directory.TryClaimChannelAsync(1, 1, "someone-else"));

        var live = await StartServerAsync("zone-live", [1]);
        await Task.Delay(TimeSpan.FromSeconds(1));

        Assert.DoesNotContain(await directory.GetServersAsync(), s => s.ServerId == "dead");
        var placed = await placement.PlaceAsync(1);
        Assert.NotNull(placed);
        Assert.Equal("zone-live", placed.Value.Server.ServerId);
        Assert.Equal(new ZoneId(1, 1), placed.Value.Zone); // 죽은 서버의 채널 1 을 비우고 다시 썼다
        Assert.Equal("zone-live", (await directory.GetChannelsAsync(1))[1]);

        // 정상 종료한 서버는 바로 빠진다
        await live.StopAsync();
        Assert.DoesNotContain(await directory.GetServersAsync(), s => s.ServerId == "zone-live");
        Assert.Null(await placement.PlaceAsync(1));
    }

    protected async Task Full_channel_opens_a_new_channel_on_the_least_loaded_server()
    {
        await StartServerAsync("zone-a", [1], o => o.ChannelCapacity = 2);
        await StartServerAsync("zone-b", [1], o => o.ChannelCapacity = 2);
        var gateway = Gateway(o => o.ChannelCapacity = 2);
        var entry = gateway.GetRequiredService<WorldEntryService>();
        var directory = gateway.GetRequiredService<IWorldDirectory>();

        var placed = new List<WorldEntryGrant>();
        foreach (var (user, index) in new[] { "u1", "u2", "u3" }.Select((u, i) => (u, i)))
        {
            var grant = await EnterAsync(entry, user);
            placed.Add(grant);
            var client = await ConnectAsync(grant.Port);
            Assert.True((await client.EnterAsync(grant.Ticket)).Ok);

            // 존 서버가 디렉터리에 인원을 올릴 때까지 (배치는 올린 인원으로 한다)
            var key = new ZoneId(grant.MapId, grant.Channel).ToString();
            var expected = placed.Count(g => g.Channel == grant.Channel);
            await WaitUntilAsync(async () => (await directory.GetServersAsync()).Sum(s => s.Zones.TryGetValue(key, out var n) ? n : 0) == expected);
        }

        Assert.Equal([1, 1, 2], placed.Select(g => (int)g.Channel));
        Assert.Equal(placed[0].Port, placed[1].Port);
        Assert.NotEqual(placed[0].Port, placed[2].Port); // 새 채널은 한가한 다른 서버에
        var channels = await directory.GetChannelsAsync(1);
        Assert.Equal(2, channels.Count);
        Assert.NotEqual(channels[1], channels[2]);
    }

    protected async Task Whisper_reaches_a_character_on_another_server()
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
        var bob = await Enter("bob", "bob@2");       // 서버 B

        // 다른 서버 — 이름은 대소문자를 가리지 않고, 받은 쪽의 정확한 이름으로 돌아온다
        await alice.SendAsync(new ChatSend { Channel = Neo.World.Chat.ChatChannels.Whisper, Target = "BOB@2", Text = "안녕 밥" });
        var received = await bob.WaitForAsync<ChatMessage>();
        Assert.Equal((Neo.World.Chat.ChatChannels.Whisper, "alice@1", "bob@2", "안녕 밥"), (received.Channel, received.From, received.To, received.Text));
        var echo = await alice.WaitForAsync<ChatMessage>();
        Assert.Equal(("alice@1", "bob@2", "안녕 밥"), (echo.From, echo.To, echo.Text));

        // 같은 서버
        await bob.SendAsync(new ChatSend { Channel = Neo.World.Chat.ChatChannels.Whisper, Target = "alice@1", Text = "답장" });
        Assert.Equal("답장", (await alice.WaitForAsync<ChatMessage>(m => m.From == "bob@2")).Text);
        await carol.SendAsync(new ChatSend { Channel = Neo.World.Chat.ChatChannels.Whisper, Target = "alice@1", Text = "옆자리" });
        Assert.Equal("carol@1", (await alice.WaitForAsync<ChatMessage>(m => m.Text == "옆자리")).From);

        // 아무 서버에도 없는 이름 — 응답 대기 시간이 지나면 거절
        await alice.SendAsync(new ChatSend { Channel = Neo.World.Chat.ChatChannels.Whisper, Target = "nobody", Text = "거기 누구" });
        Assert.Equal(Neo.World.Chat.ChatResultCodes.TargetNotFound, (await alice.WaitForAsync<ChatResult>()).Code);
        Assert.DoesNotContain(bob.Received<ChatMessage>(), m => m.Text == "거기 누구");
        Assert.DoesNotContain(carol.Received<ChatMessage>(), m => m.Text == "거기 누구");
    }

    protected async Task Exit_moves_to_another_server_with_a_transfer_ticket()
    {
        // 맵 1 (서버 A) 입장 위치(64, 64) 바로 옆에 맵 2 로 가는 출구, 맵 2 는 서버 B
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 20 };
        var a = await StartServerAsync("zone-a", [1], exits: [(1, exit)]);
        var b = await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();
        var sessions = gateway.GetRequiredService<IWorldSessionStore>();

        var grant = await EnterAsync(entry, "finn");
        var client = await ConnectAsync(grant.Port);
        var entered = await client.EnterAsync(grant.Ticket);
        Assert.True(entered.Ok);

        await client.SendAsync(new MoveInput { Seq = 1, X = Q16.Encode(64.3f, 0, 128), Z = entered.Spawn.Z });
        var transfer = await client.WaitForAsync<Transfer>();
        Assert.Equal(Port(b), transfer.Port);
        Assert.Equal(2, transfer.MapId);
        Assert.Equal((byte)WorldDisconnectReason.Transferred, (await client.WaitForAsync<Disconnect>()).Reason);
        Assert.True(await client.WaitClosedAsync());
        Assert.False(Host(a).TryGetPlayer("finn", out _));
        Assert.Equal("zone-b", (await sessions.GetAsync("finn"))!.ServerId); // 잠금은 B 로 넘어갔다 (아직 아무도 없음)

        var moved = await ConnectAsync(transfer.Port);
        var arrived = await moved.EnterAsync(transfer.Ticket);
        Assert.True(arrived.Ok);
        Assert.Equal(2, (await moved.WaitForAsync<ZoneInfo>()).MapId);
        Assert.Equal(Q16.Encode(10, 0, 128), arrived.Spawn.X); // 출구의 도착 위치
        Assert.Equal(Q16.Encode(20, 0, 128), arrived.Spawn.Z);
        Assert.True(Host(b).TryGetPlayer("finn", out _));
        await WaitUntilAsync(async () => (await sessions.GetAsync("finn"))?.SessionId is { Length: > 0 });
    }

    protected async Task Exit_to_a_map_on_the_same_server_moves_in_memory()
    {
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 3 };
        var a = await StartServerAsync("zone-a", [1, 3], exits: [(1, exit)]);
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();

        var grant = await EnterAsync(entry, "gina");
        var client = await ConnectAsync(grant.Port);
        var entered = await client.EnterAsync(grant.Ticket);
        await client.SendAsync(new MoveInput { Seq = 1, X = Q16.Encode(64.3f, 0, 128), Z = entered.Spawn.Z });

        // 같은 연결에서 새 존의 EnterResult · ZoneInfo
        var info = await client.WaitForAsync<ZoneInfo>(i => i.MapId == 3);
        Assert.Equal(1, info.Channel);
        Assert.Equal(2, client.Received<EnterResult>().Count(r => r.Ok));
        Assert.Empty(client.Received<Transfer>());
        Assert.Equal(3, (await gateway.GetRequiredService<IWorldSessionStore>().GetAsync("gina"))!.MapId);
        Assert.True(Host(a).TryGetPlayer("gina", out _));
    }

    protected async Task Reconnect_within_grace_reattaches_and_after_grace_the_character_leaves()
    {
        var a = await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.FromSeconds(3));
        var gateway = Gateway();
        var entry = gateway.GetRequiredService<WorldEntryService>();
        var sessions = gateway.GetRequiredService<IWorldSessionStore>();

        var grant = await EnterAsync(entry, "hana");
        var first = await ConnectAsync(grant.Port);
        var entered = await first.EnterAsync(grant.Ticket);
        first.Dispose();

        // 끊겨도 캐릭터는 남는다 — 잠금은 "유예 중"
        await WaitUntilAsync(async () => (await sessions.GetAsync("hana"))?.Detached == true);
        Assert.True(Host(a).TryGetPlayer("hana", out var detached) && detached);

        // 유예 안 재입장: 같은 서버 · 같은 존 · 같은 엔터티
        var again = await EnterAsync(entry, "hana");
        Assert.Equal(grant.Port, again.Port);
        Assert.Equal(grant.Channel, again.Channel);
        var second = await ConnectAsync(again.Port);
        var back = await second.EnterAsync(again.Ticket);
        Assert.True(back.Ok);
        Assert.Equal(entered.EntityId, back.EntityId);
        await WaitUntilAsync(async () => (await sessions.GetAsync("hana"))?.Detached == false); // 잠금은 입장 응답 직후에 고친다

        // 다시 끊고 유예가 끝나면 나간다 (잠금도 풀린다)
        second.Dispose();
        await WaitUntilAsync(async () => (await sessions.GetAsync("hana"))?.Detached == true);
        await WaitUntilAsync(async () => await sessions.GetAsync("hana") is null, TimeSpan.FromSeconds(10));
        Assert.False(Host(a).TryGetPlayer("hana", out _));

        var fresh = await EnterAsync(entry, "hana");
        var third = await ConnectAsync(fresh.Port);
        var newcomer = await third.EnterAsync(fresh.Ticket);
        Assert.True(newcomer.Ok);
        Assert.NotEqual(entered.EntityId, newcomer.EntityId); // 새 캐릭터 엔터티
    }

    // ── 도우미 ───────────────────────────────────────────────

    /// <summary>테스트 캐릭터: <c>{사용자}@{맵}</c> 또는 사용자 ID 그대로(맵 1).</summary>
    private sealed class TestCharacters : IWorldCharacterResolver
    {
        public Task<WorldCharacter?> ResolveAsync(string userId, string characterId, CancellationToken cancellationToken = default)
        {
            if (characterId == userId)
            {
                return Task.FromResult<WorldCharacter?>(new WorldCharacter(characterId, 1));
            }

            var parts = characterId.Split('@');
            return Task.FromResult(parts.Length == 2 && parts[0] == userId && ushort.TryParse(parts[1], out var map)
                ? new WorldCharacter(characterId, map)
                : null);
        }
    }

    private static Dictionary<string, string?> EntrySettings(string? serverId = null) => new()
    {
        ["Neo:World:Entry:ServerId"] = serverId,
        ["Neo:World:Entry:PublicHost"] = "127.0.0.1",
        ["Neo:World:Entry:RefreshInterval"] = "00:00:00.200",
        ["Neo:World:Entry:ServerLease"] = "00:00:02",
        ["Neo:World:Entry:SessionLease"] = "00:00:05",
        ["Neo:World:Entry:ReconnectGrace"] = "00:00:02",
        ["Neo:World:Entry:KickTimeout"] = "00:00:05",
    };

    protected ServiceProvider Gateway(Action<WorldEntryOptions>? entry = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(EntrySettings()).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNeoWorldGateway(configuration);
        if (entry is not null)
        {
            services.PostConfigure<WorldOptions>(o => entry(o.Entry));
        }

        UseBackplane(services);
        services.Replace(ServiceDescriptor.Singleton<IWorldCharacterResolver, TestCharacters>());
        ConfigureGateway(services);
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider;
    }

    protected async Task<WebApplication> StartServerAsync(string serverId, ushort[] maps, Action<WorldEntryOptions>? entry = null, (ushort Map, ZoneExit Exit)[]? exits = null, Action<WorldOptions>? options = null)
    {
        var port = FreePort();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        if (Environment.GetEnvironmentVariable("NEO_TEST_LOG") is { Length: > 0 } logFile)
        {
            builder.Logging.AddProvider(new FileLog(logFile, serverId)); // 디버깅: 서버 로그를 파일로
        }
        var settings = EntrySettings(serverId);
        settings["Neo:World:TcpAddress"] = "127.0.0.1";
        settings["Neo:World:TcpPort"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        settings["Neo:World:WebSocketPath"] = "";
        settings["Neo:World:Workers"] = "1";
        for (var i = 0; i < maps.Length; i++)
        {
            settings[$"Neo:World:Zones:{i}:MapId"] = maps[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings[$"Neo:World:Zones:{i}:Width"] = "128";
            settings[$"Neo:World:Zones:{i}:Height"] = "128";
        }

        builder.Configuration.AddInMemoryCollection(settings);
        var world = builder.Services.AddNeoWorld(builder.Configuration).AddEntry();
        builder.Services.PostConfigure<WorldOptions>(o =>
        {
            entry?.Invoke(o.Entry);
            foreach (var (map, exit) in exits ?? [])
            {
                o.Zones.First(z => z.MapId == map).Exits.Add(exit);
            }

            options?.Invoke(o);
        });
        UseBackplane(builder.Services);
        ConfigureServer(world);

        var app = builder.Build();
        app.UseNeoWorld();
        await app.StartAsync();
        _servers.Add(app);
        return app;
    }

    protected static int Port(WebApplication server) => server.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<WorldOptions>>().Value.TcpPort;

    protected static WorldEntryHost Host(WebApplication server) => server.Services.GetRequiredService<WorldEntryHost>();

    protected static async Task<WorldEntryGrant> EnterAsync(WorldEntryService entry, string userId, string? characterId = null)
    {
        var result = await entry.EnterAsync(userId, characterId ?? userId);
        Assert.True(result.Succeeded, result.Error);
        return result.Grant!;
    }

    protected async Task<EntryClient> ConnectAsync(int port)
    {
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var client = new EntryClient(tcp);
        _clients.Add(client);
        return client;
    }

    protected static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < until, "조건이 제때 맞지 않았습니다.");
            await Task.Delay(25);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class FileLog(string path, string name) : ILoggerProvider, ILogger
    {
        private static readonly Lock Gate = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Gate)
            {
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} [{name}] {logLevel}: {formatter(state, exception)} {exception}\n");
            }
        }

        public void Dispose()
        {
        }
    }

    /// <summary>원시 TCP 월드 클라이언트: 받은 메시지를 쌓아 두고 기다린다.</summary>
    protected sealed class EntryClient : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private readonly List<IWorldMessage> _received = [];
        private readonly HashSet<IWorldMessage> _consumed = new(ReferenceEqualityComparer.Instance);
        private readonly Channel<IWorldMessage> _incoming = Channel.CreateUnbounded<IWorldMessage>();
        private readonly Task _reader;
        private readonly CancellationTokenSource _stop = new();

        public EntryClient(TcpClient tcp)
        {
            _tcp = tcp;
            _stream = tcp.GetStream();
            _reader = Task.Run(ReadLoopAsync);
        }

        public Task SendAsync<T>(T message) where T : IWorldMessage
        {
            var frame = new byte[WorldFrame.HeaderSize + message.GetSize()];
            WorldFrame.Write(frame, message);
            return _stream.WriteAsync(frame).AsTask();
        }

        public async Task<EnterResult> EnterAsync(string ticket)
        {
            await SendAsync(new Enter { Ticket = ticket, SchemaHash = WorldProtocolInfo.SchemaHash, ClientVersion = "test" });
            return await WaitForAsync<EnterResult>();
        }

        public IEnumerable<T> Received<T>()
        {
            lock (_received)
            {
                return _received.OfType<T>().ToList();
            }
        }

        public async Task<T> WaitForAsync<T>(Func<T, bool>? match = null, TimeSpan? within = null) where T : IWorldMessage
        {
            match ??= _ => true;
            using var timeout = new CancellationTokenSource(within ?? TimeSpan.FromSeconds(10));
            while (true)
            {
                lock (_received)
                {
                    var index = _received.FindIndex(m => m is T t && !_consumed.Contains(m) && match(t));
                    if (index >= 0)
                    {
                        _consumed.Add(_received[index]); // 같은 메시지를 두 번 돌려주지 않는다
                        return (T)_received[index];
                    }
                }

                try
                {
                    var next = await _incoming.Reader.ReadAsync(timeout.Token);
                    lock (_received)
                    {
                        _received.Add(next);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
                {
                    throw new Xunit.Sdk.XunitException($"{typeof(T).Name} 를 받지 못했습니다 (받은 것: {string.Join(", ", Received<IWorldMessage>().Select(m => m.GetType().Name))}).");
                }
            }
        }

        /// <summary>지금까지 온 것을 <see cref="Received{T}"/> 로 옮긴다 (기다리지 않는다).</summary>
        public void Pump()
        {
            lock (_received)
            {
                while (_incoming.Reader.TryRead(out var next))
                {
                    _received.Add(next);
                }
            }
        }

        /// <summary>서버가 연결을 닫았는지 (10초 안).</summary>
        public async Task<bool> WaitClosedAsync()
        {
            var completed = await Task.WhenAny(_reader, Task.Delay(TimeSpan.FromSeconds(10)));
            return completed == _reader;
        }

        private async Task ReadLoopAsync()
        {
            var header = new byte[WorldFrame.HeaderSize];
            try
            {
                while (true)
                {
                    await _stream.ReadExactlyAsync(header, _stop.Token);
                    var id = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
                    var body = new byte[BinaryPrimitives.ReadUInt16LittleEndian(header) - 2];
                    await _stream.ReadExactlyAsync(body, _stop.Token);
                    IWorldMessage? message = id switch
                    {
                        EnterResult.TypeId => new EnterResult(),
                        ZoneInfo.TypeId => new ZoneInfo(),
                        MoveAck.TypeId => new MoveAck(),
                        AoiUpdate.TypeId => new AoiUpdate(),
                        Disconnect.TypeId => new Disconnect(),
                        Kicked.TypeId => new Kicked(),
                        Transfer.TypeId => new Transfer(),
                        BorderPrepare.TypeId => new BorderPrepare(),
                        BorderCancel.TypeId => new BorderCancel(),
                        ZoneCrossed.TypeId => new ZoneCrossed(),
                        ChatMessage.TypeId => new ChatMessage(),
                        ChatResult.TypeId => new ChatResult(),
                        SkillResult.TypeId => new SkillResult(),
                        Progress.TypeId => new Progress(),
                        LootReceived.TypeId => new LootReceived(),
                        Inventory.TypeId => new Inventory(),
                        EquipResult.TypeId => new EquipResult(),
                        Stats.TypeId => new Stats(),
                        PartyInvited.TypeId => new PartyInvited(),
                        PartyResult.TypeId => new PartyResult(),
                        PartyState.TypeId => new PartyState(),
                        PartyVitals.TypeId => new PartyVitals(),
                        TradeRequested.TypeId => new TradeRequested(),
                        TradeState.TypeId => new TradeState(),
                        TradeResult.TypeId => new TradeResult(),
                        TradeClosed.TypeId => new TradeClosed(),
                        QuestCatalog.TypeId => new QuestCatalog(),
                        QuestLog.TypeId => new QuestLog(),
                        QuestDialog.TypeId => new QuestDialog(),
                        QuestUpdated.TypeId => new QuestUpdated(),
                        QuestResult.TypeId => new QuestResult(),
                        QuestCompleted.TypeId => new QuestCompleted(),
                        GuildInvited.TypeId => new GuildInvited(),
                        GuildState.TypeId => new GuildState(),
                        GuildPresence.TypeId => new GuildPresence(),
                        GuildBank.TypeId => new GuildBank(),
                        GuildResult.TypeId => new GuildResult(),
                        StorageCatalog.TypeId => new StorageCatalog(),
                        StorageContents.TypeId => new StorageContents(),
                        StorageResult.TypeId => new StorageResult(),
                        MailCatalog.TypeId => new MailCatalog(),
                        MailList.TypeId => new MailList(),
                        MailContent.TypeId => new MailContent(),
                        MailArrived.TypeId => new MailArrived(),
                        MailResult.TypeId => new MailResult(),
                        AuctionCatalog.TypeId => new AuctionCatalog(),
                        AuctionPage.TypeId => new AuctionPage(),
                        AuctionResult.TypeId => new AuctionResult(),
                        _ => null,
                    };
                    if (message is null)
                    {
                        continue;
                    }

                    var reader = new WorldReader(body);
                    message.Read(ref reader);
                    _incoming.Writer.TryWrite(message);
                }
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
            finally
            {
                _incoming.Writer.TryComplete();
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _tcp.Dispose();
        }
    }
}
