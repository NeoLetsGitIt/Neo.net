using System.Globalization;
using System.Text.Json;

namespace Neo.Client;

/// <summary>
/// 실패한 호출. 서버의 ProblemDetails(<c>code</c> · <c>detail</c> · <c>errors</c>)를 그대로 옮긴다 — 메시지는 서버가 요청 언어(Accept-Language)로 만든 문구.
/// 네트워크 오류·시간 초과처럼 응답이 없으면 <see cref="Status"/> 는 0 이고 코드는 <see cref="ApiErrorCodes"/> 의 값이다.
/// </summary>
public sealed class ApiError
{
    private static readonly IReadOnlyDictionary<string, string[]> NoFields = new Dictionary<string, string[]>();

    public ApiError(string code, string message, int status, IReadOnlyDictionary<string, string[]>? fieldErrors = null, string? traceId = null)
    {
        Code = code;
        Message = message;
        Status = status;
        FieldErrors = fieldErrors ?? NoFields;
        TraceId = traceId;
    }

    /// <summary>429 의 다시 시도할 때까지 기다릴 시간 (Retry-After). 409 idempotency.in_progress 에도 온다.</summary>
    public TimeSpan? RetryAfter { get; internal set; }

    /// <summary>426 의 최소 버전 (서버 Neo:Web:ClientVersion:Minimum).</summary>
    public string? MinimumVersion { get; internal set; }

    /// <summary>426 의 업데이트 주소 (스토어 링크). 없으면 null.</summary>
    public string? UpdateUrl { get; internal set; }

    /// <summary>403 account.sanctioned 의 제재 사유.</summary>
    public string? SanctionReason { get; internal set; }

    /// <summary>403 account.sanctioned 의 제재 종료 시각 (UTC). 영구 정지면 null.</summary>
    public DateTime? SanctionEndsAtUtc { get; internal set; }

    /// <summary>409 economy.insufficient_balance 의 모자란 자산 (종류 · 코드 · 필요량 · 보유량). 다른 오류면 null.</summary>
    public BalanceShortfall? Shortfall { get; internal set; }

    /// <summary>
    /// 서버가 ProblemDetails 에 덧붙인 그 밖의 값 (게임 API 의 Error.Extensions — 예: 서버가 계산한 점수). 위의 속성으로 읽는 값은 빠진다.
    /// <c>error.Extensions.TryGetValue("score", out var score) ? score.GetInt64() : …</c>
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> Extensions { get; internal set; } = NoExtensions;

    /// <summary>오류 코드 (예: "validation", "account.invalid_credentials", "version_mismatch", "network_error").</summary>
    public string Code { get; }

    /// <summary>사용자에게 보여 줄 문구.</summary>
    public string Message { get; }

    /// <summary>HTTP 상태 코드. 응답을 받지 못했으면 0.</summary>
    public int Status { get; }

    /// <summary>필드별 검증 오류 (ProblemDetails 의 errors). 키는 서버 DTO 속성 이름 (예: "Email", "HeroName").</summary>
    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }

    public string? TraceId { get; }

    private static readonly IReadOnlyDictionary<string, JsonElement> NoExtensions = new Dictionary<string, JsonElement>();

    /// <summary>응답을 받지 못했다 (네트워크 오류·시간 초과).</summary>
    public bool IsNetworkError => Status == 0;

    public bool IsUnauthorized => Status == 401;

    /// <summary>다른 사람이 먼저 바꿨다 (412 — If-Match 행 버전 불일치). 다시 읽고 시도한다.</summary>
    public bool IsVersionMismatch => Status == 412;

    /// <summary>요청이 너무 많다 (429). <see cref="RetryAfter"/> 뒤에 다시 시도한다 (NeoClientOptions.RateLimitRetries 로 자동 재시도).</summary>
    public bool IsRateLimited => Status == 429;

    /// <summary>클라이언트를 업데이트해야 한다 (426). <see cref="UpdateUrl"/> 로 안내한다 — NeoClient.UpdateRequired 이벤트도 온다.</summary>
    public bool IsUpdateRequired => Status == 426;

    /// <summary>계정이 제재 중이다 (403 account.sanctioned). <see cref="SanctionReason"/> · <see cref="SanctionEndsAtUtc"/> — NeoClient.Sanctioned 이벤트도 온다.</summary>
    public bool IsSanctioned => Code == ApiErrorCodes.Sanctioned;

    /// <summary>같은 Idempotency-Key 의 요청을 서버가 아직 처리하고 있다 (409). 잠시 뒤 같은 키로 다시 보낸다.</summary>
    public bool IsIdempotencyInProgress => Code == ApiErrorCodes.IdempotencyInProgress;

    /// <summary>Idempotency-Key 를 내용이 다른 요청에 다시 썼다 (422). 새 키로 보낸다.</summary>
    public bool IsIdempotencyKeyReused => Code == ApiErrorCodes.IdempotencyKeyReused;

    /// <summary>재화 · 아이템이 모자란다 (409 economy.insufficient_balance). <see cref="Shortfall"/>.</summary>
    public bool IsInsufficientBalance => Code == ApiErrorCodes.InsufficientBalance;

    /// <summary>필드의 첫 오류 문구 (대소문자 무시). 없으면 null.</summary>
    public string? Field(string name)
    {
        foreach (var pair in FieldErrors)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase) && pair.Value.Length > 0) return pair.Value[0];
        }

        return null;
    }

    public override string ToString() => Status == 0 ? $"{Code}: {Message}" : $"{Status} {Code}: {Message}";
}

/// <summary>모자란 자산 (409 economy.insufficient_balance).</summary>
public sealed class BalanceShortfall
{
    public BalanceShortfall(string kind, string code, long required, long available)
    {
        Kind = kind;
        Code = code;
        Required = required;
        Available = available;
    }

    /// <summary>"currency" 또는 "item".</summary>
    public string Kind { get; }

    public string Code { get; }

    public long Required { get; }

    public long Available { get; }

    public override string ToString() => $"{Kind}:{Code} {Available}/{Required}";
}

/// <summary>클라이언트가 만드는 오류 코드 (응답이 없을 때).</summary>
public static class ApiErrorCodes
{
    public const string NetworkError = "network_error";
    public const string Timeout = "timeout";

    /// <summary>응답 본문을 해석하지 못했다 (서버 버전 불일치 등).</summary>
    public const string InvalidResponse = "invalid_response";

    /// <summary>로그인이 필요한 호출인데 세션이 없다 (요청을 보내지 않음).</summary>
    public const string NotSignedIn = "not_signed_in";

    /// <summary>리프레시 토큰이 거부됐다 — 서버 코드 account.refresh_invalid 와 같다.</summary>
    public const string RefreshInvalid = "account.refresh_invalid";

    public const string TwoFactorRequired = "account.two_factor_required";

    public const string EmailNotConfirmed = "account.email_not_confirmed";

    /// <summary>이 기기의 게스트 계정은 이미 승격됐다 — 이메일 또는 연결한 계정으로 로그인한다.</summary>
    public const string GuestUpgraded = "account.guest_upgraded";

    /// <summary>서버가 게스트 로그인을 끈 상태.</summary>
    public const string GuestDisabled = "account.guest_disabled";

    /// <summary>ID 토큰 검증 실패 (서명 · aud · 만료 · nonce).</summary>
    public const string ExternalTokenInvalid = "account.external_token_invalid";

    /// <summary>재화 · 아이템 부족 (409) — Neo.Economy.Contracts.EconomyErrorCodes 와 같다.</summary>
    public const string InsufficientBalance = "economy.insufficient_balance";

    /// <summary>같은 참조 ID 로 다른 원장 작업이 이미 처리됐다 (409).</summary>
    public const string LedgerReferenceConflict = "economy.reference_conflict";

    /// <summary>요청이 너무 많다 (429).</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>최소 버전보다 낮은 클라이언트 (426).</summary>
    public const string UpdateRequired = "client.update_required";

    /// <summary>서버가 클라이언트 버전 헤더를 요구한다 (426 — NeoClientOptions.ClientVersion 을 지정한다).</summary>
    public const string ClientVersionRequired = "client.version_required";

    /// <summary>계정 제재 중 (403).</summary>
    public const string Sanctioned = "account.sanctioned";

    /// <summary>같은 Idempotency-Key 의 요청을 아직 처리하는 중 (409).</summary>
    public const string IdempotencyInProgress = "idempotency.in_progress";

    /// <summary>Idempotency-Key 를 다른 요청에 다시 썼다 (422).</summary>
    public const string IdempotencyKeyReused = "idempotency.key_reused";

    /// <summary>Idempotency-Key 가 필요한 API 에 키가 없다 (400).</summary>
    public const string IdempotencyKeyRequired = "idempotency.key_required";
}

/// <summary>본문 없는 호출 결과. 예외를 던지지 않고 성공/실패를 돌려준다 (취소만 OperationCanceledException).</summary>
public class ApiResult
{
    protected ApiResult(int status, ApiError? error, string? etag)
    {
        Status = status;
        Error = error;
        ETag = etag;
    }

    public bool IsSuccess => Error is null;

    public bool IsFailure => Error is not null;

    /// <summary>HTTP 상태 코드 (응답이 없으면 0).</summary>
    public int Status { get; }

    public ApiError? Error { get; }

    /// <summary>응답의 ETag 헤더 (행 버전 — 다음 PUT · DELETE 의 If-Match 로 돌려준다).</summary>
    public string? ETag { get; }

    /// <summary>ETag 를 행 버전 숫자로 (<c>"42"</c> → 42). 없거나 숫자가 아니면 null.</summary>
    public long? Version => NeoETag.Parse(ETag);

    public static ApiResult Success(int status = 204, string? etag = null) => new(status, null, etag);

    public static ApiResult Failure(ApiError error) => new(error.Status, error, null);

    public override string ToString() => IsSuccess ? $"성공 {Status}" : Error!.ToString();
}

/// <summary>본문이 있는 호출 결과.</summary>
public sealed class ApiResult<T> : ApiResult
{
    private readonly T? _value;

    private ApiResult(int status, T? value, ApiError? error, string? etag) : base(status, error, etag) => _value = value;

    /// <summary>성공한 값. 실패한 결과에서 읽으면 InvalidOperationException.</summary>
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("실패한 결과에는 값이 없습니다: " + Error);

    /// <summary>실패하면 기본값.</summary>
    public T? ValueOrDefault => _value;

    public static ApiResult<T> Success(T value, int status = 200, string? etag = null) => new(status, value, null, etag);

    public static new ApiResult<T> Failure(ApiError error) => new(error.Status, default, error, null);
}

/// <summary>ETag · If-Match 값 (서버 NeoResults.ETag 와 같은 형식: <c>"42"</c>).</summary>
public static class NeoETag
{
    /// <summary>행 버전 → If-Match 헤더 값.</summary>
    public static string IfMatch(long version) => "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"";

    /// <summary><c>"42"</c> · <c>W/"42"</c> → 42.</summary>
    public static long? Parse(string? etag)
    {
        var value = etag?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value!.StartsWith("W/", StringComparison.Ordinal)) value = value.Substring(2);
        if (value.Length < 3 || value[0] != '"' || value[value.Length - 1] != '"') return null;
        return long.TryParse(value.Substring(1, value.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null;
    }
}
