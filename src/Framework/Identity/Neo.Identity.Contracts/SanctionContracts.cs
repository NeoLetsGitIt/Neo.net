using System;

namespace Neo.Identity.Contracts;

/// <summary>
/// 회원 제재 (이용 정지 · 영구 정지). <see cref="EndsAtUtc"/> 가 없으면 영구, 있으면 그 시각까지.
/// 제재 중에는 로그인 · 토큰 갱신 · API 호출 · 실시간 연결이 403 account.sanctioned 로 막히고, 적용하는 순간 실시간 연결이 끊긴다 (neo.kicked "sanctioned").
/// </summary>
public sealed record SanctionDto(
    Guid Id,
    string UserId,
    string Reason,
    string? Note,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    string? CreatedBy,
    DateTime? LiftedAtUtc,
    string? LiftedBy,
    string? LiftReason,
    bool IsActive);

/// <summary>제재 적용 요청 (관리자 API).</summary>
public sealed class ApplySanctionRequest
{
    /// <summary>사유 코드 · 짧은 문구 (사용자에게 보인다 — 예: "cheating", "abusive_chat"). 최대 100자.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>운영자 메모 (사용자에게 보이지 않는다). 최대 1000자.</summary>
    public string? Note { get; set; }

    /// <summary>기간 (분). <see cref="EndsAtUtc"/> 와 둘 다 없으면 영구 정지.</summary>
    public int? DurationMinutes { get; set; }

    /// <summary>종료 시각 (UTC). <see cref="DurationMinutes"/> 보다 우선.</summary>
    public DateTime? EndsAtUtc { get; set; }
}

/// <summary>제재 해제 요청 (관리자 API).</summary>
public sealed class LiftSanctionRequest
{
    /// <summary>해제 사유 (선택, 최대 1000자).</summary>
    public string? Reason { get; set; }
}

/// <summary>제재 오류(403 account.sanctioned)의 ProblemDetails 확장 멤버 이름.</summary>
public static class SanctionProblemFields
{
    public const string Code = "account.sanctioned";
    public const string Reason = "sanctionReason";
    public const string EndsAtUtc = "sanctionEndsAtUtc";
}

/// <summary>관리자용 제재 API 경로 (MapNeoSanctionEndpoints).</summary>
public static class SanctionRoutes
{
    /// <summary>GET: 회원의 제재 기록 · POST: 제재 적용 (ApplySanctionRequest). {userId} 자리에 회원 ID.</summary>
    public const string UserSanctions = "api/admin/users/{userId}/sanctions";

    /// <summary>POST: 제재 해제 (LiftSanctionRequest). {sanctionId} 자리에 제재 ID.</summary>
    public const string Lift = "api/admin/sanctions/{sanctionId}/lift";

    public static string ForUser(string userId) => UserSanctions.Replace("{userId}", Uri.EscapeDataString(userId));

    public static string LiftOf(Guid sanctionId) => Lift.Replace("{sanctionId}", sanctionId.ToString("D"));
}

