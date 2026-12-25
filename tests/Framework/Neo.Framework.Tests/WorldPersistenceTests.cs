using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Core.Results;
using Neo.Data.EntityFramework;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Guild;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Tests;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>
/// 월드 저장 · 원장 (M4) — SQLite 파일 DB 하나를 게이트웨이 · 존 서버들이 같이 쓴다 (실제 Kestrel · TCP).
/// 입장 때 읽기, 주기 · 퇴장 · 존 이동 · kick · 유예 끝 · 정상 종료 저장, 크래시(저장 없이 죽음) 뒤 손실 범위와 골드 복사 없음.
/// </summary>
#if NEO_INTEGRATION_TESTS
// Neo.Integration.Tests 는 이 파일을 함께 컴파일해 Redis 백플레인으로 돌린다 — 거기서는 internal 이라 xUnit 이 메모리 그대로 다시 찾지 않는다
#pragma warning disable xUnit1000 // 일부러 internal — 테스트 클래스가 아니다
internal
#else
public
#endif
partial class WorldPersistenceTests : WorldEntryScenarios
{
    private readonly InMemoryWorldBackplane _memory = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"neo-world-{Guid.NewGuid():N}.db");
    private TimeSpan _saveInterval = TimeSpan.FromMilliseconds(300);
    private TimeSpan _goldInterval = TimeSpan.FromMilliseconds(200);
    private bool _created;
    private Action<WorldOptions>? _world;

    private string Connection => new SqliteConnectionStringBuilder { DataSource = _path, DefaultTimeout = 60, Pooling = false }.ToString();

    /// <summary>게이트웨이 · 존 서버가 함께 쓰는 백플레인 (기본은 프로세스 메모리 — Neo.Integration.Tests 는 같은 시나리오를 실제 Redis 로 돌린다).</summary>
    protected override void UseBackplane(IServiceCollection services) => services.UseWorldBackplane(_memory);

    /// <summary>테스트가 직접 들여다보는 세션 잠금 · 디렉터리 (<see cref="UseBackplane"/> 와 같은 저장소).</summary>
    protected virtual IWorldSessionStore Sessions => _memory;

    /// <inheritdoc cref="Sessions"/>
    protected virtual IWorldDirectory Directory => _memory;

    protected override void ConfigureGateway(IServiceCollection services)
    {
        AddDatabase(services);
        services.AddNeoWorldCharacters<WorldDbTestContext>();
        services.AddNeoWorldGuilds<WorldDbTestContext>();
        services.AddNeoWorldAuctions<WorldDbTestContext>();
    }

    protected override void ConfigureServer(WorldBuilder world)
    {
        AddDatabase(world.Services);
        world.Services.AddNeoWorldCharacters<WorldDbTestContext>();
        world.Services.AddNeoWorldGuilds<WorldDbTestContext>();
        world.Services.AddNeoWorldAuctions<WorldDbTestContext>();
        if (_ledgerHook is { } hook)
        {
            // 존 서버의 원장 호출을 가로챈다 (거래 반영을 붙잡거나 응답을 잃게) — 원장 구현은 그대로
            var inner = world.Services.Last(d => d.ServiceType == typeof(ILedgerService));
            world.Services.Replace(ServiceDescriptor.Singleton<ILedgerService>(sp => new HookedLedger((ILedgerService)ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!), hook)));
        }

        world.AddPersistence();
        var save = _saveInterval;
        var gold = _goldInterval;
        var configure = _world;
        world.Services.PostConfigure<WorldOptions>(o =>
        {
            o.Persistence.SaveInterval = save;
            o.Persistence.GoldFlushInterval = gold;
            configure?.Invoke(o);
        });
    }

    private void AddDatabase(IServiceCollection services)
    {
        var connection = Connection;
        services.AddNeoDbContext<WorldDbTestContext>((_, o) => o.UseSqlite(connection));
        services.AddNeoEconomy<WorldDbTestContext>(configure: o => o.MaxConcurrencyRetries = 200);
        if (!_created)
        {
            _created = true;
            var setup = new ServiceCollection();
            setup.AddLogging();
            setup.AddNeoDbContext<WorldDbTestContext>((_, o) => o.UseSqlite(connection));
            using var sp = setup.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WorldDbTestContext>();
            db.Database.EnsureCreated();
            db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        }
    }

    [Fact]
    public async Task Database_checks_on_sqlite_file()
    {
        AddDatabase(new ServiceCollection()); // 파일 DB 만들기
        var services = new ServiceCollection();
        services.AddLogging();
        AddDatabase(services);
        await using var sp = services.BuildServiceProvider();
        await WorldDatabaseChecks.RunAsync(sp);
    }

    [Fact]
    public async Task Enter_loads_the_last_saved_position_and_leaving_saves_it()
    {
        // 주기 저장을 끈다 — 켜 두면 입장 직후 주기 저장(입장 위치)이 먼저 버전을 올려, 아래 기다림이 퇴장 저장 전에 끝날 수 있다 (50번에 2번꼴로 실패했다)
        _saveInterval = TimeSpan.FromHours(1);
        var a = await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.Zero);
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "ana", "Ana");

        var grant = await EnterAsync(gateway.GetRequiredService<WorldEntryService>(), "ana", hero.CharacterId);
        var client = await ConnectAsync(grant.Port);
        var entered = await client.EnterAsync(grant.Ticket);
        Assert.True(entered.Ok);
        Assert.True(Host(a).TryGetCharacter("ana", out var state));
        Assert.Equal("Ana", state.Name);

        await client.SendAsync(new MoveInput { Seq = 1, X = Q16.Encode(Q16.Decode(entered.Spawn.X, 0, 128) + 0.3f, 0, 128), Z = entered.Spawn.Z });
        await client.WaitForAsync<MoveAck>();
        client.Dispose(); // 유예 0 — 바로 퇴장 · 저장

        await WaitUntilAsync(async () => (await Store(gateway).GetAsync(hero.Id))!.Version > hero.Version);
        var saved = (await Store(gateway).GetAsync(hero.Id))!;
        Assert.Equal(1, saved.MapId);
        Assert.Equal(Q16.Decode(entered.Spawn.X, 0, 128) + 0.3f, saved.X, 0.01f);

        // 다시 들어가면 저장한 곳에서
        var again = await EnterAsync(gateway.GetRequiredService<WorldEntryService>(), "ana", hero.CharacterId);
        var second = await ConnectAsync(again.Port);
        var back = await second.EnterAsync(again.Ticket);
        Assert.Equal(Q16.Encode(saved.X, 0, 128), back.Spawn.X);
        Assert.Equal(Q16.Encode(saved.Z, 0, 128), back.Spawn.Z);

        // 남의 캐릭터 · 없는 캐릭터는 게이트웨이가 거절한다
        Assert.Equal(WorldEntryErrors.CharacterNotFound, (await gateway.GetRequiredService<WorldEntryService>().EnterAsync("someone", hero.CharacterId)).Error);
        Assert.Equal(WorldEntryErrors.CharacterNotFound, (await gateway.GetRequiredService<WorldEntryService>().EnterAsync("ana", Guid.NewGuid().ToString("N"))).Error);
    }

    [Fact]
    public async Task Periodic_save_writes_only_changed_characters()
    {
        var a = await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "bo", "Bo");
        var client = await EnterWorldAsync(gateway, "bo", hero.CharacterId);

        Assert.True(Host(a).TryGetCharacter("bo", out var state));
        var before = Host(a).Persistence!.SaveCount;
        state.Update(c =>
        {
            c.Level = 5;
            c.Exp = 900;
            c.Progress.Quests["intro"] = 3;
            c.Progress.Bound["potion.small"] = 2;
        });
        await WaitUntilAsync(async () => (await Store(gateway).GetAsync(hero.Id))!.Level == 5);
        // 저장 수는 DB 에 쓴 뒤에 오른다 — DB 에 보여도 아직 안 셌을 수 있다 (기다리지 않으면 아래의 "쓰지 않는다" 가 그 한 번을 센다)
        await WaitUntilAsync(() => Task.FromResult(Host(a).Persistence!.SaveCount > before && !state.IsDirty));
        var saved = (await Store(gateway).GetAsync(hero.Id))!;
        Assert.Equal(900, saved.Exp);
        Assert.Equal(3, CharacterProgress.FromJson(saved.Progress).Quests["intro"]);
        Assert.False(state.IsDirty);

        // 바뀐 것이 없으면 쓰지 않는다
        var writes = Host(a).Persistence!.SaveCount;
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(writes, Host(a).Persistence!.SaveCount);
        GC.KeepAlive(client);
    }

    [Fact]
    public async Task Transfer_to_another_server_saves_before_the_handover()
    {
        _saveInterval = TimeSpan.FromHours(1); // 주기 저장 없이 — 이동 저장만
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 20 };
        var a = await StartServerAsync("zone-a", [1], exits: [(1, exit)]);
        var b = await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "cy", "Cy");

        var grant = await EnterAsync(gateway.GetRequiredService<WorldEntryService>(), "cy", hero.CharacterId);
        var client = await ConnectAsync(grant.Port);
        var entered = await client.EnterAsync(grant.Ticket);
        Assert.True(Host(a).TryGetCharacter("cy", out var state));
        state.Update(c => c.Level = 9);
        Host(a).Persistence!.Economy.AddGold(hero.CharacterId, 25);

        await client.SendAsync(new MoveInput { Seq = 1, X = Q16.Encode(64.3f, 0, 128), Z = entered.Spawn.Z });
        var transfer = await client.WaitForAsync<Transfer>();

        // Transfer 를 받았을 때는 이미 저장 · 골드 반영이 끝났다 (도착 맵 · 위치로)
        var saved = (await Store(gateway).GetAsync(hero.Id))!;
        Assert.Equal((2, 10f, 20f, 9), (saved.MapId, saved.X, saved.Z, saved.Level));
        Assert.Equal(25, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold"));

        var moved = await ConnectAsync(transfer.Port);
        Assert.True((await moved.EnterAsync(transfer.Ticket)).Ok);
        Assert.True(Host(b).TryGetCharacter("cy", out var arrived));
        Assert.Equal(9, arrived.Level);
        Assert.Equal(saved.Version, arrived.Version);
    }

    [Fact]
    public async Task Duplicate_login_kick_saves_before_the_new_server_loads()
    {
        _saveInterval = TimeSpan.FromHours(1);
        var a = await StartServerAsync("zone-a", [1]);
        var b = await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var first = await CreateAsync(gateway, "di", "Di");
        var other = (await gateway.GetRequiredService<ICharacterStore>().CreateAsync("di", "DiAlt", 2, -1, -1, 4)).Value!;

        var onA = await EnterWorldAsync(gateway, "di", first.CharacterId);
        Assert.True(Host(a).TryGetCharacter("di", out var state));
        state.Update(c => c.Level = 7);
        Host(a).Persistence!.Economy.AddGold(first.CharacterId, 3);

        // 같은 계정이 다른 캐릭터로 서버 B 에 — A 가 저장 · 골드 반영 · 잠금 해제를 마친 뒤 들어간다
        var onB = await EnterWorldAsync(gateway, "di", other.CharacterId);
        Assert.Equal(WorldKickReasons.Duplicate, (await onA.WaitForAsync<Kicked>()).Reason);
        Assert.Equal(7, (await Store(gateway).GetAsync(first.Id))!.Level);
        Assert.Equal(3, await Ledger(gateway).GetBalanceAsync(first.CharacterId, AssetKinds.Currency, "gold"));
        Assert.True(Host(b).TryGetCharacter("di", out var now));
        Assert.Equal(other.Id, now.Id);

        // 다시 첫 캐릭터로 (B 를 kick) — 저장한 진행을 읽는다
        var back = await EnterWorldAsync(gateway, "di", first.CharacterId);
        Assert.True(Host(a).TryGetCharacter("di", out var reloaded));
        Assert.Equal(7, reloaded.Level);
        GC.KeepAlive(onB);
        GC.KeepAlive(back);
    }

    [Fact]
    public async Task Crash_loses_at_most_the_last_interval_and_never_duplicates_gold()
    {
        var a = await StartServerAsync("zone-a", [1], o =>
        {
            o.ServerLease = TimeSpan.FromSeconds(1);
            o.SessionLease = TimeSpan.FromSeconds(1);
        });
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "eo", "Eo");
        var client = await EnterWorldAsync(gateway, "eo", hero.CharacterId);
        Assert.True(Host(a).TryGetCharacter("eo", out var state));

        // 저장 · 반영된 진행
        state.Update(c => c.Level = 3);
        Host(a).Persistence!.Economy.AddGold(hero.CharacterId, 10);
        await WaitUntilAsync(async () => (await Store(gateway).GetAsync(hero.Id))!.Level == 3
            && await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold") == 10);

        // 마지막 간격의 진행 — 저장 · 반영 전에 서버가 죽는다
        state.Update(c => c.Level = 4);
        Host(a).Persistence!.Economy.AddGold(hero.CharacterId, 5);
        Host(a).SimulateCrash();
        client.Dispose();

        // 임대가 끝나면 다른 서버로 들어간다 — 마지막 저장본 (레벨 3) · 원장(골드 10, 5 는 잃고 복사는 없다)
        var b = await StartServerAsync("zone-b", [1]);
        await WaitUntilAsync(async () => await Sessions.GetAsync("eo") is null
            && !(await Directory.GetServersAsync()).Any(s => s.ServerId == "zone-a"));
        var onB = await EnterWorldAsync(gateway, "eo", hero.CharacterId);
        Assert.True(Host(b).TryGetCharacter("eo", out var recovered));
        Assert.Equal(3, recovered.Level);
        Assert.Equal(10, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold"));

        // 새 서버에서 더 얻고 나가면 그대로 쌓인다
        Host(b).Persistence!.Economy.AddGold(hero.CharacterId, 1);
        await WaitUntilAsync(async () => await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold") == 11);
        Assert.All((await Ledger(gateway).GetLedgerAsync(hero.CharacterId)).Entries, e => Assert.Equal(WorldLedgerReasons.Loot, e.Reason));
        GC.KeepAlive(onB);
    }

    [Fact]
    public async Task Graceful_shutdown_and_grace_expiry_save()
    {
        _saveInterval = TimeSpan.FromHours(1);
        _goldInterval = TimeSpan.FromHours(1);
        var a = await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.FromMilliseconds(500));
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "fy", "Fy");
        var other = await CreateAsync(gateway, "gu", "Gu");

        // 재접속 유예가 끝나 퇴장 — 저장
        var leaving = await EnterWorldAsync(gateway, "fy", hero.CharacterId);
        Assert.True(Host(a).TryGetCharacter("fy", out var state));
        state.Update(c => c.Level = 2);
        leaving.Dispose();
        await WaitUntilAsync(async () => await Sessions.GetAsync("fy") is null);
        Assert.Equal(2, (await Store(gateway).GetAsync(hero.Id))!.Level);

        // 정상 종료 — 접속 중인 캐릭터 저장 · 골드 반영 · 잠금 해제
        var staying = await EnterWorldAsync(gateway, "gu", other.CharacterId);
        Assert.True(Host(a).TryGetCharacter("gu", out var guState));
        guState.Update(c => c.Level = 6);
        Host(a).Persistence!.Economy.AddGold(other.CharacterId, 4);
        await a.StopAsync();
        Assert.Equal(6, (await Store(gateway).GetAsync(other.Id))!.Level);
        Assert.Equal(4, await Ledger(gateway).GetBalanceAsync(other.CharacterId, AssetKinds.Currency, "gold"));
        Assert.Null(await Sessions.GetAsync("gu"));
        GC.KeepAlive(staying);
    }

    [Fact]
    public async Task Version_conflict_is_logged_and_not_overwritten()
    {
        var a = await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "ha", "Ha");
        var client = await EnterWorldAsync(gateway, "ha", hero.CharacterId);
        Assert.True(Host(a).TryGetCharacter("ha", out var state));

        // 다른 곳(운영 도구 등)이 먼저 저장했다. 읽고 쓰는 사이에 존 서버의 주기 저장이 끼면 이쪽이 지므로 다시 읽어 쓴다
        await WaitUntilAsync(async () =>
        {
            var current = (await Store(gateway).GetAsync(hero.Id))!;
            return (await Store(gateway).SaveAsync(new CharacterSnapshot(hero.Id, current.Version, 1, 1, 1, 50, 0, "{}"))).Status == CharacterSaveStatus.Saved;
        });

        state.Update(c => c.Level = 2);
        await WaitUntilAsync(() => Task.FromResult(state.Conflicted));
        Assert.Equal(50, (await Store(gateway).GetAsync(hero.Id))!.Level);
        GC.KeepAlive(client);
    }

    /// <summary>게이트웨이 캐릭터 API: 목록 · 만들기(이름 규칙 · 고유 · 상한) · 지우기(접속 중이면 409) · 지갑.</summary>
    [Fact]
    public async Task Character_endpoints()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddNeoWorldGateway(builder.Configuration);
        builder.Services.PostConfigure<WorldOptions>(o => o.Persistence.MaxCharactersPerAccount = 2);
        UseBackplane(builder.Services);
        AddDatabase(builder.Services);
        builder.Services.AddNeoWorldCharacters<WorldDbTestContext>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("test", null);
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapNeoWorldCharacterEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        var route = "/" + WorldCharacterRoutes.Characters;

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(route)).StatusCode);
        http.DefaultRequestHeaders.Add("X-User", "ivy");

        var created = await http.PostAsJsonAsync(route, new CreateCharacterRequest("Ivy"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ivy = (await created.Content.ReadFromJsonAsync<CharacterDto>())!;
        Assert.Equal(("Ivy", 1, 1), (ivy.Name, ivy.MapId, ivy.Level));

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(route, new CreateCharacterRequest("a"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(route, new CreateCharacterRequest("no spaces"))).StatusCode);
        await AssertProblemAsync(await http.PostAsJsonAsync(route, new CreateCharacterRequest("IVY")), HttpStatusCode.Conflict, WorldCharacterErrors.NameTaken);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsJsonAsync(route, new CreateCharacterRequest("Ivy2"))).StatusCode);
        await AssertProblemAsync(await http.PostAsJsonAsync(route, new CreateCharacterRequest("Ivy3")), HttpStatusCode.Conflict, WorldCharacterErrors.Limit);

        var list = (await http.GetFromJsonAsync<List<CharacterDto>>(route))!;
        Assert.Equal(["Ivy", "Ivy2"], list.Select(c => c.Name));

        // 지갑 (원장 — 소유자 = 캐릭터 ID)
        await app.Services.GetRequiredService<ILedgerService>().ApplyAsync(new LedgerOperation(ivy.Id, "test.grant", "w1", [AssetChange.Currency("gold", 12)]));
        var wallet = (await http.GetFromJsonAsync<WalletDto>("/" + WorldCharacterRoutes.WalletOf(ivy.Id)))!;
        Assert.Equal(12, Assert.Single(wallet.Currencies).Amount);

        // 접속 중(세션 잠금)이면 지울 수 없다
        await Sessions.TryAcquireAsync(new WorldSessionLease { UserId = "ivy", ServerId = "z", SessionId = "s", CharacterId = ivy.Id }, TimeSpan.FromMinutes(1));
        await AssertProblemAsync(await http.DeleteAsync("/" + WorldCharacterRoutes.Of(ivy.Id)), HttpStatusCode.Conflict, WorldCharacterErrors.Online);
        await Sessions.ReleaseAsync("ivy", "z", null);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync("/" + WorldCharacterRoutes.Of(ivy.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync("/" + WorldCharacterRoutes.Of(ivy.Id))).StatusCode);

        // 남의 캐릭터 지갑은 404
        http.DefaultRequestHeaders.Remove("X-User");
        http.DefaultRequestHeaders.Add("X-User", "mallory");
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/" + WorldCharacterRoutes.WalletOf(list[1].Id))).StatusCode);
        await app.StopAsync();
    }

    // ── 도우미 ───────────────────────────────────────────────

    [Fact]
    public async Task Killing_a_monster_grants_exp_gold_and_a_drop_and_equipping_it_raises_attack()
    {
        _world = o =>
        {
            o.Combat.Items.Add(new ItemDefinition { Id = 1001, Name = "검", Slot = EquipSlots.Weapon, Attack = 10 });
            o.Combat.Items.Add(new ItemDefinition { Id = 7, Name = "돌" });
            o.Combat.Monsters.Add(new MonsterDefinition
            {
                Id = 1, MaxHp = 1, AggroRadius = 0, Exp = 150, GoldMin = 5, GoldMax = 5, RespawnSeconds = 600,
                Drops = { new MonsterDrop { Item = 1001 } },
            });
            var zone = o.Zones[0];
            zone.SpawnX = 64;
            zone.SpawnZ = 64;
            zone.Monsters.Add(new ZoneMonsterSpawn { Type = 1, X = 65, Z = 64, Radius = 0 });
        };
        await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "rex", "Rex");
        var client = await EnterWorldAsync(gateway, "rex", hero.CharacterId);

        // 입장: 레벨 1 · 기본 능력치 · 빈 가방
        Assert.Equal(1, (await client.WaitForAsync<Progress>()).Level);
        Assert.Equal(0, (await client.WaitForAsync<Stats>()).Attack);
        Assert.Empty((await client.WaitForAsync<Inventory>()).Items);

        // 몬스터를 친다 — HP 1 이라 한 번에 죽는다
        var monster = (await client.WaitForAsync<AoiUpdate>(u => u.Appear.Any(e => e.Kind == (byte)EntityKind.Monster))).Appear.First(e => e.Kind == (byte)EntityKind.Monster);
        await client.SendAsync(new UseSkill { Seq = 1, SkillId = 1, TargetId = monster.Id });
        Assert.Equal(SkillResultCodes.Ok, (await client.WaitForAsync<SkillResult>()).Code);

        // 경험치 150: 레벨 1 → 2 (100) 에 50 남음
        var progress = await client.WaitForAsync<Progress>(p => p.Gained > 0);
        Assert.Equal((2, 50u, 150u), (progress.Level, progress.Exp, progress.Gained));

        // 아이템은 원장에 반영한 뒤에 · 골드는 모아서
        var loot = await client.WaitForAsync<LootReceived>();
        Assert.Equal((monster.Id, 5u), (loot.SourceId, loot.Gold));
        Assert.Equal([(1001, 1u)], loot.Items.Select(i => ((int)i.ItemId, i.Count)));
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Item, "item.1001"));
        var bag = await client.WaitForAsync<Inventory>(i => i.Items.Count > 0);
        Assert.Equal((1001, 1u), ((int)bag.Items[0].ItemId, bag.Items[0].Count));
        Assert.Equal(5u, bag.Gold);
        await WaitUntilAsync(async () => await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold") == 5);

        // 레벨 업 능력치: 공격력 +2
        Assert.Equal(2, (await client.WaitForAsync<Stats>(s => s.Attack > 0)).Attack);

        // 낄 수 없는 것 · 모르는 것 · 빈 칸
        await client.SendAsync(new Equip { ItemId = 7 });
        Assert.Equal(EquipResultCodes.NotEquippable, (await client.WaitForAsync<EquipResult>()).Code);
        await client.SendAsync(new Equip { ItemId = 999 });
        Assert.Equal(EquipResultCodes.UnknownItem, (await client.WaitForAsync<EquipResult>()).Code);
        await client.SendAsync(new Unequip { Slot = EquipSlots.Armor });
        Assert.Equal(EquipResultCodes.EmptySlot, (await client.WaitForAsync<EquipResult>()).Code);

        // 낀다: 공격력 2 + 10, 가방에 장비 칸이 보인다
        await client.SendAsync(new Equip { ItemId = 1001 });
        var equipped = await client.WaitForAsync<EquipResult>();
        Assert.Equal((EquipResultCodes.Ok, EquipSlots.Weapon), (equipped.Code, equipped.Slot));
        Assert.Equal(12, (await client.WaitForAsync<Stats>(s => s.Attack == 12)).Attack);
        var worn = await client.WaitForAsync<Inventory>(i => i.Equipped.Count > 0);
        Assert.Equal((EquipSlots.Weapon, (ushort)1001), (worn.Equipped[0].Slot, worn.Equipped[0].ItemId));

        // 나가면 레벨 · 경험치 · 장비가 저장된다
        client.Dispose();
        await WaitUntilAsync(async () => (await Store(gateway).GetAsync(hero.Id)) is { Level: 2, Exp: 50 } saved
            && CharacterProgress.FromJson(saved.Progress).Equipped.GetValueOrDefault("weapon") == "item.1001");

        // 다시 들어오면 장비 능력치가 그대로
        var again = await EnterWorldAsync(gateway, "rex", hero.CharacterId);
        Assert.Equal(12, (await again.WaitForAsync<Stats>(s => s.Attack == 12)).Attack);
        Assert.Equal(2, (await again.WaitForAsync<Progress>()).Level);
    }

    [Fact]
    public void Exp_curve_and_item_validation()
    {
        var combat = new WorldCombatOptions { ExpBase = 100, ExpGrowth = 1.5, MaxLevel = 3 };
        Assert.Equal([100L, 150L, 0L], [combat.ExpToNext(1), combat.ExpToNext(2), combat.ExpToNext(3)]);
        Assert.Equal("item.5", new ItemDefinition { Id = 5 }.ResolvedCode);

        combat.Items.Add(new ItemDefinition { Id = 1, Code = "bad code" });
        Assert.Throws<InvalidOperationException>(combat.Validate);
        combat.Items[0] = new ItemDefinition { Id = 1 };
        combat.Monsters.Add(new MonsterDefinition { Id = 1, Drops = { new MonsterDrop { Item = 2 } } });
        Assert.Throws<InvalidOperationException>(combat.Validate);
        combat.Monsters[0].Drops[0].Item = 1;
        combat.Validate();
    }

    [Fact]
    public async Task Leaving_from_an_instance_only_map_saves_the_return_point()
    {
        _saveInterval = TimeSpan.FromHours(1);
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 3, TargetX = 5, TargetZ = 5, Instance = ZoneInstanceMode.Solo };
        await StartServerAsync("zone-a", [1, 3], o => o.ReconnectGrace = TimeSpan.Zero, exits: [(1, exit)], options: o =>
        {
            var map = o.Zones.First(z => z.MapId == 3);
            map.InstanceOnly = true;
            map.ReturnMapId = 1;
            map.ReturnX = 20;
            map.ReturnZ = 30;
        });
        var gateway = Gateway();
        var hero = await CreateAsync(gateway, "ivy", "Ivy");
        var client = await EnterWorldAsync(gateway, "ivy", hero.CharacterId);
        var spawn = client.Received<EnterResult>().Single().Spawn;

        // 같은 서버 — 메모리 이동으로 혼자 쓰는 인스턴스에
        await client.SendAsync(new MoveInput { Seq = 1, X = Q16.Encode(64.3f, 0, 128), Z = spawn.Z });
        var inside = await client.WaitForAsync<ZoneInfo>(z => z.MapId == 3);
        Assert.NotEqual(0u, inside.Instance);
        client.Dispose();

        await WaitUntilAsync(async () => (await Store(gateway).GetAsync(hero.Id))!.Version > hero.Version);
        var saved = (await Store(gateway).GetAsync(hero.Id))!;
        Assert.Equal((1, 20f, 30f), (saved.MapId, saved.X, saved.Z));
    }

    [Fact]
    public async Task Party_members_nearby_share_exp_and_round_robin_splits_gold_and_takes_turns_for_items()
    {
        _world = o =>
        {
            o.Combat.Items.Add(new ItemDefinition { Id = 7, Name = "돌" });
            o.Combat.Monsters.Add(new MonsterDefinition
            {
                Id = 1, MaxHp = 1, AggroRadius = 0, Exp = 100, GoldMin = 11, GoldMax = 11, RespawnSeconds = 1,
                Drops = { new MonsterDrop { Item = 7 } },
            });
            var zone = o.Zones[0];
            zone.SpawnX = 64;
            zone.SpawnZ = 64;
            zone.Monsters.Add(new ZoneMonsterSpawn { Type = 1, X = 66, Z = 64, Radius = 0 });
            o.Party.ShareRadius = 20;
            o.Party.ExpBonusPerMember = 0.1;
        };
        await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        var a = await EnterWorldAsync(gateway, "pia", pia.CharacterId);
        var b = await EnterWorldAsync(gateway, "bo", bo.CharacterId);

        await a.SendAsync(new PartyInvite { Target = "bo" });
        await b.SendAsync(new PartyRespond { From = (await b.WaitForAsync<PartyInvited>()).FromId, Accept = true });
        await a.WaitForAsync<PartyState>(s => s.Members.Count == 2);
        await a.SendAsync(new PartySetLoot { Rule = PartyLootRules.RoundRobin });
        await b.WaitForAsync<PartyState>(s => s.LootRule == PartyLootRules.RoundRobin);

        async Task KillAsync(uint seq)
        {
            var monster = (await a.WaitForAsync<AoiUpdate>(u => u.Appear.Any(e => e.Kind == (byte)EntityKind.Monster))).Appear.First(e => e.Kind == (byte)EntityKind.Monster);
            await a.SendAsync(new UseSkill { Seq = (ushort)seq, SkillId = 1, TargetId = monster.Id });
        }

        // 둘 다 근처 — 경험치는 100 × 1.1 / 2 = 55 씩, 골드 11 은 6 (잡은 사람) · 5
        await KillAsync(1);
        Assert.Equal(55u, (await a.WaitForAsync<Progress>(p => p.Gained > 0)).Gained);
        Assert.Equal(55u, (await b.WaitForAsync<Progress>(p => p.Gained > 0)).Gained);
        var first = await a.WaitForAsync<LootReceived>();
        Assert.Equal(6u, first.Gold);
        Assert.Single(first.Items);                     // 첫 차례는 잡은 사람
        Assert.Equal(5u, (await b.WaitForAsync<LootReceived>()).Gold);

        // 다음 몬스터의 아이템은 bo 차례
        await KillAsync(2);
        Assert.Single((await b.WaitForAsync<LootReceived>(l => l.Items.Count > 0)).Items);
        await WaitUntilAsync(async () => await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Item, "item.7") == 1
            && await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.7") == 1);
        await WaitUntilAsync(async () => await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold") == 12
            && await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Currency, "gold") == 10);
    }

    private static ICharacterStore Store(ServiceProvider gateway) => gateway.GetRequiredService<ICharacterStore>();

    private static ILedgerService Ledger(ServiceProvider gateway) => gateway.GetRequiredService<ILedgerService>();

    private static async Task<CharacterRecord> CreateAsync(ServiceProvider gateway, string userId, string name)
    {
        var result = await gateway.GetRequiredService<WorldCharacterService>().CreateAsync(userId, name);
        Assert.True(result.IsSuccess, result.Error.Code);
        return result.Value!;
    }

    private async Task<EntryClient> EnterWorldAsync(ServiceProvider gateway, string userId, string characterId)
    {
        var grant = await EnterAsync(gateway.GetRequiredService<WorldEntryService>(), userId, characterId);
        var client = await ConnectAsync(grant.Port);
        var result = await client.EnterAsync(grant.Ticket);
        Assert.True(result.Ok, $"입장 실패 코드 {result.Code}");
        return client;
    }

    /// <summary>들어와서 가방을 받을 때까지 기다린다 (빈 가방도 한 번 온다). 그 전에 골드 · 아이템을 쓰는 요청은 Loading 으로 거절된다.</summary>
    private async Task<EntryClient> EnterWithBagAsync(ServiceProvider gateway, string userId, string characterId)
    {
        var client = await EnterWorldAsync(gateway, userId, characterId);
        await client.WaitForAsync<Inventory>();
        return client;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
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
}

/// <summary>쓰기마다 늦는 저장소 (느린 DB).</summary>
internal sealed class SlowCharacterStore(ICharacterStore inner, TimeSpan delay) : ICharacterStore
{
    public Task<IReadOnlyList<CharacterRecord>> ListAsync(string userId, CancellationToken cancellationToken = default) => inner.ListAsync(userId, cancellationToken);

    public Task<CharacterRecord?> FindByNameAsync(string name, CancellationToken cancellationToken = default) => inner.FindByNameAsync(name, cancellationToken);

    public Task<CharacterRecord?> GetAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetAsync(id, cancellationToken);

    public Task<Result<CharacterRecord>> CreateAsync(string userId, string name, int mapId, float x, float z, int maxPerAccount, CancellationToken cancellationToken = default)
        => inner.CreateAsync(userId, name, mapId, x, z, maxPerAccount, cancellationToken);

    public Task<bool> DeleteAsync(string userId, Guid id, CancellationToken cancellationToken = default) => inner.DeleteAsync(userId, id, cancellationToken);

    public async Task<CharacterSaveResult> SaveAsync(CharacterSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        await Task.Delay(delay, cancellationToken);
        return await inner.SaveAsync(snapshot, cancellationToken);
    }
}

/// <summary>저장 작업자 단독: 주기 저장(기다리지 않음) · 퇴장 저장(기다림) · 바뀐 것만 · 충돌이면 멈춤.</summary>
public sealed class WorldCharacterSaverTests
{
    [Fact]
    public async Task Leave_save_jumps_ahead_of_a_full_periodic_queue()
    {
        // 플레이어가 많아 주기 저장이 밀려 있어도 퇴장 저장은 바로 쓴다 (기다리면 시간을 넘겨 잠금이 저장 전에 넘어간다)
        var store = new SlowCharacterStore(new InMemoryCharacterStore(), TimeSpan.FromMilliseconds(20));
        var saver = new WorldCharacterSaver(store, new WorldPersistenceOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<WorldCharacterSaver>.Instance);
        var crowd = new List<WorldCharacterState>();
        for (var i = 0; i < 100; i++)
        {
            var state = new WorldCharacterState((await store.CreateAsync("u" + i, "Crowd" + i, 1, -1, -1, 4)).Value!);
            state.Update(c => c.Level = 2);
            crowd.Add(state);
        }

        var leaver = new WorldCharacterState((await store.CreateAsync("leaver", "Leaver", 1, -1, -1, 4)).Value!);
        saver.Start();
        Assert.All(crowd, c => Assert.True(saver.TryEnqueue(c)));   // 100 × 20ms = 2초어치가 밀려 있다
        Assert.True(saver.TryEnqueue(leaver));                       // 퇴장하는 캐릭터의 주기 저장도 줄에 있다

        leaver.Update(c => c.Level = 9);
        leaver.Close(2, 8, 96);
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await saver.SaveAsync(leaver, TimeSpan.FromSeconds(1)));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(1), $"{started.Elapsed}");

        await saver.StopAsync();
        var saved = (await store.GetAsync(leaver.Id))!;
        Assert.Equal((2, 9, 2L), (saved.MapId, saved.Level, saved.Version)); // 줄에 있던 주기 저장은 퇴장 뒤라 버렸다 (한 번만 썼다)
        Assert.All(crowd, c => Assert.Equal(2, c.Version));
    }

    [Fact]
    public async Task Closed_character_ignores_periodic_positions_and_saves_where_it_left()
    {
        // 주기 저장이 위치를 묻는 동안 존 이동(퇴장 저장 · 잠금 넘김)이 끼어들면, 늦게 온 옛 위치가 도착 맵을 덮어쓰고 한 번 더 써서는 안 된다
        var store = new InMemoryCharacterStore();
        var record = (await store.CreateAsync("u", "Mover", 1, 10, 10, 4)).Value!;
        var state = new WorldCharacterState(record);
        var saver = new WorldCharacterSaver(store, new WorldPersistenceOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<WorldCharacterSaver>.Instance);
        saver.Start();

        Assert.True(state.TrySetPosition(1, 50, 60));     // 평소 주기 저장
        state.Close(2, 8, 96);                              // 존 이동: 도착 맵으로 닫는다
        Assert.True(await saver.SaveAsync(state, TimeSpan.FromSeconds(2)));
        Assert.False(state.TrySetPosition(1, 188, 96));   // 늦게 온 출발 맵 위치 — 무시
        Assert.True(state.Closed);
        Assert.False(state.IsDirty);                        // 주기 저장(SaveInBackground)이 다시 쓸 것이 없다

        var saved = (await store.GetAsync(record.Id))!;
        Assert.Equal((2, 8f, 96f, 2L), (saved.MapId, saved.X, saved.Z, saved.Version));
        await saver.StopAsync();
    }

    [Fact]
    public async Task Saver_writes_only_changed_characters_and_stops_on_conflict()
    {
        var store = new InMemoryCharacterStore();
        var record = (await store.CreateAsync("u", "Probe", 1, -1, -1, 4)).Value!;
        var state = new WorldCharacterState(record);
        var saver = new WorldCharacterSaver(store, new WorldPersistenceOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<WorldCharacterSaver>.Instance);
        saver.Start();
        state.Update(c => c.Level = 4);
        Assert.True(saver.TryEnqueue(state));
        for (var i = 0; i < 200 && saver.SaveCount == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(4, (await store.GetAsync(record.Id))!.Level);
        Assert.False(state.IsDirty);
        Assert.Equal(2, state.Version);

        Assert.True(await saver.SaveAsync(state, TimeSpan.FromSeconds(2))); // 바뀐 것 없음 — 쓰지 않는다
        Assert.Equal(1, saver.SaveCount);

        await store.SaveAsync(new CharacterSnapshot(record.Id, 2, 1, 0, 0, 77, 0, "{}")); // 다른 곳이 먼저
        state.Update(c => c.Level = 5);
        Assert.False(await saver.SaveAsync(state, TimeSpan.FromSeconds(2)));
        Assert.True(state.Conflicted);
        Assert.Equal(77, (await store.GetAsync(record.Id))!.Level);
        await saver.StopAsync();
    }
}
