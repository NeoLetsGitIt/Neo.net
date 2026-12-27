using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Neo.Client;
using Neo.Client.Godot;
using Neo.Client.World;

namespace NeoWander;

/// <summary>
/// 3D 클라이언트의 검증: 실제 서버에 새 게스트로 들어가 화면이 쓰는 길(클릭 · 길찾기 · 창)로 놀아 보고 <c>[PASS]</c>/<c>[FAIL]</c> 을 찍는다. 종료 코드 0 = 모두 통과.
/// 규칙 · 거래 · 길드 · 경매의 흐름은 2D 클라이언트의 시나리오가 확인한다 — 여기서는 3D 화면에 붙은 것만 본다.
/// <c>godot --headless --path samples/World/godot3d -- --scenario --server=http://localhost:5090</c> (<c>--shots=폴더</c> 면 화면을 저장한다 — 헤드리스가 아닐 때).
/// </summary>
public sealed class Scenario3D
{
    private readonly Main _main;
    private readonly Uri _server;
    private readonly QueueDispatcher _queue;
    private readonly bool _webSocket;
    private readonly string? _tlsPin;
    private string? _shots;
    private int _passed;
    private int _failed;

    public Scenario3D(Main main, Uri server, QueueDispatcher queue, bool webSocket, string? tlsPin)
    {
        _main = main;
        _server = server;
        _queue = queue;
        _webSocket = webSocket;
        _tlsPin = tlsPin;
    }

    public async Task<int> RunAsync(string? shots)
    {
        _shots = shots;
        GD.Print($"Neo Wander 3D 시나리오 — {_server} ({(_webSocket ? "WebSocket" : "TCP")})");
        try
        {
            await RunCoreAsync(Guid.NewGuid().ToString("N")[..6]);
        }
        catch (Exception ex)
        {
            Check("예외 없이 끝남", false, ex.ToString());
        }

        GD.Print($"[RESULT] {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private async Task RunCoreAsync(string run)
    {
        // 1) 로비 → 입장
        Check("게스트 로그인", await _main.SignInAsync());
        await _main.CreateCharacterAsync("Kai" + run);
        await ShotAsync("0-lobby");
        await _main.EnterCharacterAsync("");
        var c = _main.Connection;
        Check("입장", c?.Zone is not null);
        if (c is null) return;
        Check("초원 풍경 · 내 모습", await WaitAsync(() => _main.Map?.Id == 1 && _main.Scene is not null && MyActor() is not null, 5));
        Check("NPC 넷이 서 있다 (퀘스트 · 창고 · 우편 · 경매)", await WaitAsync(() => _main.Stage.Npcs.Select(n => n.Npc.Role).Distinct().Count() == 4, 5), $"{_main.Stage.Npcs.Count}");
        await ShotAsync("1-meadow", 2.5);

        // 2) 다른 플레이어 — 이름 · 말풍선
        using var friend = new WanderSession(_server, _queue, "scenario3d-b-" + run, webSocket: _webSocket, tlsPin: _tlsPin);
        await friend.SignInAsync();
        await friend.CreateAsync("Mina" + run);
        await friend.EnterAsync((await friend.CharactersAsync())[0]);
        Check("다른 플레이어가 이름과 함께 보인다", await WaitAsync(() => Find(e => e.Kind == WorldEntityKinds.Player && e.Name == "Mina" + run) is not null, 5));
        friend.Connection!.Say("안녕! 같이 사냥할래?");

        // 3) 클릭 이동
        var start = (c.Movement.X, c.Movement.Z);
        var clicked = _main.Camera.UnprojectPosition(new Vector3(start.X + 5, 0, start.Z - 4));
        _main.Controls.Click(clicked);
        Check("바닥을 클릭하면 길이 생긴다", _main.Controls.RouteCount > 0);
        Check("클릭한 곳까지 걷는다", await WaitAsync(() => Near(c, start.X + 5, start.Z - 4, 0.6f), 6), $"{c.Movement.X:0.0}, {c.Movement.Z:0.0}");
        await ShotAsync("2-friend");

        // 4) 장애물 돌아가기: (60,120) 12×12 숲을 가로지르는 길
        _main.Controls.MoveTo(66, 116);
        await WaitAsync(() => Near(c, 66, 116, 0.6f), 20);
        var corrections = c.Movement.Corrections;
        _main.Controls.MoveTo(66, 135);
        Check("장애물을 돌아가는 길 (꺾인다)", _main.Controls.RouteCount >= 2, $"{_main.Controls.RouteCount}");
        Check("장애물 뒤까지 간다", await WaitAsync(() => Near(c, 66, 135, 0.6f), 20), $"{c.Movement.X:0.0}, {c.Movement.Z:0.0}");
        Check("서버가 되돌리지 않았다", c.Movement.Corrections == corrections, $"{c.Movement.Corrections - corrections}회");
        await ShotAsync("3-obstacle");

        // 5) 퀘스트 NPC 방문 → 대화 창 → 받기
        var elder = _main.Stage.Npcs.First(n => n.Npc.Role == NpcRole.Quest).Npc;
        _main.Controls.Visit(elder);
        Check("NPC 에게 다가가 대화 창이 열린다", await WaitAsync(() => c.Quests.Dialog is not null && _main.Hud.OpenWindows > 0, 25));
        await ShotAsync("4-quest");
        c.AcceptQuest(WanderQuests.Slimes);
        Check("퀘스트를 받는다", await WaitAsync(() => c.Quests.Active.ContainsKey(WanderQuests.Slimes), 5));
        _main.Hud.CloseWindows();
        Check("창을 닫는다", _main.Hud.OpenWindows == 0);

        // 6) 창고 · 우편 · 경매 창
        foreach (var role in new[] { NpcRole.Storage, NpcRole.Mail, NpcRole.Auction })
        {
            var npc = _main.Stage.Npcs.First(n => n.Npc.Role == role).Npc;
            _main.Controls.Visit(npc);
            Check($"{npc.Name}: 다가가면 창이 열린다", await WaitAsync(() => _main.Hud.OpenWindows > 0 && (role != NpcRole.Storage || c.Storage.IsOpen), 20));
            await ShotAsync("5-" + role.ToString().ToLowerInvariant());
            _main.Hud.CloseWindows();
        }

        // 7) 사냥 — 몬스터를 찾아가 클릭
        foreach (var (x, z) in new[] { (110f, 96f), (130f, 70f), (130f, 125f), (70f, 70f), (40f, 96f) })
        {
            if (WanderSession.NearestMonster(c) is not null) break;
            _main.Controls.MoveTo(x, z);
            await WaitAsync(() => WanderSession.NearestMonster(c) is not null || Near(c, x, z, 1), 20);
        }

        var slime = WanderSession.NearestMonster(c);
        Check("몬스터가 이름 · 종류와 함께 보인다", slime is { Name.Length: > 0, Type: > 0 }, slime?.Name);
        if (slime is null) return;
        _main.Controls.MoveTo(slime.X, slime.Z);
        await WaitAsync(() => Distance(c, slime.X, slime.Z) < 9, 20);
        slime = WanderSession.NearestMonster(c) ?? slime;
        var body = _main.Stage.Actors.First(a => a.Key == slime.Id).Value;
        Check("화면에서 몬스터를 집는다", _main.Stage.PickEntity(_main.Camera.UnprojectPosition(body.Position + Vector3.Up * 0.5f)) != 0);
        var attacked = false;
        var kills = 0;
        c.Combat.CombatEvent += e =>
        {
            if (e.SourceId != c.EntityId) return;
            attacked = true;
            if (((WorldCombatFlags)e.Flags & WorldCombatFlags.Killed) != 0) kills++;
        };
        _main.Controls.Click(_main.Camera.UnprojectPosition(body.Position + Vector3.Up * 0.5f));
        Check("클릭하면 쫓아가 친다", await WaitAsync(() => attacked, 15));
        Check("피해 숫자가 뜬다", await WaitAsync(() => _main.Overlay.FloatCount > 0, 2));
        _main.Controls.Cast(WanderSkills.Smash);
        await ShotAsync("6-hunt", 0.35);
        Check("공격 애니메이션", await WaitAsync(() => MyActor()?.Animation.Contains("Attack", StringComparison.Ordinal) == true, 6), MyActor()?.Animation);
        Check("쓰러뜨린다", await WaitAsync(() => kills > 0, 40));

        // 8) 퀘스트를 마칠 때까지 사냥 — 추적 · 보상
        await WaitAsync(() =>
        {
            if (c.Combat.IsDead) c.Respawn();
            else if (!_main.Controls.IsChasing && WanderSession.NearestMonster(c) is { } next) _main.Controls.Attack(next.Id);
            else if (!_main.Controls.IsChasing && _main.Controls.RouteCount == 0) _main.Controls.MoveTo(60 + GD.Randf() * 80, 50 + GD.Randf() * 60);
            return c.Quests.Active.TryGetValue(WanderQuests.Slimes, out var p) && p.IsReady;
        }, 150);
        Check("슬라임 퀘스트 목표를 채운다", c.Quests.Active.TryGetValue(WanderQuests.Slimes, out var progress) && progress.IsReady, $"{progress.Count(0)}");
        await ShotAsync("7-ready");
        await WaitAsync(() => { if (c.Combat.IsDead) c.Respawn(); return !c.Combat.IsDead; }, 15);
        _main.Controls.Visit(elder);
        await WaitAsync(() => Near(c, elder.X, elder.Z, 4), 40);
        c.TurnInQuest(WanderQuests.Slimes);
        Check("반납한다", await WaitAsync(() => c.Quests.TimesCompleted(WanderQuests.Slimes) > 0, 6));

        // 9) 장비 — 받은 것이 있으면 끼고 겉모습이 바뀐다
        var gear = c.Combat.Items.Keys.FirstOrDefault(id => id is WanderItems.WoodenSword or WanderItems.LeatherArmor);
        if (gear != 0)
        {
            var before = MyActor();
            _main.Controls.ToggleEquip(gear);
            Check($"{WanderItems.Name(gear)} 을(를) 끼면 모습이 바뀐다", await WaitAsync(() => c.Combat.Equipped.Values.Contains(gear) && MyActor() != before, 5));
            Check("친구에게도 장비가 보인다", await WaitAsync(() => friend.Connection!.Entities.TryGet(c.EntityId, out var me) ? me.Weapon == gear || me.Armor == gear : Far(friend, c), 6));
        }
        else
        {
            GD.Print("[SKIP] 장비를 얻지 못했다 (드롭 확률)");
        }

        _main.Hud.CloseWindows();
        _main.Hud.ToggleBag();
        await ShotAsync("8-bag", 0.6);
        _main.Hud.CloseWindows();

        // 10) 숲으로 걸어 넘기 — 풍경 · 내 모습 · 가던 길이 그대로 이어진다
        _main.Controls.MoveTo(188, 96);
        await WaitAsync(() => Near(c, 188, 96, 1), 60);
        await ShotAsync("9-border", 0.6);
        var (scene, me3d, back) = (_main.Scene, MyActor(), c.Movement.Corrections);
        _main.Controls.MoveTo(206, 97);
        Check("경계 너머까지 한 번에 간다", await WaitAsync(() => Near(c, 206, 97, 0.6f), 20), $"{c.Movement.X:0.0}, {c.Movement.Z:0.0}");
        Check("숲으로 넘어왔다", _main.Map?.Id == 2 && c.Zone?.MapId == 2);
        Check("화면이 이어진다 (같은 풍경 · 같은 내 모습 · 되돌림 없음)", _main.Scene == scene && MyActor() == me3d && c.Transfers == 0 && c.Movement.Corrections == back, $"넘기 {c.Crossings} · 이동 {c.Transfers} · 보정 {c.Movement.Corrections - back}");
        await ShotAsync("9-grove", 3.5);

        // 11) 파티 던전
        friend.Connection!.LeaveParty();
        c.InviteToParty("Mina" + run);
        await WaitAsync(() => friend.Connection!.Party.Invites.Count > 0, 5);
        if (friend.Connection!.Party.Invites.Count > 0) friend.Connection.RespondPartyInvite(friend.Connection.Party.Invites[^1].FromId, true);
        Check("파티를 맺는다", await WaitAsync(() => c.Party.Members.Count == 2, 5));
        _main.Controls.MoveTo(203, 71);
        await WaitAsync(() => Near(c, 203, 71, 1), 40);
        await ShotAsync("10-cavemouth", 0.6);
        _main.Controls.MoveTo(203, 60);
        Check("동굴로 들어간다", await WaitAsync(() => _main.Map?.Id == 3, 30));
        await ShotAsync("11-cave", 1.5);
        _main.Controls.MoveTo(48, 62);
        await WaitAsync(() => Near(c, 48, 62, 1) || c.Combat.IsDead, 20);
        await ShotAsync("12-cavefight", 0.2);
        await friend.Connection.DisposeAsync();
    }

    private Actor? MyActor() => _main.Connection is { } c ? _main.Stage.Actors.FirstOrDefault(a => a.Key == c.EntityId).Value : null;

    private WorldEntity? Find(Func<WorldEntity, bool> match) => _main.Connection?.Entities.All.Values.FirstOrDefault(match);

    private static bool Far(WanderSession other, WorldConnection c) => Distance(c, other.Connection!.Movement.X, other.Connection.Movement.Z) > 30;

    private static float Distance(WorldConnection c, float x, float z) => MathF.Sqrt((x - c.Movement.X) * (x - c.Movement.X) + (z - c.Movement.Z) * (z - c.Movement.Z));

    private static bool Near(WorldConnection c, float x, float z, float within) => Distance(c, x, z) < within;

    private async Task<bool> WaitAsync(Func<bool> condition, double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > seconds) return false;
            await _main.ToSignal(_main.GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        return true;
    }

    private async Task ShotAsync(string name, double settle = 0.8)
    {
        if (string.IsNullOrEmpty(_shots)) return;
        await WaitAsync(() => false, settle);
        await _main.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        _main.GetViewport().GetTexture().GetImage().SaveJpg($"{_shots}/{name}.jpg", 0.88f);
    }

    private void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _passed++;
        else _failed++;
        GD.Print($"{(ok ? "[PASS]" : "[FAIL]")} {name}{(ok || string.IsNullOrEmpty(detail) ? "" : " — " + detail)}");
    }
}
