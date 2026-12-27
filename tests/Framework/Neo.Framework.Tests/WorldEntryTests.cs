using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Infrastructure.Realtime;
using Neo.World;
using Neo.World.Entry;
using Neo.World.Tests;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>월드 입장 (M3) — 메모리 백플레인으로 게이트웨이 + 존 서버 여러 대 (Redis 는 Neo.Integration.Tests 의 같은 시나리오).</summary>
public sealed class WorldEntryTests : WorldEntryScenarios
{
    private readonly InMemoryWorldBackplane _backplane = new();

    private IWorldBus? _bus;

    protected override void UseBackplane(IServiceCollection services)
    {
        services.UseWorldBackplane(_backplane);
        if (_bus is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(_bus));
        }
    }

    [Fact]
    public Task Ticket_single_use_expiry_and_server() => Ticket_is_single_use_expires_and_is_bound_to_its_server();

    [Fact]
    public Task Duplicate_login_across_servers() => Duplicate_login_on_another_server_kicks_the_first_session();

    [Fact]
    public Task Sanction_kick() => Sanction_kicks_world_sessions_on_every_server();

    [Fact]
    public Task Directory_lease_expiry() => Directory_drops_servers_whose_lease_expired_and_frees_their_channels();

    [Fact]
    public Task Channel_overflow() => Full_channel_opens_a_new_channel_on_the_least_loaded_server();

    [Fact]
    public Task Cross_server_transfer() => Exit_moves_to_another_server_with_a_transfer_ticket();

    [Fact]
    public Task Same_server_transfer() => Exit_to_a_map_on_the_same_server_moves_in_memory();

    [Fact]
    public Task Cross_server_whisper() => Whisper_reaches_a_character_on_another_server();

    [Fact]
    public Task Reconnect_grace() => Reconnect_within_grace_reattaches_and_after_grace_the_character_leaves();

    [Fact]
    public Task Border_across_servers() => Border_between_servers_is_visible_and_crossed_on_a_standby_connection();

    [Fact]
    public Task Border_fallback() => Border_without_a_standby_falls_back_to_transfer_at_the_same_place();

    [Fact]
    public Task Border_cancel_and_dead_neighbor() => Walking_away_cancels_the_standby_and_a_dead_neighbor_becomes_a_wall_until_replaced();

    [Fact]
    public Task Two_people_crossing_opposite_ways_at_once()
    {
        _bus = new MeetingBus(_backplane);
        return People_crossing_opposite_ways_do_not_wait_for_each_other();
    }

    [Fact]
    public Task Border_same_server() => Border_on_the_same_server_keeps_the_connection_and_moves_the_lease();

    [Fact]
    public Task Party_across_servers() => Party_forms_across_servers_and_routes_chat_vitals_and_leader_changes();

    [Fact]
    public Task Party_transfer_reconnect_logout() => Party_survives_transfer_and_reconnect_but_not_logout();

    [Fact]
    public Task Party_instance() => Party_instance_is_opened_by_the_leader_shared_by_members_and_closed_when_empty();

    [Fact]
    public void Tickets_are_32_random_bytes_in_base64url()
    {
        var tokens = Enumerable.Range(0, 100).Select(_ => WorldEntryService.NewToken()).ToList();
        Assert.All(tokens, t => Assert.Matches("^[A-Za-z0-9_-]{43}$", t));
        Assert.Equal(100, tokens.Distinct().Count());
    }

    [Fact]
    public async Task Session_lock_changes_only_by_its_holder()
    {
        var store = new InMemoryWorldBackplane();
        var lease = new WorldSessionLease { UserId = "u", ServerId = "a", SessionId = "s1" };
        Assert.Null(await store.TryAcquireAsync(lease, TimeSpan.FromSeconds(5)));
        Assert.Equal("a", (await store.TryAcquireAsync(lease with { ServerId = "b", SessionId = "s2" }, TimeSpan.FromSeconds(5)))!.ServerId);

        Assert.False(await store.ReplaceAsync(lease with { Detached = true }, "a", "other", TimeSpan.FromSeconds(5)));
        Assert.True(await store.ReplaceAsync(lease with { Detached = true }, "a", "s1", TimeSpan.FromSeconds(5)));
        Assert.True((await store.GetAsync("u"))!.Detached);

        Assert.Equal(["x"], await store.RefreshAsync([lease, lease with { UserId = "x" }], TimeSpan.FromSeconds(5)));
        Assert.False(await store.ReleaseAsync("u", "b", null));
        Assert.False(await store.ReleaseAsync("u", "a", "s9"));
        Assert.True(await store.ReleaseAsync("u", "a", null));
        Assert.Null(await store.GetAsync("u"));
    }

    [Fact]
    public async Task Session_lock_expires_without_refresh()
    {
        var time = new ManualTime();
        var store = new InMemoryWorldBackplane(time);
        await store.TryAcquireAsync(new WorldSessionLease { UserId = "u", ServerId = "a", SessionId = "s" }, TimeSpan.FromSeconds(5));
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.Null(await store.GetAsync("u"));
        Assert.Null(await store.TryAcquireAsync(new WorldSessionLease { UserId = "u", ServerId = "b", SessionId = "t" }, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Gateway_registers_the_world_connection_manager_for_sanctions()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNeoWorldGateway(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        Assert.IsType<WorldConnectionManager>(Assert.Single(provider.GetServices<IAdditionalConnectionManager>()));
    }

    /// <summary>HTTP 입장 API: 로그인 필요 · 캐릭터 소유 · 서버 없음 · 성공 응답 모양.</summary>
    [Fact]
    public async Task Enter_endpoint_issues_a_ticket_for_the_signed_in_user()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddNeoWorldGateway(builder.Configuration);
        builder.Services.UseWorldBackplane(_backplane);
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("test", null);
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapNeoWorldEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/" + WorldRoutes.Enter, new WorldEnterRequest("ivy"))).StatusCode);

        http.DefaultRequestHeaders.Add("X-User", "ivy");
        var noServer = await http.PostAsJsonAsync("/" + WorldRoutes.Enter, new WorldEnterRequest("ivy"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, noServer.StatusCode);
        Assert.Equal(WorldEntryErrors.NoServer, JsonDocument.Parse(await noServer.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());

        var notMine = await http.PostAsJsonAsync("/" + WorldRoutes.Enter, new WorldEnterRequest("someone-else"));
        Assert.Equal(HttpStatusCode.NotFound, notMine.StatusCode);

        await _backplane.RegisterAsync(new WorldServerInfo { ServerId = "z1", Host = "zone-1.test", TcpPort = 7777, TcpTls = true, WebSocketUrl = "wss://zone-1.test/world", Maps = [1] }, TimeSpan.FromMinutes(1));
        var ok = await http.PostAsJsonAsync("/" + WorldRoutes.Enter, new WorldEnterRequest("ivy"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var grant = (await ok.Content.ReadFromJsonAsync<WorldEntryGrant>())!;
        Assert.Equal(("zone-1.test", 7777, "wss://zone-1.test/world", (ushort)1, (ushort)1, 30), (grant.Host, grant.Port, grant.WsUrl, grant.MapId, grant.Channel, grant.ExpiresInSeconds));
        Assert.True(grant.Tls);

        var ticket = (await _backplane.ConsumeAsync(grant.Ticket))!;
        Assert.Equal(("ivy", "ivy", "z1"), (ticket.UserId, ticket.CharacterId, ticket.ServerId));
        Assert.Null(await _backplane.ConsumeAsync(grant.Ticket)); // 한 번만
        await app.StopAsync();
    }

    private sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-User", out var user))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "test")));
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Redis 에 JSON 으로 넣는 값이 그대로 돌아온다 (RedisWorldBackplane 과 같은 직렬화 설정).</summary>
    [Fact]
    public void Backplane_records_round_trip_as_json()
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var server = new WorldServerInfo { ServerId = "z", Host = "h", TcpPort = 7, TcpTls = true, WebSocketUrl = "wss://h/world", Maps = [1, 2], Sessions = 3, TickHeadroom = 0.5, Zones = new Dictionary<string, int> { ["1-1"] = 3 } };
        var back = JsonSerializer.Deserialize<WorldServerInfo>(JsonSerializer.Serialize(server, json), json)!;
        Assert.Equal(server.TcpTls, back.TcpTls);
        Assert.Equal((server.ServerId, server.Host, server.TcpPort, server.WebSocketUrl, server.Sessions, server.TickHeadroom), (back.ServerId, back.Host, back.TcpPort, back.WebSocketUrl, back.Sessions, back.TickHeadroom));
        Assert.Equal([1, 2], back.Maps.Select(m => (int)m));
        Assert.Equal(3, back.PlayersIn(new ZoneId(1, 1)));

        var ticket = new WorldTicket { UserId = "u", CharacterId = "c", ServerId = "z", MapId = 2, Channel = 3, Instance = 4, X = 1.5f, IssuedAt = DateTimeOffset.UnixEpoch };
        var text = JsonSerializer.Serialize(ticket, json);
        Assert.DoesNotContain("\"zone\"", text);
        Assert.Equal(ticket, JsonSerializer.Deserialize<WorldTicket>(text, json));

        var lease = new WorldSessionLease { UserId = "u", ServerId = "z", SessionId = "s", CharacterId = "c", MapId = 2, Channel = 1, Detached = true };
        Assert.Equal(lease, JsonSerializer.Deserialize<WorldSessionLease>(JsonSerializer.Serialize(lease, json), json));

        var message = new WorldBusMessage { Kind = WorldBusMessageKind.Kick, UserId = "u", Reason = "duplicate", RequestId = "r", ReplyTo = "z" };
        Assert.Equal(message, JsonSerializer.Deserialize<WorldBusMessage>(JsonSerializer.Serialize(message, json), json));
    }

    [Fact]
    public void Zone_exit_contains_its_rectangle()
    {
        var exit = new ZoneExit { X = 10, Z = 20, Width = 2, Height = 3 };
        Assert.True(exit.Contains(10, 20));
        Assert.True(exit.Contains(11.9f, 22.9f));
        Assert.False(exit.Contains(12, 20));
        Assert.False(exit.Contains(10, 19.9f));
    }

    /// <summary>넘기는 메시지를 둘이 모일 때까지 붙잡는다 — 두 서버가 모두 자기 사용자의 잠금을 쥔 채 상대의 답을 기다리게.</summary>
    private sealed class MeetingBus(IWorldBus inner) : IWorldBus
    {
        private readonly TaskCompletionSource _met = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _handOffs;

        public async Task PublishAsync(string? serverId, WorldBusMessage message, CancellationToken cancellationToken = default)
        {
            if (message.Kind == WorldBusMessageKind.BorderHandOff)
            {
                if (Interlocked.Increment(ref _handOffs) == 2)
                {
                    _met.TrySetResult();
                }

                await _met.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            await inner.PublishAsync(serverId, message, cancellationToken);
        }

        public Task<IAsyncDisposable> SubscribeAsync(string serverId, Func<WorldBusMessage, Task> handler, CancellationToken cancellationToken = default)
            => inner.SubscribeAsync(serverId, handler, cancellationToken);
    }
}

public sealed class WorldOptionsBindingTests
{
    [Fact]
    public void Gateway_and_zone_server_in_one_process_bind_lists_once()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Neo:World:Zones:0:MapId"] = "1",
            ["Neo:World:Combat:Items:0:Id"] = "1001",
            ["Neo:World:Combat:Monsters:0:Id"] = "1",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNeoWorldGateway(configuration);
        services.AddNeoWorld(configuration);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<WorldOptions>>().Value;

        // 두 번 묶으면 목록이 두 배가 되어 겹치는 ID 로 검증에 걸렸다
        Assert.Single(options.Zones);
        Assert.Single(options.Combat.Items);
        Assert.Single(options.Combat.Monsters);
    }
}
