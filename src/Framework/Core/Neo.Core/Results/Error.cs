using Neo.Core.Localization;

namespace Neo.Core.Results;

/// <summary>오류 분류. 웹 계층에서 HTTP 상태 코드로 매핑된다.</summary>
public enum ErrorType
{
    Failure = 0,
    Validation = 1,
    NotFound = 2,
    Conflict = 3,
    Unauthorized = 4,
    Forbidden = 5,

    /// <summary>전제 조건 실패 — 동시성 토큰(If-Match · 행 버전)이 현재 값과 다르다. HTTP 412.</summary>
    PreconditionFailed = 6,
}

/// <summary>
/// 비즈니스 처리 실패를 표현하는 값 객체. 예외 대신 <see cref="Result"/> 와 함께 반환한다.
/// </summary>
public sealed record Error(string Code, string Message, ErrorType Type = ErrorType.Failure)
{
    public static readonly Error None = new(string.Empty, string.Empty);

    /// <summary>필드별 상세 오류 (주로 검증 오류).</summary>
    public IReadOnlyDictionary<string, string[]>? Details { get; init; }

    /// <summary>
    /// 응답에 함께 실을 값 (ProblemDetails 의 확장 멤버 — 예: 제재 종료 시각, 최소 클라이언트 버전).
    /// 키는 camelCase, 값은 JSON 으로 직렬화할 수 있어야 한다. code · traceId 는 덮어쓰지 않는다.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; init; }

    public static Error Failure(string code, string message) => new(code, message, ErrorType.Failure);

    public static Error Validation(string message, IReadOnlyDictionary<string, string[]>? details = null)
        => new("validation", message, ErrorType.Validation) { Details = details };

    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);

    public static Error Unauthorized(string? message = null) => new("unauthorized", message ?? NeoText.Get("neo.error.unauthorized"), ErrorType.Unauthorized);

    public static Error Forbidden(string? message = null) => new("forbidden", message ?? NeoText.Get("neo.error.forbidden"), ErrorType.Forbidden);

    /// <summary>다른 사람이 먼저 바꿨다 (행 버전 불일치). 다시 읽고 시도한다.</summary>
    public static Error VersionMismatch(string? message = null) => new("version_mismatch", message ?? NeoText.Get("neo.error.version_mismatch"), ErrorType.PreconditionFailed);
}
