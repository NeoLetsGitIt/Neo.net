using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Neo.Clicker.Contracts;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.Identity;
using Neo.Infrastructure.Realtime;
using Neo.Realtime;
using Neo.Web.Errors;
using Neo.Web.Idempotency;

namespace Neo.Clicker.Server;

/// <summary>회원 테이블 + 원장 테이블.</summary>
public sealed class ClickerDbContext(DbContextOptions<ClickerDbContext> options) : NeoIdentityDbContext<NeoUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.AddNeoEconomy();
    }
}

/// <summary>
/// 지금 접속한 플레이어 (이 서버 기준). 프레즌스(IPresenceTracker)는 "이 사용자가 접속 중인가"만 알려 주고 목록은 주지 않아
/// 샘플이 이름과 함께 따로 모은다 — 서버 여러 대면 Redis 집합 등으로 옮겨야 한다 (README 의 SDK 불편점).
/// </summary>
public sealed class OnlinePlayers
{
    private readonly ConcurrentDictionary<string, string> _players = new(StringComparer.Ordinal);

    public void Set(string userId, string name, bool online)
    {
        if (online) _players[userId] = name;
        else _players.TryRemove(userId, out _);
    }

    public string NameOf(string userId) => _players.TryGetValue(userId, out var name) ? name : userId;

    public IReadOnlyList<PlayerDto> List() => _players.Select(p => new PlayerDto(p.Key, p.Value)).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
}

/// <summary>실시간 허브: 접속 · 중복 접속 kick 은 NeoHub 가, 접속자 목록 · 알림은 여기서.</summary>
public sealed class ClickerHub(OnlinePlayers players) : NeoHub
{
    public IReadOnlyList<PlayerDto> OnlinePlayers() => players.List();

    protected override async Task OnPresenceChangedAsync(string userId, bool online)
    {
        var name = Context.User?.Identity?.Name ?? userId;
        players.Set(userId, name, online);
        await Clients.All.SendAsync(ClickerRoutes.PresenceEvent, new PresenceDto(userId, name, online));
    }
}

public static class ClickerApi
{
    public static IEndpointRouteBuilder MapClickerApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(string.Empty).WithTags("Clicker").RequireAuthorization();

        api.MapGet(ClickerRoutes.Shop, () => Results.Ok(ClickerShop.Items)).WithName("GetShop").Produces<ShopItemDto[]>();

        // 클릭 묶음 → 골드 지급. 묶음 ID 가 원장 참조 ID 라 같은 묶음은 한 번만. 토큰 버킷으로 너무 잦은 전송을 막는다.
        api.MapPost(ClickerRoutes.Clicks, async (ClickBatchRequest request, ClaimsPrincipal user, ILedgerService ledger, IRealtimeNotifier realtime, OnlinePlayers players, HttpContext http, CancellationToken ct) =>
        {
            if (UserId(user) is not { } userId) return Results.Unauthorized();
            if (request.Count is < 1 or > ClickerRoutes.MaxClicksPerBatch || string.IsNullOrWhiteSpace(request.BatchId))
                return NeoResults.Problem(Error.Validation($"Count 는 1~{ClickerRoutes.MaxClicksPerBatch}, BatchId 가 필요합니다."), http);

            var result = await ledger.ApplyAsync(new LedgerOperation(userId, "clicker.click", request.BatchId, [AssetChange.Currency(ClickerRoutes.Gold, request.Count)]), ct);
            if (result.IsFailure) return NeoResults.Problem(result.Error, http);

            var gold = await ledger.GetBalanceAsync(userId, AssetKinds.Currency, ClickerRoutes.Gold, ct);
            if (!result.Value.Replayed)
                await realtime.BroadcastAsync(ClickerRoutes.ActivityEvent, new ActivityDto(userId, players.NameOf(userId), "click", $"+{request.Count} gold"), ct);
            return Results.Ok(new ClickResultDto(request.Count, gold, result.Value.Replayed));
        }).RequireRateLimiting("clicks").WithName("SendClicks").Produces<ClickResultDto>().ProducesValidationProblem();

        // 구매 → 골드 차감 + 물건 지급을 한 작업으로. Idempotency-Key 가 필수 — 같은 키로 다시 보내면 처음 응답을 그대로 (두 번 사지 않는다).
        api.MapPost(ClickerRoutes.Purchases, async (PurchaseRequest request, ClaimsPrincipal user, ILedgerService ledger, IRealtimeNotifier realtime, OnlinePlayers players, HttpContext http, CancellationToken ct) =>
        {
            if (UserId(user) is not { } userId) return Results.Unauthorized();
            var item = ClickerShop.Items.FirstOrDefault(i => i.Code == request.ItemCode);
            if (item is null) return NeoResults.Problem(Error.NotFound("clicker.item", $"상점에 '{request.ItemCode}' 가 없습니다."), http);

            // 참조 ID: 멱등 키 (같은 키의 재요청은 미들웨어가 먼저 막지만, 원장도 한 번만 반영한다)
            var reference = http.GetIdempotencyKey()!;   // RequireIdempotency(required: true) 라 늘 있다
            var result = await ledger.ApplyAsync(new LedgerOperation(userId, "clicker.purchase", reference,
                [AssetChange.Currency(ClickerRoutes.Gold, -item.Price), AssetChange.Item(item.Code, 1)]), ct);
            if (result.IsFailure) return NeoResults.Problem(result.Error, http);   // 잔액 부족 → 409 + 부족한 자산 · 필요량 · 보유량

            var gold = result.Value.Entries.Single(e => e.Code == ClickerRoutes.Gold).BalanceAfter;
            var owned = result.Value.Entries.Single(e => e.Code == item.Code).BalanceAfter;
            await realtime.BroadcastAsync(ClickerRoutes.ActivityEvent, new ActivityDto(userId, players.NameOf(userId), "purchase", $"bought {item.Name}"), ct);
            return Results.Ok(new PurchaseResultDto(item.Code, gold, owned));
        }).RequireIdempotency(required: true).WithName("Purchase").Produces<PurchaseResultDto>().ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static string? UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
}
