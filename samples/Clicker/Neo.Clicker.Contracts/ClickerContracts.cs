using System.Collections.Generic;

namespace Neo.Clicker.Contracts;

/// <summary>상점 물건 하나.</summary>
public sealed record ShopItemDto(string Code, string Name, long Price);

/// <summary>
/// 모은 클릭을 한 번에 보낸다. <see cref="BatchId"/> 는 클라이언트가 묶음마다 새로 만든다 — 같은 묶음을 다시 보내도(재시도 · 중복 전송)
/// 원장의 참조 ID 로 한 번만 반영된다.
/// </summary>
public sealed record ClickBatchRequest(string BatchId, int Count);

/// <summary>클릭 반영 결과: 이번에 받은 골드와 지금 골드. <see cref="Replayed"/> 면 이미 반영된 묶음이었다.</summary>
public sealed record ClickResultDto(long Granted, long Gold, bool Replayed);

/// <summary>물건 사기 — 요청 헤더 Idempotency-Key 가 필요하다 (같은 키로 다시 보내면 처음 응답을 그대로 받는다).</summary>
public sealed record PurchaseRequest(string ItemCode);

/// <summary>산 결과: 남은 골드와 그 물건의 보유 수.</summary>
public sealed record PurchaseResultDto(string ItemCode, long Gold, long Owned);

/// <summary>실시간: 누가 무엇을 했다 (모두에게).</summary>
public sealed record ActivityDto(string UserId, string Name, string Kind, string Text);

/// <summary>실시간: 접속자 한 명.</summary>
public sealed record PlayerDto(string UserId, string Name);

/// <summary>실시간: 접속자가 들어오거나 나갔다 (모두에게).</summary>
public sealed record PresenceDto(string UserId, string Name, bool Online);

/// <summary>API 경로 · 허브 · 메서드 이름 — 서버와 클라이언트가 같은 상수를 쓴다.</summary>
public static class ClickerRoutes
{
    public const string Shop = "api/clicker/shop";
    public const string Clicks = "api/clicker/clicks";
    public const string Purchases = "api/clicker/purchases";

    /// <summary>실시간 허브 (로그인 필요).</summary>
    public const string Hub = "hubs/clicker";

    /// <summary>허브 메서드: 지금 접속자 목록 → <see cref="PlayerDto"/>[].</summary>
    public const string HubOnlinePlayers = "OnlinePlayers";

    /// <summary>서버 → 클라이언트: <see cref="ActivityDto"/>.</summary>
    public const string ActivityEvent = "clicker.activity";

    /// <summary>서버 → 클라이언트: <see cref="PresenceDto"/>.</summary>
    public const string PresenceEvent = "clicker.presence";

    /// <summary>골드 자산 코드 (원장 currency).</summary>
    public const string Gold = "gold";

    /// <summary>한 묶음에 넣을 수 있는 클릭 수.</summary>
    public const int MaxClicksPerBatch = 50;
}

/// <summary>샘플 상점.</summary>
public static class ClickerShop
{
    public static IReadOnlyList<ShopItemDto> Items { get; } = new[]
    {
        new ShopItemDto("sword", "Sword", 10),
        new ShopItemDto("shield", "Shield", 25),
        new ShopItemDto("crown", "Crown", 1000),
    };
}
