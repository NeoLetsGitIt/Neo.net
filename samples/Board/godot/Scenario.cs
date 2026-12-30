using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>
/// 확인용: 실제 화면의 단추를 눌러 게임마다 세션을 만들고, 다른 사람(samples/Board/smoke/web-player.mjs 의 웹)이 들어오면 시작해 끝까지 둔다.
/// <c>--limit=60</c>: 그 시간(초)이 지나면 실시간이 아닌 게임은 끝나지 않았어도 나간다 (행동이 받아들여졌는지만 본다).
/// <c>--join=방장 아이디</c> 를 주면 만들지 않고 그 사람의 세션에 들어간다. <c>--players=3</c>: 셋이 모이면 시작. <c>--solo</c>: 혼자 되는 게임은 혼자 한다.
/// <c>-- --auto=plane-spin,fruit-bell --enter=서버주소(서버를 물으면 적을 것) --name=아이디 --https=https로 열어 볼 주소</c>. 화면은 설정 파일 폴더의 shots/ 에 남긴다.
/// </summary>
public static class Scenario
{
    private static bool _started;

    public static void Start(SceneTree tree, string games, IReadOnlyDictionary<string, string> args)
    {
        if (_started) return; // 주소를 바꾸면 화면이 처음부터 다시 만들어진다
        _started = true;
        Ui.Run(async () =>
        {
            var code = 1;
            try
            {
                await RunAsync(tree, games.Split(',', '+'), args);
                code = 0;
                GD.Print("[DONE] 모두 통과");
            }
            catch (Exception e)
            {
                await ShotAsync(tree, "failed");
                GD.Print($"[FAIL] {e.Message}");
            }

            tree.Quit(code);
        });
    }

    private static async Task RunAsync(SceneTree tree, string[] games, IReadOnlyDictionary<string, string> args)
    {
        Main Main() => (Main)tree.CurrentScene;
        async Task Until(string what, Func<bool> ready, double seconds = 30, Action? each = null)
        {
            for (var end = Time.GetTicksMsec() + seconds * 1000; !ready();)
            {
                if (Time.GetTicksMsec() > end) throw new TimeoutException($"{what}: 시간 초과");
                each?.Invoke();
                await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }

        Button? Find(string text) => tree.CurrentScene?.FindChildren("*", "Button", owned: false).Cast<Button>()
            .LastOrDefault(b => (b.Text == text || b.Name == text) && !b.Disabled && b.IsVisibleInTree());
        LineEdit Input() => tree.CurrentScene.FindChildren("*", "LineEdit", owned: false).Cast<LineEdit>().First(i => i.IsVisibleInTree());
        async Task Press(string text)
        {
            await Until($"“{text}” 단추", () => Find(text) is not null);
            Find(text)!.EmitSignal(BaseButton.SignalName.Pressed);
        }

        if (args.TryGetValue("--https", out var https))
        {
            // 공개 서버는 https — 안드로이드 .NET 의 TLS 가 되는지
            using var http = new System.Net.Http.HttpClient();
            using var response = await http.GetAsync(https);
            GD.Print($"[PASS] {https} → {(int)response.StatusCode}");
        }

        await Until("첫 화면", () => Find("연결") is not null || Find("시작하기") is not null || Find(games[0]) is not null);
        if (Find("연결") is not null)
        {
            await ShotAsync(tree, "0-server");
            Input().Text = args["--enter"];
            await Press("연결");
            await Until("서버 연결", () => Find("시작하기") is not null || Find(games[0]) is not null);
            GD.Print($"[PASS] 서버 주소를 물어 저장했다: {BoardConfig.Path} {Godot.FileAccess.GetFileAsString(BoardConfig.Path).Replace("\n", "")}");
        }

        if (Find("시작하기") is not null)
        {
            Input().Text = args.GetValueOrDefault("--name", "앱" + Random.Shared.Next(1000, 10000));
            await Press("시작하기");
        }

        foreach (var game in games)
        {
            await Until("로비", () => Find(game) is not null);
            await ShotAsync(tree, "1-lobby");
            if (args.TryGetValue("--join", out var host))
            {
                await Until($"{host} 의 세션", () => Main().Session!.Rooms.Any(r => r.Host == host && r.Game == game && r.CanJoin), 90);
                await Press("참여");
                await Until("대기실", () => Main().Session!.Room is not null);
            }
            else
            {
                await Press(game);
                await ShotAsync(tree, $"2-create-{game}");
                if (Find("혼자 바로 하기") is not null && args.ContainsKey("--solo")) await Press("혼자 바로 하기");
                else
                {
                    await Press("세션 만들기");
                    await Until("대기실", () => Main().Session!.Room is not null);
                    GD.Print($"[ROOM] {game}");
                    var players = Math.Max(int.Parse(args.GetValueOrDefault("--players", "2")), Main().Session!.Room!.Game.MinPlayers);
                    await Until("다른 사람", () => Main().Session!.Room?.Players.Count >= players && Find("게임 시작") is not null, 60);
                    await ShotAsync(tree, $"3-waiting-{game}");
                    await Press("게임 시작");
                }
            }

            await Until("게임 화면", () => Main().Game is not null, 60);

            if (Main().Session!.Room?.Game.MinPlayers == 1) await ShotAsync(tree, $"4-{game}-0"); // 이름을 적는 화면
            var started = Time.GetTicksMsec();
            // 화면은 내 차례일 때 누르기 전에 찍는다: 세 장씩 이어서(고르기 전 · 고른 뒤 · 창), 그다음은 8초 뒤
            var shots = 0;
            var most = int.Parse(args.GetValueOrDefault("--shots", "6"));
            var next = Time.GetTicksMsec() + 1500;
            Task? shot = null;
            var asked = false; // 내 차례가 한 번은 왔는지 — 상대가 건너뛰기만 내고 이길 수도 있다
            var acts = Main().Session!.Acts;
            var limit = int.Parse(args.GetValueOrDefault("--limit", "0")) * 1000;
            bool Late() => limit > 0 && Main().Session!.Room?.Game.RealTime != true && Main().Session!.Acts > acts && Time.GetTicksMsec() - started > (ulong)limit;
            await Until("게임 끝", () => Main().Session!.Room?.Play?.Result is not null || Late(), 900, () =>
            {
                var room = Main().Session!.Room;
                asked |= room?.Play is { } play && play.Waiting.Contains(room.You);
                var live = room?.Game.RealTime == true || room?.Game.MinPlayers == 1; // 실시간 게임과 저절로 움직이는 뽑기는 찍는 동안에도 두어야 한다
                if (shot is { IsCompleted: false } && !live) return;
                if (shots < most && Time.GetTicksMsec() > next && (live ? shot is null or { IsCompleted: true } : room?.Play?.Waiting.Contains(room.You) == true && shot is null))
                {
                    shot = ShotAsync(tree, $"4-{game}-{++shots}");
                    if (shots % 3 == 0) next = Time.GetTicksMsec() + 8000;
                    if (!live) return;
                }
                else if (!live) shot = null;

                Main().Game?.AutoPlay();
            });
            var room = Main().Session!.Room!;
            acts = Main().Session!.Acts - acts;
            if (acts == 0 && asked && !room.Game.RealTime) throw new InvalidOperationException($"{game}: 받아들여진 행동이 없습니다");
            if (room.Play!.Result is null)
            {
                GD.Print($"[PASS] {game}: {limit / 1000}초 동안 행동 {acts}번 (초당 {Engine.GetFramesPerSecond()}장)");
                await Until("누르기 끝", () => Main().Game?.Settled != false);
                await Press("나가기");
                // 그사이 게임이 끝났으면 묻지 않고 바로 나간다
                await Until("나가기 창", () => Find("계속하기") is not null || Main().Session!.Room is null);
                if (Main().Session!.Room is not null) await Press("나가기");
                continue;
            }

            GD.Print($"[PASS] {game}: {string.Join(", ", room.Players.Select((p, i) => $"{p.Name} {room.Play!.Result!.Scores[i]}점"))} (초당 {Engine.GetFramesPerSecond()}장, 행동 {acts}번, {(Time.GetTicksMsec() - started) / 1000}초)");
            await tree.ToSignal(tree.CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
            await ShotAsync(tree, $"5-{game}-result");
            await Press("나가기");
        }
    }

    private static async Task ShotAsync(SceneTree tree, string name)
    {
        await tree.ToSignal(tree.CreateTimer(0.3), SceneTreeTimer.SignalName.Timeout);
        if (DisplayServer.GetName() == "headless") return;
        var folder = Path.Combine(BoardConfig.Folder, "shots");
        Directory.CreateDirectory(folder);
        tree.Root.GetTexture().GetImage().SavePng($"{folder}/{name}.png");
    }
}
