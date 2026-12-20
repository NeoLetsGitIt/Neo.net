using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Neo.Chess.Shared;
using Neo.Client;
using Neo.Client.Godot;

namespace NeoChess;

/// <summary>
/// 헤드리스 검증 시나리오 (<c>-- --scenario --server=http://localhost:5070</c>): 클라이언트 두 개(백 · 흑)가 실제 서버에 붙어
/// 방을 만들고 들어가 짧은 메이트까지 두고, 백은 중간에 다시 접속해 대국을 이어 둔다. [PASS]/[FAIL] 을 찍고 종료 코드(0 = 모두 통과)로 끝낸다.
/// 매번 새 게스트 계정을 쓴다.
/// </summary>
public sealed class Scenario
{
    private readonly Uri _server;
    private readonly QueueDispatcher _queue;
    private readonly List<string> _failures = [];
    private int _passed;

    public Scenario(Uri server, QueueDispatcher queue)
    {
        _server = server;
        _queue = queue;
    }

    private void Check(bool ok, string what, object? detail = null)
    {
        if (ok)
        {
            _passed++;
            GD.Print($"[PASS] {what}{(detail is null ? "" : " — " + detail)}");
        }
        else
        {
            _failures.Add(what);
            GD.PrintErr($"[FAIL] {what}{(detail is null ? "" : " — " + detail)}");
        }
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int milliseconds = 5000)
    {
        for (var waited = 0; waited < milliseconds; waited += 50)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }

        return condition();
    }

    public async Task<int> RunAsync()
    {
        var run = Guid.NewGuid().ToString("N")[..8];
        await using var white = new ChessSession(_server, _queue, "scenario-white-" + run);
        await using var black = new ChessSession(_server, _queue, "scenario-black-" + run);
        var whiteUpdates = new List<ChessGameDto>();
        var blackUpdates = new List<ChessGameDto>();
        var mainThread = System.Environment.CurrentManagedThreadId;
        var callbacksOnMain = true;
        string? kicked = null;
        white.GameUpdated += g =>
        {
            callbacksOnMain &= System.Environment.CurrentManagedThreadId == mainThread;
            whiteUpdates.Add(g);
        };
        black.GameUpdated += g =>
        {
            callbacksOnMain &= System.Environment.CurrentManagedThreadId == mainThread;
            blackUpdates.Add(g);
        };
        white.Hub.Kicked += reason => kicked = reason;

        // 1~4. 로그인 · 허브 · 접속자
        var whiteIn = await white.SignInAsync();
        var blackIn = await black.SignInAsync();
        Check(whiteIn.IsSuccess && blackIn.IsSuccess && white.User!.Id != black.User!.Id, "두 플레이어 게스트 로그인", $"{white.User?.Id} / {black.User?.Id}");
        if (whiteIn.IsFailure || blackIn.IsFailure) return Finish();
        var connected = (await white.ConnectAsync()).IsSuccess & (await black.ConnectAsync()).IsSuccess;
        Check(connected, "두 허브 연결");
        var online = await white.OnlinePlayersAsync();
        Check(online.Any(p => p.UserId == white.User!.Id) && online.Any(p => p.UserId == black.User!.Id), "접속자 목록에 두 사람", string.Join(", ", online.Select(p => p.Name)));
        var count = await white.OnlineCountAsync();
        Check(count >= 2, "접속자 수 2 이상", count);

        // 5~8. 방 만들기 → 코드로 들어가기
        var room = await white.CreateRoomAsync();
        Check(room.IsSuccess && room.Value.Code is { Length: 6 } && room.Value.Status == ChessStatus.Waiting, "방 만들기 (코드)", room.Value?.Code ?? room.Error?.Code);
        if (room.IsFailure) return Finish();
        var id = room.Value!.Id;
        await white.WatchAsync(id);
        var join = await black.JoinAsync(room.Value.Code!);
        Check(join.IsSuccess && join.Value.Status == ChessStatus.Playing && join.Value.BlackId == black.User!.Id, "코드로 들어가기 → 대국 시작", join.Error?.Code);
        Check(await WaitAsync(() => whiteUpdates.Any(g => g.Status == ChessStatus.Playing)), "기다리던 백에게 시작 알림");
        var watched = await black.WatchAsync(id);
        Check(watched?.Status == ChessStatus.Playing, "흑이 대국 구독");

        // 9~10. 서버 판정: 차례 · 합법성
        Check((await black.MoveAsync(id, "e7e5", 0)).Error == ChessRoutes.NotYourTurn, "백 차례에 흑이 두면 거절");
        var illegal = await white.MoveAsync(id, "e2e5", 0);
        Check(illegal.Error == ChessRoutes.IllegalMove && illegal.Game?.Moves.Count == 0, "불법 수 거절 (지금 상태 함께)");

        // 11~12. 수 동기화
        var f3 = await white.MoveAsync(id, "f2f3", 0);
        Check(f3.Accepted && await WaitAsync(() => blackUpdates.Any(g => g.Moves.Count == 1)), "백 f2f3 → 흑에게 알림");
        var e5 = await black.MoveAsync(id, "e7e5", 1);
        Check(e5.Accepted && await WaitAsync(() => whiteUpdates.Any(g => g.Moves.Count == 2)), "흑 e7e5 → 백에게 알림");

        // 13~17. 백이 다시 접속 (같은 기기 자격 · 다른 토큰 파일 = 앱 재설치 흉내): 같은 계정, 앞 연결 kick, 대국 복구
        await using var whiteAgain = new ChessSession(_server, _queue, "scenario-white-" + run, "scenario-white2-" + run);
        var againUpdates = new List<ChessGameDto>();
        whiteAgain.GameUpdated += againUpdates.Add;
        var againIn = await whiteAgain.SignInAsync();
        Check(againIn.IsSuccess && whiteAgain.User?.Id == white.User!.Id, "다시 접속 → 같은 계정");
        await whiteAgain.ConnectAsync();
        Check(await WaitAsync(() => kicked is not null), "앞 연결이 kick", kicked);
        var current = await whiteAgain.CurrentAsync();
        Check(current.IsSuccess && current.Value.Id == id && current.Value.Moves.SequenceEqual(new[] { "f2f3", "e7e5" }), "두던 대국 찾기 (수 2개)", current.Error?.Code);
        var local = ChessGameReplay.Replay(current.Value?.Moves ?? []);
        Check(local is not null && local.ToFen() == current.Value?.Fen, "수 목록으로 다시 둔 국면 = 서버 국면", current.Value?.Fen);
        var resumed = await whiteAgain.WatchAsync(id);
        var g4 = await whiteAgain.MoveAsync(id, "g2g4", resumed?.Moves.Count ?? -1);
        Check(g4.Accepted && await WaitAsync(() => blackUpdates.Any(g => g.Moves.Count == 3)), "이어 두기 g2g4 → 흑에게 알림");

        // 18~20. 메이트
        var mate = await black.MoveAsync(id, "d8h4", 3);
        Check(mate.Accepted && mate.Game is { Status: ChessStatus.Finished, Result: "0-1", Reason: ChessEndReason.Checkmate, Check: true }, "흑 d8h4 체크메이트 (0-1)",
            $"{mate.Game?.Result} {mate.Game?.Reason}");
        Check(await WaitAsync(() => againUpdates.Any(g => g.Reason == ChessEndReason.Checkmate)), "백에게 체크메이트 알림");
        Check((await whiteAgain.MoveAsync(id, "a2a3", 4)).Error == ChessRoutes.GameOver, "끝난 대국에는 둘 수 없다");

        // 21. 메인 스레드
        Check(callbacksOnMain, "실시간 콜백이 메인 스레드에서 실행됨");
        return Finish();
    }

    private int Finish()
    {
        GD.Print($"[RESULT] {_passed} passed, {_failures.Count} failed{(_failures.Count == 0 ? "" : ": " + string.Join(" | ", _failures))}");
        return _failures.Count == 0 ? 0 : 1;
    }
}
