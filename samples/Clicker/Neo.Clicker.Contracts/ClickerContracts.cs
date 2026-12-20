using System.Collections.Generic;

namespace Neo.Clicker.Contracts;

/// <summary>상점 물건 하나.</summary>
public sealed record ShopItemDto(string Code, string Name, long Price);

// 클릭 · 구매(ClickBatchRequest · ClickResultDto · PurchaseRequest · PurchaseResultDto · ClickerActionRoutes)는
// 모델(samples/Clicker/model/Clicker.entity.xml)의 액션에서 생성한다 — Generated/.

/// <summary>실시간: 누가 무엇을 했다 (모두에게).</summary>
public sealed record ActivityDto(string UserId, string Name, string Kind, string Text);

/// <summary>실시간: 접속자 한 명.</summary>
public sealed record PlayerDto(string UserId, string Name);

/// <summary>API 경로 · 허브 · 메서드 이름 — 서버와 클라이언트가 같은 상수를 쓴다. 액션 경로는 생성 <see cref="ClickerActionRoutes"/>.</summary>
public static class ClickerRoutes
{
    public const string Shop = "api/clicker/shop";

    /// <summary>실시간 허브 (로그인 필요).</summary>
    public const string Hub = "hubs/clicker";

    /// <summary>허브 메서드: 지금 접속자 목록 (이름 포함, 사용자 ID 순서로 앞의 <see cref="MaxListedPlayers"/> 명) → <see cref="PlayerDto"/>[].</summary>
    public const string HubOnlinePlayers = "OnlinePlayers";

    /// <summary>접속자 목록에 보여 줄 최대 인원.</summary>
    public const int MaxListedPlayers = 100;

    /// <summary>서버 → 클라이언트: <see cref="ActivityDto"/>.</summary>
    public const string ActivityEvent = "clicker.activity";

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
