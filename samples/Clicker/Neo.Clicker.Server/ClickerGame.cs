using System.Security.Claims;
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
/// 실시간 허브: 접속 · 중복 접속 kick · 접속 / 퇴장 알림(neo.presence — Neo:Realtime:PresenceEvents)은 NeoHub 가 한다.
/// 접속자 목록은 프레즌스(IPresenceTracker — 메모리 또는 Redis, 서버가 여러 대여도 같은 목록)에서 꺼내 이름을 붙인다.
/// 접속자 수만 필요하면 REST GET api/presence/online/count (MapNeoPresenceEndpoints · SDK neo.Presence).
/// </summary>
public sealed class ClickerHub(ClickerDbContext db) : NeoHub
{
    public async Task<IReadOnlyList<PlayerDto>> OnlinePlayers()
    {
        var page = await Presence.GetOnlineUsersAsync(take: ClickerRoutes.MaxListedPlayers, cancellationToken: Context.ConnectionAborted);
        // 표시 이름 (게스트 로그인 · PUT api/account/me/display-name), 없으면 사용자 이름
        var names = await db.Users.Where(u => page.UserIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName ?? u.UserName, Context.ConnectionAborted);
        return page.UserIds.Select(id => new PlayerDto(id, names.GetValueOrDefault(id) ?? id)).ToList();
    }
}

public static class ClickerApi
{
    public static IEndpointRouteBuilder MapClickerApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(string.Empty).WithTags("Clicker").RequireAuthorization();

        api.MapGet(ClickerRoutes.Shop, () => Results.Ok(ClickerShop.Items)).WithName("GetShop").Produces<ShopItemDto[]>();

        // 클릭 묶음 → 골드 지급. 묶음 ID 가 원장 참조 ID 라 같은 묶음은 한 번만. 토큰 버킷으로 너무 잦은 전송을 막는다.
        api.MapPost(ClickerRoutes.Clicks, async (ClickBatchRequest request, ClaimsPrincipal user, ILedgerService ledger, IRealtimeNotifier realtime, ClickerDbContext db, HttpContext http, CancellationToken ct) =>
        {
            if (UserId(user) is not { } userId) return Results.Unauthorized();
            if (request.Count is < 1 or > ClickerRoutes.MaxClicksPerBatch || string.IsNullOrWhiteSpace(request.BatchId))
                return NeoResults.Problem(Error.Validation($"Count 는 1~{ClickerRoutes.MaxClicksPerBatch}, BatchId 가 필요합니다."), http);

            var result = await ledger.ApplyAsync(new LedgerOperation(userId, "clicker.click", request.BatchId, [AssetChange.Currency(ClickerRoutes.Gold, request.Count)]), ct);
            if (result.IsFailure) return NeoResults.Problem(result.Error, http);

            var gold = await ledger.GetBalanceAsync(userId, AssetKinds.Currency, ClickerRoutes.Gold, ct);
            if (!result.Value.Replayed)
                await realtime.BroadcastAsync(ClickerRoutes.ActivityEvent, new ActivityDto(userId, await NameAsync(db, userId, ct), "click", $"+{request.Count} gold"), ct);
            return Results.Ok(new ClickResultDto(request.Count, gold, result.Value.Replayed));
        }).RequireRateLimiting("clicks").WithName("SendClicks").Produces<ClickResultDto>().ProducesValidationProblem();

        // 구매 → 골드 차감 + 물건 지급을 한 작업으로. Idempotency-Key 가 필수 — 같은 키로 다시 보내면 처음 응답을 그대로 (두 번 사지 않는다).
        api.MapPost(ClickerRoutes.Purchases, async (PurchaseRequest request, ClaimsPrincipal user, ILedgerService ledger, IRealtimeNotifier realtime, ClickerDbContext db, HttpContext http, CancellationToken ct) =>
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
            await realtime.BroadcastAsync(ClickerRoutes.ActivityEvent, new ActivityDto(userId, await NameAsync(db, userId, ct), "purchase", $"bought {item.Name}"), ct);
            return Results.Ok(new PurchaseResultDto(item.Code, gold, owned));
        }).RequireIdempotency(required: true).WithName("Purchase").Produces<PurchaseResultDto>().ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    /// <summary>활동에 보일 이름 — 토큰의 이름은 표시 이름을 바꿔도 다음 갱신까지 그대로라 DB 에서 읽는다.</summary>
    private static async Task<string> NameAsync(ClickerDbContext db, string userId, CancellationToken ct)
        => await db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName ?? u.UserName).FirstOrDefaultAsync(ct) ?? userId;

    private static string? UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
}
