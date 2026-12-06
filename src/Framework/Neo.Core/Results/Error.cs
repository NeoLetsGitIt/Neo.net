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
}

/// <summary>
/// 비즈니스 처리 실패를 표현하는 값 객체. 예외 대신 <see cref="Result"/> 와 함께 반환한다.
/// </summary>
public sealed record Error(string Code, string Message, ErrorType Type = ErrorType.Failure)
{
    public static readonly Error None = new(string.Empty, string.Empty);

    /// <summary>필드별 상세 오류 (주로 검증 오류).</summary>
    public IReadOnlyDictionary<string, string[]>? Details { get; init; }

    public static Error Failure(string code, string message) => new(code, message, ErrorType.Failure);

    public static Error Validation(string message, IReadOnlyDictionary<string, string[]>? details = null)
        => new("validation", message, ErrorType.Validation) { Details = details };

    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);

    public static Error Unauthorized(string? message = null) => new("unauthorized", message ?? NeoText.Get("neo.error.unauthorized"), ErrorType.Unauthorized);

    public static Error Forbidden(string? message = null) => new("forbidden", message ?? NeoText.Get("neo.error.forbidden"), ErrorType.Forbidden);
}
