using Microsoft.EntityFrameworkCore;
using Neo.Clicker;
using Neo.Clicker.Contracts;
using Neo.Core.Abstractions;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.Identity;
using Neo.Infrastructure.Realtime;
using Neo.Realtime;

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

/// <summary>손으로 쓴 엔드포인트: 상점 목록 (클릭 · 구매는 모델의 액션 — <see cref="ClickerActions"/>).</summary>
public static class ClickerApi
{
    public static IEndpointRouteBuilder MapClickerApi(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(string.Empty).WithTags("Clicker").RequireAuthorization();
        api.MapGet(ClickerRoutes.Shop, (ClickerRules rules) => Results.Ok(rules.Items)).WithName("GetShop").Produces<ShopItemDto[]>();
        return endpoints;
    }
}

/// <summary>
/// 모델(samples/Clicker/model)의 액션 구현. 경로 · 입력 검증(묶음 ID 필수 · 클릭 1~50) · 인증 · 멱등 키 · 요청 제한 · OpenAPI 는
/// 생성 엔드포인트(MapClickerActions)가 맡고, 여기는 업무만: 원장 반영 · 실시간 알림.
/// </summary>
public sealed class ClickerActions(ICurrentUser user, ILedgerService ledger, IRealtimeNotifier realtime, ClickerDbContext db, ClickerRules rules) : IClickerActions
{
    /// <summary>클릭 묶음 → 골드 지급. 묶음 ID 가 원장 참조 ID 라 같은 묶음은 한 번만.</summary>
    public async Task<Result<ClickResultDto>> SendClicksAsync(ClickBatchRequest request, CancellationToken cancellationToken)
    {
        var userId = user.UserId!;   // RequireAuthorization
        var earned = request.Count * rules.Click.Gold;
        var result = await ledger.ApplyAsync(new LedgerOperation(userId, "clicker.click", request.BatchId, [AssetChange.Currency(ClickerRoutes.Gold, earned)]), cancellationToken);
        if (result.IsFailure) return result.Error;

        var gold = await ledger.GetBalanceAsync(userId, AssetKinds.Currency, ClickerRoutes.Gold, cancellationToken);
        if (!result.Value.Replayed)
            await realtime.BroadcastAsync(ClickerRoutes.ActivityEvent, new ActivityDto(userId, await NameAsync(userId, cancellationToken), "click", NeoText.Get("clicker.activity_click", earned)), cancellationToken);
        return Result.Success(new ClickResultDto(request.Count, gold, result.Value.Replayed));
    }

    /// <summary>구매 → 골드 차감 + 물건 지급을 한 작업으로. 참조 ID 는 멱등 키 (재요청은 미들웨어가 먼저 막지만, 원장도 한 번만 반영한다).</summary>
    public async Task<Result<PurchaseResultDto>> PurchaseAsync(PurchaseRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        var userId = user.UserId!;
        var item = rules.Items.FirstOrDefault(i => i.Code == request.ItemCode);
        if (item is null) return Error.NotFound("clicker.item", NeoText.Get("clicker.no_item", request.ItemCode));

        var result = await ledger.ApplyAsync(new LedgerOperation(userId, "clicker.purchase", idempotencyKey,
            [AssetChange.Currency(ClickerRoutes.Gold, -item.Price), AssetChange.Item(item.Code, 1)]), cancellationToken);
        if (result.IsFailure) return result.Error;   // 잔액 부족 → 409 + 부족한 자산 · 필요량 · 보유량

        var gold = result.Value.Entries.Single(e => e.Code == ClickerRoutes.Gold).BalanceAfter;
        var owned = result.Value.Entries.Single(e => e.Code == item.Code).BalanceAfter;
        await realtime.BroadcastAsync(ClickerRoutes.ActivityEvent, new ActivityDto(userId, await NameAsync(userId, cancellationToken), "purchase", NeoText.Get("clicker.activity_bought", item.Name)), cancellationToken);
        return Result.Success(new PurchaseResultDto(item.Code, gold, owned));
    }

    /// <summary>활동에 보일 이름 — 토큰의 이름은 표시 이름을 바꿔도 다음 갱신까지 그대로라 DB 에서 읽는다.</summary>
    private async Task<string> NameAsync(string userId, CancellationToken ct)
        => await db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName ?? u.UserName).FirstOrDefaultAsync(ct) ?? userId;
}
