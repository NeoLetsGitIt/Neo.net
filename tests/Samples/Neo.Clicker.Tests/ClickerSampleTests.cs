using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Neo.Clicker.Client;
using Neo.Clicker.Contracts;
using Neo.Client;
using Neo.Client.Realtime;

namespace Neo.Clicker.Tests;

/// <summary>샘플 서버를 파일 SQLite(임시 파일)로 띄운다.</summary>
public sealed class ClickerHost : WebApplicationFactory<Program>
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"neo-clicker-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("Clicker:Database", _database);

    /// <summary>
    /// 게스트 기기 자격을 메모리에 둔 클라이언트 (같은 저장소 = 같은 게스트 계정).
    /// 계약 DTO 는 소스 생성 컨텍스트로만 — 리플렉션을 꺼서 IL2CPP · AOT 와 같은 조건으로 흐름 전체를 돈다.
    /// </summary>
    public NeoClient NewClient(IDeviceCredentialStore devices, bool withContracts = true)
    {
        var options = new NeoClientOptions
        {
            BaseUrl = Server.BaseAddress,
            HttpMessageHandler = Server.CreateHandler(),
            Language = "ko",
            ClientVersion = "clicker-tests/1.0",
            DeviceCredentialStore = devices,
            AllowReflectionSerialization = false,
        };
        if (withContracts) options.JsonTypeInfoResolvers.Add(ClickerJsonContext.Default);
        return new NeoClient(options);
    }

    public NeoRealtimeConnection NewHub(NeoClient client) => new(client, ClickerRoutes.Hub, new NeoRealtimeOptions
    {
        Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets,
        ConfigureHttpConnection = http => http.WebSocketFactory = async (context, ct) =>
        {
            var token = await client.Auth.GetAccessTokenAsync(ct);
            var uri = new UriBuilder(context.Uri) { Query = new UriBuilder(context.Uri).Query.TrimStart('?') + "&access_token=" + Uri.EscapeDataString(token!) };
            return await Server.CreateWebSocketClient().ConnectAsync(uri.Uri, ct);
        },
    });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        foreach (var file in new[] { _database, _database + "-wal", _database + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    private sealed class MemoryDevices : IDeviceCredentialStore
    {
        private DeviceCredential? _credential;

        public Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_credential);

        public Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default)
        {
            _credential = credential;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            _credential = null;
            return Task.CompletedTask;
        }
    }

    public static IDeviceCredentialStore NewDevice() => new MemoryDevices();
}

public class ClickerSampleTests
{
    [Fact]
    public async Task Without_the_contracts_context_and_reflection_the_sdk_says_which_type_is_missing()
    {
        await using var host = new ClickerHost();
        using var neo = host.NewClient(ClickerHost.NewDevice(), withContracts: false);
        Assert.True((await neo.Auth.LoginAsGuestAsync()).IsSuccess);   // 프레임워크 DTO 는 SDK 컨텍스트에 있다

        var shop = await neo.GetAsync<List<ShopItemDto>>(ClickerRoutes.Shop);
        Assert.Equal(ApiErrorCodes.InvalidResponse, shop.Error!.Code);   // 응답 형식 오류로 — 메시지에 빠진 타입
        Assert.Contains("ShopItemDto", shop.Error.Message);
    }

    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
        return condition();
    }

    [Fact]
    public async Task Guest_clicks_buys_and_sees_realtime_activity()
    {
        await using var host = new ClickerHost();
        var device = ClickerHost.NewDevice();
        using var neo = host.NewClient(device);

        Assert.True((await neo.Auth.LoginAsGuestAsync("손님1234")).IsSuccess);
        var me = (await neo.Auth.MeAsync()).Value;
        Assert.Equal("손님1234", me.DisplayName);

        await using var hub = host.NewHub(neo);
        var activities = new ConcurrentQueue<ActivityDto>();
        string? kicked = null;
        hub.On<ActivityDto>(ClickerRoutes.ActivityEvent, activities.Enqueue);
        hub.Kicked += reason => kicked = reason;
        Assert.True((await hub.StartAsync()).IsSuccess);
        Assert.Contains(await hub.InvokeAsync<List<PlayerDto>>(ClickerRoutes.HubOnlinePlayers), p => p.UserId == me.Id && p.Name == "손님1234");   // GUID 가 아니라 표시 이름
        Assert.Equal(1, (await neo.Presence.GetOnlineCountAsync()).Value.Count);

        // 다른 플레이어가 들어오고 나가면 접속 · 퇴장 알림 (neo.presence) · 목록 · 수가 바뀐다
        var presence = new ConcurrentQueue<PresenceChangedMessage>();
        hub.PresenceChanged += presence.Enqueue;
        using (var otherClient = host.NewClient(ClickerHost.NewDevice()))
        {
            Assert.True((await otherClient.Auth.LoginAsGuestAsync()).IsSuccess);
            var other = (await otherClient.Auth.MeAsync()).Value;
            await using (var otherHub = host.NewHub(otherClient))
            {
                Assert.True((await otherHub.StartAsync()).IsSuccess);
                Assert.True(await WaitAsync(() => presence.Any(p => p.UserId == other.Id && p.Online)));
                var players = await hub.InvokeAsync<List<PlayerDto>>(ClickerRoutes.HubOnlinePlayers);
                Assert.Equal(new[] { me.Id, other.Id }.Order(StringComparer.Ordinal), players.Select(p => p.UserId));
                Assert.All(players, p => Assert.False(string.IsNullOrEmpty(p.Name)));
                Assert.Equal(2, (await neo.Presence.GetOnlineCountAsync()).Value.Count);
            }

            Assert.True(await WaitAsync(() => presence.Any(p => p.UserId == other.Id && !p.Online)));
            Assert.Equal(1, (await neo.Presence.GetOnlineCountAsync()).Value.Count);
        }

        // 클릭 묶음 (모델의 액션 → 생성 클라이언트 neo.ClickerActions()) — 같은 묶음 재전송은 한 번만
        var actions = neo.ClickerActions();
        var first = await actions.SendClicksAsync(new ClickBatchRequest { BatchId = "b1", Count = 20 });
        Assert.Equal(20, first.Value.Gold);
        var replay = await actions.SendClicksAsync(new ClickBatchRequest { BatchId = "b1", Count = 20 });
        Assert.True(replay.Value.Replayed);
        Assert.Equal(20, replay.Value.Gold);

        // 입력 검증은 모델의 규칙(min · max · notBlank)으로 생성 엔드포인트가 한다 → 400 + 필드 오류
        var tooMany = await actions.SendClicksAsync(new ClickBatchRequest { BatchId = "b2", Count = 500 });
        Assert.Equal(400, tooMany.Status);
        Assert.NotNull(tooMany.Error!.Field("count"));
        var blank = await actions.SendClicksAsync(new ClickBatchRequest { BatchId = " ", Count = 1 });
        Assert.NotNull(blank.Error!.Field("batchId"));

        // 사기 — 멱등 키 필수 (없이 보내면 400), 같은 키는 처음 응답 그대로
        Assert.Equal(400, (await neo.PostAsync<PurchaseRequest, PurchaseResultDto>(ClickerActionRoutes.Purchase, new PurchaseRequest { ItemCode = "sword" })).Status);
        var key = RequestOptions.NewIdempotencyKey();
        var bought = await actions.PurchaseAsync(new PurchaseRequest { ItemCode = "sword" }, key);
        Assert.Equal(new PurchaseResultDto("sword", 10, 1), bought.Value);
        Assert.Equal(new PurchaseResultDto("sword", 10, 1), (await actions.PurchaseAsync(new PurchaseRequest { ItemCode = "sword" }, key)).Value);
        Assert.Equal(404, (await actions.PurchaseAsync(new PurchaseRequest { ItemCode = "nope" }, RequestOptions.NewIdempotencyKey())).Status);

        var poor = await actions.PurchaseAsync(new PurchaseRequest { ItemCode = "crown" }, RequestOptions.NewIdempotencyKey());
        Assert.True(poor.Error!.IsInsufficientBalance);
        Assert.Equal((ClickerRoutes.Gold, 1000L, 10L), (poor.Error.Shortfall!.Code, poor.Error.Shortfall.Required, poor.Error.Shortfall.Available));

        var wallet = (await neo.Economy.GetWalletAsync()).Value;
        Assert.Equal(10, wallet.Currencies.Single(c => c.Code == ClickerRoutes.Gold).Amount);
        Assert.Equal(1, wallet.Items.Single(c => c.Code == "sword").Amount);

        Assert.True(await WaitAsync(() => activities.Any(a => a.Kind == "purchase" && a.UserId == me.Id)));
        Assert.Single(activities, a => a.Kind == "click");   // 재전송한 묶음은 알리지 않는다

        // 같은 기기 자격으로 다시 접속 → 앞 연결 kick
        using var again = host.NewClient(device);
        Assert.True((await again.Auth.LoginAsGuestAsync()).IsSuccess);
        Assert.Equal(me.Id, (await again.Auth.MeAsync()).Value.Id);
        await using var secondHub = host.NewHub(again);
        Assert.True((await secondHub.StartAsync()).IsSuccess);
        Assert.True(await WaitAsync(() => kicked is not null));
        Assert.Equal("duplicate", kicked);
    }
}
