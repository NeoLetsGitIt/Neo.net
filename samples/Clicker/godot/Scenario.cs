using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Neo.Clicker.Contracts;
using Neo.Client.Realtime;
using Neo.Economy.Contracts;
using Neo.Client;
using Neo.Client.Godot;

namespace NeoClicker;

/// <summary>
/// 헤드리스 검증 시나리오 (<c>-- --scenario --server=http://localhost:5080</c>): 실제 서버에 붙어 게임의 모든 흐름을 차례로 확인하고
/// 결과를 [PASS]/[FAIL] 로 찍은 뒤 종료 코드(0 = 모두 통과)로 끝낸다. 매번 새 게스트 계정을 쓴다.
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

    /// <summary>조건이 참이 될 때까지 기다린다 (실시간 이벤트는 메인 스레드 큐를 거쳐 온다).</summary>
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
        var profile = "scenario-" + Guid.NewGuid().ToString("N")[..8];   // 새 기기 = 새 게스트 계정
        await using var player = new ClickerSession(_server, _queue, profile);
        var activities = new List<ActivityDto>();
        var presence = new List<PresenceChangedMessage>();
        var kicked = (string?)null;
        var mainThread = System.Environment.CurrentManagedThreadId;
        var callbacksOnMain = true;

        // 1. 게스트 로그인 (처음 가입할 때 표시 이름)
        var guestName = ClickerSession.NewGuestName();
        var signIn = await player.SignInAsync(guestName);
        Check(signIn.IsSuccess && player.User is not null, "게스트 로그인 · 내 정보", signIn.Error?.ToString() ?? player.User?.Id);
        if (signIn.IsFailure) return Finish();
        Check(player.User!.DisplayName == guestName, "게스트 표시 이름", player.User.DisplayName);

        // 2. 실시간 접속 · 접속자 목록 · 이벤트 구독
        player.Hub.On<ActivityDto>(ClickerRoutes.ActivityEvent, a =>
        {
            callbacksOnMain &= System.Environment.CurrentManagedThreadId == mainThread;
            activities.Add(a);
        });
        player.Hub.PresenceChanged += presence.Add;   // SDK 의 접속 · 퇴장 알림 (neo.presence)
        player.Hub.Kicked += reason => kicked = reason;
        var connect = await player.ConnectAsync();
        Check(connect.IsSuccess, "허브 연결", connect.Error);
        var online = await player.OnlinePlayersAsync();
        Check(online.Any(p => p.UserId == player.User!.Id && p.Name == guestName), "접속자 목록에 내 표시 이름", string.Join(", ", online.Select(p => p.Name)));

        // 표시 이름 바꾸기 — 규칙에 맞지 않으면 400 (필드 DisplayName), 맞으면 목록에도
        var bad = await player.RenameAsync("x");
        Check(bad.IsFailure && bad.Error!.Status == 400 && bad.Error.FieldErrors.ContainsKey("DisplayName"), "짧은 표시 이름 거절", bad.Error?.Code);
        var newName = "용사" + guestName[2..];
        var renamed = await player.RenameAsync(newName);
        Check(renamed.IsSuccess && player.User!.DisplayName == newName, "표시 이름 바꾸기", renamed.Error?.ToString() ?? player.User?.DisplayName);
        Check((await player.OnlinePlayersAsync()).Any(p => p.UserId == player.User!.Id && p.Name == newName), "접속자 목록에 바뀐 이름");
        var count = await player.OnlineCountAsync();
        Check(count >= 1 && count >= online.Count, "접속자 수 (SDK Presence)", count);

        // 다른 플레이어가 들어왔다 나가면 접속 · 퇴장 알림이 온다
        await using (var other = new ClickerSession(_server, _queue, profile + "-other"))
        {
            var otherIn = await other.SignInAsync();
            var otherConnect = otherIn.IsSuccess ? await other.ConnectAsync() : otherIn;
            Check(otherConnect.IsSuccess, "다른 플레이어 접속", otherConnect.Error);
            var otherId = other.User?.Id;
            Check(await WaitAsync(() => presence.Any(p => p.UserId == otherId && p.Online)), "접속 알림 (neo.presence)", otherId);
            Check((await player.OnlinePlayersAsync()).Any(p => p.UserId == otherId), "접속자 목록에 다른 플레이어", otherId);
            Check(await player.OnlineCountAsync() >= 2, "접속자 수 2 이상");
            await other.Hub.StopAsync();
            Check(await WaitAsync(() => presence.Any(p => p.UserId == otherId && !p.Online)), "퇴장 알림 (neo.presence)", otherId);
            Check((await player.OnlinePlayersAsync()).All(p => p.UserId != otherId), "퇴장한 플레이어는 목록에서 빠짐");
        }

        // 3. 상점
        var shop = await player.ShopAsync();
        Check(shop.IsSuccess && shop.Value.Count == ClickerShop.Items.Count, "상점 목록", shop.Error?.ToString() ?? string.Join(", ", shop.Value.Select(i => $"{i.Code}:{i.Price}")));

        // 4. 클릭 → 골드. 같은 묶음을 다시 보내면 한 번만
        long gold = 0;
        string? firstBatch = null;
        for (var i = 0; i < 3; i++)
        {
            var batch = player.NewBatchId();
            firstBatch ??= batch;
            var click = await player.SendClicksAsync(10, batch);
            if (click.IsSuccess) gold = click.Value.Gold;
            Check(click.IsSuccess && !click.Value.Replayed, $"클릭 묶음 {i + 1} (+10)", click.Error?.ToString() ?? $"gold {gold}");
        }
        Check(gold == 30, "골드 30", gold);
        var again = await player.SendClicksAsync(10, firstBatch);
        Check(again.IsSuccess && again.Value.Replayed && again.Value.Gold == 30, "같은 묶음 재전송은 반영하지 않음 (원장 참조 ID)", again.Error?.ToString() ?? $"replayed {again.Value.Replayed}, gold {again.Value.Gold}");
        Check(await WaitAsync(() => activities.Count(a => a.UserId == player.User!.Id && a.Kind == "click") >= 3), "실시간 활동 알림 (클릭 3번)", activities.Count);

        // 5. 너무 잦은 전송 → 429 + Retry-After (토큰 버킷)
        ApiErrorSummary? limited = null;
        var burst = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => player.SendClicksAsync(1)));   // 한꺼번에 20개 (버킷 10 + 초당 5)
        foreach (var r in burst.Where(r => r.IsFailure && r.Error!.IsRateLimited)) limited ??= new ApiErrorSummary(r.Error!.Code, r.Error.RetryAfter);
        gold = burst.Where(r => r.IsSuccess).Select(r => r.Value.Gold).DefaultIfEmpty(gold).Max();
        Check(burst.All(r => r.IsSuccess || r.Error!.IsRateLimited), "몰린 클릭 — 성공 아니면 429 뿐", string.Join(", ", burst.Where(r => r.IsFailure && !r.Error!.IsRateLimited).Select(r => r.Error)));
        Check(limited is { Code: "rate_limited" } && limited.RetryAfter > TimeSpan.Zero, "요청 제한 429 + Retry-After", limited);
        await Task.Delay(limited?.RetryAfter ?? TimeSpan.FromSeconds(1));

        // 6. 사기 — 멱등 키. 같은 키로 다시 보내면 처음 응답 그대로 (두 번 사지 않는다)
        var key = Guid.NewGuid().ToString("N");
        var buy = await player.BuyAsync("sword", key);
        Check(buy.IsSuccess && buy.Value.Gold == gold - 10 && buy.Value.Owned == 1, "칼 사기 (-10 골드, 1개)", buy.Error?.ToString() ?? $"gold {buy.Value.Gold}, owned {buy.Value.Owned}");
        var retry = await player.BuyAsync("sword", key);
        Check(retry.IsSuccess && retry.Value.Owned == 1 && retry.Value.Gold == buy.ValueOrDefault?.Gold, "같은 멱등 키로 다시 사기 → 처음 응답 (1개 그대로)", retry.Error?.ToString() ?? $"owned {retry.Value.Owned}");
        if (buy.IsSuccess) gold = buy.Value.Gold;
        var wallet = await player.WalletAsync();
        var swords = wallet.ValueOrDefault?.Items.FirstOrDefault(b => b.Code == "sword")?.Amount;
        var walletGold = wallet.ValueOrDefault?.Currencies.FirstOrDefault(b => b.Code == ClickerRoutes.Gold)?.Amount;
        Check(wallet.IsSuccess && swords == 1 && walletGold == gold, "지갑 (SDK Economy): 칼 1 · 골드 일치", wallet.Error?.ToString() ?? $"sword {swords}, gold {walletGold}");

        // 7. 잔액 부족 → 409 + 부족한 자산 · 필요량 · 보유량
        var crown = await player.BuyAsync("crown", Guid.NewGuid().ToString("N"));
        var shortfall = crown.Error?.Shortfall;
        Check(crown.IsFailure && crown.Error!.IsInsufficientBalance && shortfall is { Code: ClickerRoutes.Gold } && shortfall.Required == 1000 && shortfall.Available == gold,
            "왕관(1000) 잔액 부족 — shortfall", crown.Error?.ToString() + " / " + shortfall);
        Check(await WaitAsync(() => activities.Any(a => a.UserId == player.User!.Id && a.Kind == "purchase")), "실시간 활동 알림 (구매)");

        // 8. 원장 기록
        var ledger = await player.Neo.Economy.GetLedgerAsync(take: 100);
        Check(ledger.IsSuccess && ledger.Value.Entries.Any(e => e.Reason == "clicker.purchase") && ledger.Value.Entries.Count(e => e.Reason == "clicker.click") >= 3,
            "원장 기록 (클릭 · 구매)", ledger.Error?.ToString() ?? $"{ledger.Value.Entries.Count} entries");

        // 9. 같은 계정으로 다른 기기(같은 기기 자격)가 접속 → 앞 연결이 kick
        await using (var second = new ClickerSession(_server, _queue, profile, tokenProfile: profile + "-second"))   // 같은 기기 자격, 토큰은 따로
        {
            var secondIn = await second.SignInAsync();
            Check(secondIn.IsSuccess && second.User?.Id == player.User!.Id, "같은 기기 자격 → 같은 게스트 계정", second.User?.Id);
            var secondConnect = await second.ConnectAsync();
            Check(secondConnect.IsSuccess, "두 번째 연결", secondConnect.Error);
            Check(await WaitAsync(() => kicked is not null) && kicked == "duplicate" && player.Hub.WasKicked, "앞 연결이 kick (duplicate)", kicked);
        }

        Check(callbacksOnMain, "실시간 콜백이 메인 스레드에서 실행됨 (Dispatcher)");
        return Finish();
    }

    private int Finish()
    {
        GD.Print($"[RESULT] {_passed} passed, {_failures.Count} failed");
        foreach (var f in _failures) GD.PrintErr("  - " + f);
        return _failures.Count == 0 ? 0 : 1;
    }

    private sealed record ApiErrorSummary(string Code, TimeSpan? RetryAfter);
}
