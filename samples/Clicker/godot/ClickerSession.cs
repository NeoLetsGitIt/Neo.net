using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Neo.Clicker.Client;
using Neo.Clicker.Contracts;
using Neo.Client;
using Neo.Client.Godot;
using Neo.Client.Realtime;
using Neo.Economy.Contracts;
using Neo.Identity.Contracts;

namespace NeoClicker;

/// <summary>
/// 한 플레이어의 접속: SDK(NeoClient · 실시간 연결)를 감싸 게임이 쓰는 동작만 내놓는다. UI(Main)와 시나리오(Scenario)가 함께 쓴다.
/// </summary>
public sealed class ClickerSession : IAsyncDisposable
{
    private int _batch;

    /// <param name="profile">기기 자격 파일 이름 (같으면 같은 게스트 계정).</param>
    /// <param name="tokenProfile">토큰 파일 이름 (없으면 profile) — 같은 계정의 "다른 기기"를 흉내 낼 때 다르게.</param>
    public ClickerSession(Uri server, IMainThreadDispatcher? dispatcher, string profile = "player", string? tokenProfile = null)
    {
        Neo = new NeoClient(new NeoClientOptions
        {
            BaseUrl = server,
            Language = "ko",
            ClientVersion = "1.0.0",
            DeviceName = "godot-" + profile,
            Dispatcher = dispatcher,
            TokenStore = new FileTokenStore($"user://{tokenProfile ?? profile}_tokens.json"),
            DeviceCredentialStore = new FileDeviceCredentialStore($"user://{profile}_device.json"),   // 같은 파일 = 같은 게스트 계정
            // 계약 DTO 는 소스 생성 컨텍스트로 (IL2CPP · AOT 에서도 안전). 리플렉션을 꺼 두어 컨텍스트에 빠진 타입이 바로 드러나게 한다
            JsonTypeInfoResolvers = { ClickerJsonContext.Default },
            AllowReflectionSerialization = false,
        });
        Hub = new NeoRealtimeConnection(Neo, ClickerRoutes.Hub);
    }

    public NeoClient Neo { get; }

    public NeoRealtimeConnection Hub { get; }

    public UserDto? User { get; private set; }

    /// <summary>저장된 토큰으로 이어서, 없으면 게스트로 (처음이면 기기 자격을 만들어 가입 — 그때 표시 이름 <paramref name="displayName"/>).</summary>
    public async Task<ApiResult> SignInAsync(string? displayName = null)
    {
        if (!await Neo.Auth.RestoreAsync())
        {
            var login = await Neo.Auth.LoginAsGuestAsync(displayName);
            if (login.IsFailure) return login;
        }

        var me = await Neo.Auth.MeAsync();
        if (me.IsFailure) return me;
        User = me.Value;
        return ApiResult.Success();
    }

    /// <summary>표시 이름 바꾸기 (SDK Auth.ChangeDisplayNameAsync — 규칙은 서버 Neo:Identity:DisplayName).</summary>
    public async Task<ApiResult> RenameAsync(string displayName)
    {
        var changed = await Neo.Auth.ChangeDisplayNameAsync(displayName);
        if (changed.IsFailure) return changed;
        User = changed.Value;
        return ApiResult.Success();
    }

    /// <summary>처음 가입할 때 쓸 이름 — "손님" + 네 자리.</summary>
    public static string NewGuestName() => Texts.Get("clicker.guest_name", Random.Shared.Next(1000, 10000));

    public Task<ApiResult> ConnectAsync() => Hub.StartAsync();

    public Task<IReadOnlyList<PlayerDto>> OnlinePlayersAsync() => Hub.InvokeAsync<IReadOnlyList<PlayerDto>>(ClickerRoutes.HubOnlinePlayers);

    /// <summary>접속 중인 사람 수 (SDK neo.Presence — 서버 MapNeoPresenceEndpoints).</summary>
    public async Task<long?> OnlineCountAsync()
    {
        var count = await Neo.Presence.GetOnlineCountAsync();
        return count.IsSuccess ? count.Value.Count : null;
    }

    public Task<ApiResult<List<ShopItemDto>>> ShopAsync() => Neo.GetAsync<List<ShopItemDto>>(ClickerRoutes.Shop);

    /// <summary>모은 클릭을 묶음 하나로 보낸다. 묶음 ID 는 새로 만들거나, 재전송이면 같은 ID 를 준다.</summary>
    /// <remarks>클릭 · 구매는 모델(samples/Clicker/model)의 액션 — 생성 클라이언트 neo.ClickerActions() 가 경로 · JSON(소스 생성) · 멱등 키를 맞춘다.</remarks>
    public Task<ApiResult<ClickResultDto>> SendClicksAsync(int count, string? batchId = null)
        => Neo.ClickerActions().SendClicksAsync(new ClickBatchRequest { BatchId = batchId ?? NewBatchId(), Count = count });

    public string NewBatchId() => $"{User?.Id}-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Interlocked.Increment(ref _batch)}";

    /// <summary>산다. 멱등 키는 "사려는 한 번"마다 하나 — 네트워크 오류로 다시 보낼 때는 같은 키를 준다.</summary>
    public Task<ApiResult<PurchaseResultDto>> BuyAsync(string itemCode, string idempotencyKey)
        => Neo.ClickerActions().PurchaseAsync(new PurchaseRequest { ItemCode = itemCode }, idempotencyKey);

    public Task<ApiResult<WalletDto>> WalletAsync() => Neo.Economy.GetWalletAsync();

    public async ValueTask DisposeAsync()
    {
        await Hub.DisposeAsync();
        Neo.Dispose();
    }
}
