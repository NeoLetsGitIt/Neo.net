using System;
using System.Collections.Generic;

namespace Neo.Economy.Contracts;

/// <summary>원장이 다루는 자산 종류. 재화(골드 · 보석 등)와 아이템(수량이 있는 것)을 같은 규칙으로 기록한다.</summary>
public static class AssetKinds
{
    public const string Currency = "currency";
    public const string Item = "item";

    public static bool IsValid(string? kind) => kind == Currency || kind == Item;
}

/// <summary>자산 하나의 잔액 (재화의 양 · 아이템의 개수).</summary>
public sealed record BalanceDto(string Kind, string Code, long Amount);

/// <summary>회원의 재화 · 아이템 잔액. 0 인 것은 빠진다.</summary>
public sealed record WalletDto(string OwnerId, IReadOnlyList<BalanceDto> Currencies, IReadOnlyList<BalanceDto> Items);

/// <summary>원장 한 줄 — 자산 하나의 변화. 지우거나 고치지 않는다 (덧붙이기만).</summary>
public sealed record LedgerEntryDto(
    long Id,
    Guid OperationId,
    string Kind,
    string Code,
    long Delta,
    long BalanceAfter,
    string Reason,
    string ReferenceId,
    DateTime CreatedAtUtc);

/// <summary>원장 기록 한 쪽. <see cref="NextBefore"/> 를 다음 요청의 before 로 주면 더 오래된 기록이 온다 (없으면 끝).</summary>
public sealed record LedgerPageDto(IReadOnlyList<LedgerEntryDto> Entries, long? NextBefore);

/// <summary>
/// 원장 작업 결과. 같은 (회원, 사유, 참조 ID) 로 같은 변화를 다시 요청하면 처음 결과를 그대로 돌려주고 <see cref="Replayed"/> 가 true 다
/// (재화가 두 번 바뀌지 않는다).
/// </summary>
public sealed record LedgerReceiptDto(Guid OperationId, bool Replayed, IReadOnlyList<LedgerEntryDto> Entries);

/// <summary>자산 하나의 변화 (+ 지급 · - 차감).</summary>
public sealed class AssetChange
{
    public AssetChange()
    {
    }

    public AssetChange(string kind, string code, long delta)
    {
        Kind = kind;
        Code = code;
        Delta = delta;
    }

    /// <summary><see cref="AssetKinds.Currency"/> 또는 <see cref="AssetKinds.Item"/>.</summary>
    public string Kind { get; set; } = AssetKinds.Currency;

    /// <summary>재화 · 아이템 코드 (예: "gold", "potion.small"). 1~64자 <c>[A-Za-z0-9._:-]</c>.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>바뀌는 양. 0 은 안 된다.</summary>
    public long Delta { get; set; }

    public static AssetChange Currency(string code, long delta) => new(AssetKinds.Currency, code, delta);

    public static AssetChange Item(string code, long delta) => new(AssetKinds.Item, code, delta);
}

/// <summary>관리자 지급 · 회수 요청 (MapNeoEconomyEndpoints 의 관리자 API).</summary>
public sealed class LedgerOperationRequest
{
    /// <summary>사유 코드 (예: "admin.compensation"). 1~64자 <c>[A-Za-z0-9._:-]</c>.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>참조 ID — 같은 사유 안에서 이 작업을 가리키는 값 (주문 · 보상 · 티켓 번호). 같은 값이면 한 번만 반영된다. 1~128자.</summary>
    public string ReferenceId { get; set; } = string.Empty;

    /// <summary>바꿀 자산들 — 모두 함께 반영되거나 하나도 반영되지 않는다. 같은 자산을 두 번 넣을 수 없다.</summary>
    public List<AssetChange> Changes { get; set; } = new List<AssetChange>();

    /// <summary>운영 메모 (선택, 최대 500자).</summary>
    public string? Note { get; set; }
}

/// <summary>원장 오류 코드 (ProblemDetails 의 code).</summary>
public static class EconomyErrorCodes
{
    /// <summary>409 — 잔액이 모자란다. 확장 멤버 <see cref="EconomyProblemFields"/>.</summary>
    public const string InsufficientBalance = "economy.insufficient_balance";

    /// <summary>409 — 같은 (사유, 참조 ID) 가 이미 다른 변화로 쓰였다.</summary>
    public const string ReferenceConflict = "economy.reference_conflict";

    /// <summary>409 — 같은 자산에 동시 변경이 몰려 정해진 횟수 안에 반영하지 못했다. 잠시 뒤 같은 참조 ID 로 다시 보내면 된다.</summary>
    public const string Busy = "economy.busy";

    /// <summary>400 — 잔액이 최댓값을 넘는다.</summary>
    public const string Overflow = "economy.overflow";
}

/// <summary>잔액 부족 오류(409 economy.insufficient_balance)의 ProblemDetails 확장 멤버 이름.</summary>
public static class EconomyProblemFields
{
    public const string Kind = "assetKind";
    public const string Code = "assetCode";
    public const string Required = "required";
    public const string Available = "available";

    /// <summary>모자란 쪽이 작업 소유자가 아닐 때(거래 상대 등)만 — 그 소유자 ID.</summary>
    public const string Owner = "ownerId";
}

/// <summary>원장 API 경로 (MapNeoEconomyEndpoints).</summary>
public static class EconomyRoutes
{
    /// <summary>GET: 내 재화 · 아이템 (WalletDto).</summary>
    public const string MyWallet = "api/economy/me";

    /// <summary>GET: 내 원장 기록 (LedgerPageDto). 쿼리 before · take.</summary>
    public const string MyLedger = "api/economy/me/ledger";

    /// <summary>관리자 GET: 회원의 재화 · 아이템.</summary>
    public const string UserWallet = "api/admin/economy/users/{userId}";

    /// <summary>관리자 GET: 회원의 원장 기록.</summary>
    public const string UserLedger = "api/admin/economy/users/{userId}/ledger";

    /// <summary>관리자 POST: 지급 · 회수 (LedgerOperationRequest → LedgerReceiptDto).</summary>
    public const string UserOperations = "api/admin/economy/users/{userId}/operations";

    public static string ForUser(string route, string userId) => route.Replace("{userId}", Uri.EscapeDataString(userId));

    public static string LedgerPage(string route, long? before, int? take)
    {
        var query = new List<string>();
        if (before.HasValue) query.Add("before=" + before.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (take.HasValue) query.Add("take=" + take.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return query.Count == 0 ? route : route + "?" + string.Join("&", query);
    }
}
