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

/// <summary>샘플 스킬 (서버 기본 스킬과 같다 — Neo:World:Combat:Skills 를 비웠을 때).</summary>
public sealed record WanderSkill(ushort Id, string Label, float Range)
{
}

public static class WanderSkills
{
    public static readonly WanderSkill Attack = new(1, "1 공격", 3);
    public static readonly WanderSkill Smash = new(2, "2 강타", 3);
    public static readonly WanderSkill[] All = [Attack, Smash];
}

/// <summary>샘플 아이템 이름 (서버 appsettings 의 Neo:World:Combat:Items 와 같게).</summary>
public static class WanderItems
{
    public const ushort WoodenSword = 1001;
    public const ushort LeatherArmor = 1002;
    public const ushort ElderAmulet = 1003;
    public const ushort SlimeJelly = 2001;
    public const ushort WolfFang = 2002;

    public static string Name(int id) => id switch
    {
        WoodenSword => "나무 검",
        LeatherArmor => "가죽 갑옷",
        ElderAmulet => "장로의 부적",
        SlimeJelly => "슬라임 젤리",
        WolfFang => "늑대 송곳니",
        _ => $"아이템 {id}",
    };
}

/// <summary>샘플 퀘스트 ID (서버 appsettings 의 Neo:World:Quests 와 같게 — 이름 · 목표는 QuestCatalog 로 받는다).</summary>
public static class WanderQuests
{
    public const ushort Slimes = 1;
    public const ushort Jelly = 2;
    public const ushort Hunter = 3;
    public const ushort Wolves = 4;
}

/// <summary>한 플레이어: SDK(NeoClient · NeoWorld)를 감싸 게임이 쓰는 동작만 내놓는다. 화면(Main)과 시나리오(Scenario)가 함께 쓴다.</summary>
public sealed class WanderSession : IDisposable
{
    /// <summary>걷는 속도 (m/s) — 서버 최대 7.</summary>
    public const float Speed = 6f;

    /// <param name="profile">기기 자격 파일 이름 (같으면 같은 게스트 계정).</param>
    /// <param name="tokenProfile">토큰 파일 이름 (없으면 profile) — 같은 계정의 "다른 기기"를 흉내 낼 때.</param>
    /// <param name="tlsPin">존 서버 인증서의 SHA-256 지문 (자체 서명 인증서로 TLS 를 켠 서버).</param>
    public WanderSession(Uri server, IMainThreadDispatcher dispatcher, string profile = "player", string? tokenProfile = null, bool webSocket = false, string? tlsPin = null)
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
        World = new NeoWorld(Neo, new WorldConnectionOptions { ClientVersion = "neo-wander/1.0", PreferWebSocket = webSocket, TlsPinnedCertificates = tlsPin is null ? null : [tlsPin] });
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

    /// <summary>가장 가까운 살아 있는 몬스터.</summary>
    public static WorldEntity? NearestMonster(WorldConnection c) => c.Entities.All.Values
        .Where(e => e.Kind == WorldEntityKinds.Monster && e.Anim != 3 && e.HpPct > 0)
        .OrderBy(e => (e.X - c.Movement.X) * (e.X - c.Movement.X) + (e.Z - c.Movement.Z) * (e.Z - c.Movement.Z))
        .FirstOrDefault();

    /// <summary>
    /// 사냥 한 걸음 (틱마다 부른다): 타깃이 없으면 가까운 몬스터를 고르고, 멀면 다가가고, 닿으면 쿨다운이 끝날 때마다 친다.
    /// 타깃이 쓰러졌으면 true.
    /// </summary>
    public bool HuntStep(uint monsterId, double delta)
    {
        var c = Connection;
        if (c is null || c.State != WorldConnectionState.Entered || c.Combat.IsDead) return false;
        if (!c.Entities.TryGet(monsterId, out var monster) || monster.Anim == 3 || monster.HpPct == 0) return true;
        if (c.Combat.TargetId != monsterId) c.SelectTarget(monsterId);
        var dx = monster.X - c.Movement.X;
        var dz = monster.Z - c.Movement.Z;
        if (MathF.Sqrt(dx * dx + dz * dz) > WanderSkills.Attack.Range - 0.8f)
        {
            StepToward(monster.X, monster.Z, delta);
            return false;
        }

        var skill = c.Combat.CooldownOf(WanderSkills.Smash.Id) == TimeSpan.Zero ? WanderSkills.Smash : WanderSkills.Attack;
        if (c.Combat.CooldownOf(skill.Id) == TimeSpan.Zero) c.UseSkill(skill.Id, monsterId);
        return false;
    }

    /// <summary>
    /// 이 맵의 것을 지금 화면에 그려도 되는가 — 지금 맵이거나, 걸어서 이어진 대륙(초원 · 숲)의 다른 맵. 위치는 모두 대륙 좌표로 온다.
    /// 대륙에 어느 맵이 있는지는 서버가 보내지 않아 함께 갖는다 (서버 <c>Neo:World:Continents</c>).
    /// </summary>
    public static bool IsHere(WorldConnection c, int mapId)
        => c.Zone is { } zone && (zone.MapId == mapId || (zone.Continent != 0 && mapId is 1 or 2));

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
