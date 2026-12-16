using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Neo.Client;
using Neo.Client.Godot;
using Neo.Client.World;
using Neo.Identity.Contracts;

namespace NeoWander;

/// <summary>
/// 백그라운드 콜백(HTTP 응답 · 월드 메시지)을 메인 스레드로 넘기는 큐 — Main._Process 가 비운다.
/// </summary>
public sealed class MainThreadQueue : IMainThreadDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();

    public void Post(Action action) => _queue.Enqueue(action);

    public void Drain(int max = 1024)
    {
        for (var i = 0; i < max && _queue.TryDequeue(out var action); i++) action();
    }
}

/// <summary>한 플레이어: SDK(NeoClient · NeoWorld)를 감싸 게임이 쓰는 동작만 내놓는다. 화면(Main)과 시나리오(Scenario)가 함께 쓴다.</summary>
public sealed class WanderSession : IDisposable
{
    /// <summary>걷는 속도 (m/s) — 서버 최대 7.</summary>
    public const float Speed = 6f;

    /// <param name="profile">기기 자격 파일 이름 (같으면 같은 게스트 계정).</param>
    /// <param name="tokenProfile">토큰 파일 이름 (없으면 profile) — 같은 계정의 "다른 기기"를 흉내 낼 때.</param>
    public WanderSession(Uri server, IMainThreadDispatcher dispatcher, string profile = "player", string? tokenProfile = null, bool webSocket = false)
    {
        Neo = new NeoClient(new NeoClientOptions
        {
            BaseUrl = server,
            Language = "ko",
            ClientVersion = "neo-wander/1.0",
            DeviceName = "godot-" + profile,
            Dispatcher = dispatcher,
            TokenStore = new FileTokenStore($"user://wander_{tokenProfile ?? profile}_tokens.json"),
            DeviceCredentialStore = new FileDeviceCredentialStore($"user://wander_{profile}_device.json"),
        });
        World = new NeoWorld(Neo, new WorldConnectionOptions { ClientVersion = "neo-wander/1.0", PreferWebSocket = webSocket });
    }

    public NeoClient Neo { get; }

    public NeoWorld World { get; }

    public UserDto? User { get; private set; }

    public WorldConnection? Connection { get; private set; }

    public WorldCharacterDto? Character { get; private set; }

    /// <summary>저장된 토큰으로 이어서, 없으면 게스트로.</summary>
    public async Task<ApiResult> SignInAsync()
    {
        if (!await Neo.Auth.RestoreAsync())
        {
            var login = await Neo.Auth.LoginAsGuestAsync();
            if (login.IsFailure) return login;
        }

        var me = await Neo.Auth.MeAsync();
        if (me.IsFailure) return me;
        User = me.Value;
        return ApiResult.Success();
    }

    public async Task<IReadOnlyList<WorldCharacterDto>> CharactersAsync()
    {
        var list = await World.ListCharactersAsync();
        return list.IsSuccess ? list.Value : Array.Empty<WorldCharacterDto>();
    }

    public Task<ApiResult<WorldCharacterDto>> CreateAsync(string name) => World.CreateCharacterAsync(name);

    public async Task<ApiResult> EnterAsync(WorldCharacterDto character)
    {
        var entered = await World.EnterAsync(character.Id);
        if (entered.IsFailure) return entered;
        Character = character;
        Connection = entered.Value;
        return ApiResult.Success();
    }

    /// <summary>원장의 골드 (주운 골드는 서버가 10초마다 묶어 반영한 뒤에 보인다).</summary>
    public async Task<long?> WalletGoldAsync()
    {
        if (Character is null) return null;
        var wallet = await World.GetWalletAsync(Character.Id);
        return wallet.IsSuccess ? wallet.Value.Currencies.FirstOrDefault(c => c.Code == "gold")?.Amount ?? 0 : null;
    }

    /// <summary>(x, z) 쪽으로 한 걸음 (틱마다 부른다). 닿았으면 true.</summary>
    public bool StepToward(float x, float z, double delta)
    {
        var c = Connection;
        if (c is null || c.State != WorldConnectionState.Entered || c.Zone is null) return false;
        var dx = x - c.Movement.X;
        var dz = z - c.Movement.Z;
        var distance = MathF.Sqrt(dx * dx + dz * dz);
        if (distance < 0.05f) return true;
        var step = MathF.Min(Speed * (float)delta, distance);
        Step(dx / distance * step, dz / distance * step);
        return false;
    }

    /// <summary>이만큼 움직인다 (m).</summary>
    public void Step(float dx, float dz)
    {
        var c = Connection;
        if (c is null || c.State != WorldConnectionState.Entered || c.Zone is null || (dx == 0 && dz == 0)) return;
        var yaw = (byte)((MathF.Atan2(dz, dx) / (MathF.PI * 2) * 256 + 256) % 256);
        c.Move(c.Movement.X + dx, c.Movement.Z + dz, yaw);
    }

    public void Dispose()
    {
        if (Connection is { } c) _ = c.DisposeAsync().AsTask();
        Neo.Dispose();
    }
}
