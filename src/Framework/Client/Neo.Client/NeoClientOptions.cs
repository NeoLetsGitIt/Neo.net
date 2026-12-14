using System.Text.Json.Serialization.Metadata;

namespace Neo.Client;

/// <summary>NeoClient 설정.</summary>
public sealed class NeoClientOptions
{
    /// <summary>서버 주소 (예: https://api.example.com/). 경로는 이 주소 기준 상대 경로("api/heroes")로 부른다.</summary>
    public Uri? BaseUrl { get; set; }

    /// <summary>요청 언어 (Accept-Language — "ko", "en"). 서버 오류 문구가 이 언어로 온다. 비우면 보내지 않는다(서버 기본 ko).</summary>
    public string? Language { get; set; }

    /// <summary>요청 하나의 시간 제한 (기본 30초). 넘으면 ApiError "timeout".</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>클라이언트 버전 (X-Neo-Client-Version 헤더 — 서버가 오래된 클라이언트를 구분할 때). 예: "1.4.2 (Unity Android)".</summary>
    public string? ClientVersion { get; set; }

    /// <summary>로그인 때 리프레시 토큰에 기록할 기기 이름 (기기별 로그아웃·감사용, 선택).</summary>
    public string? DeviceName { get; set; }

    /// <summary>토큰 저장소 (기본 메모리 — 앱을 끄면 로그아웃). 엔진 어댑터의 저장소를 넣는다.</summary>
    public ITokenStore? TokenStore { get; set; }

    /// <summary>게스트 로그인의 기기 자격 증명 저장소 (기본 메모리). 토큰 저장소와 따로 둔다 — 로그아웃해도 남아야 한다.</summary>
    public IDeviceCredentialStore? DeviceCredentialStore { get; set; }

    /// <summary>이벤트·실시간 콜백을 넘길 메인 스레드 (기본: 바로 실행). 엔진 어댑터의 디스패처를 넣는다.</summary>
    public IMainThreadDispatcher? Dispatcher { get; set; }

    /// <summary>액세스 토큰 만료가 이만큼 남으면 요청 전에 미리 갱신한다 (기본 60초).</summary>
    public TimeSpan RefreshBeforeExpiry { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>HTTP 처리기 (테스트·프록시·인증서 고정 등). 비우면 기본 HttpClientHandler. NeoClient 가 해제하지 않는다.</summary>
    public HttpMessageHandler? HttpMessageHandler { get; set; }

    /// <summary>서비스 DTO 의 소스 생성 컨텍스트 (IL2CPP 안전). 프레임워크 DTO 컨텍스트보다 먼저 찾는다.</summary>
    public IList<IJsonTypeInfoResolver> JsonTypeInfoResolvers { get; } = new List<IJsonTypeInfoResolver>();

    /// <summary>
    /// 컨텍스트에 없는 타입을 리플렉션으로 직렬화한다 (기본 true — 편의). IL2CPP 빌드에서 타입이 잘려 나가면
    /// 소스 생성 컨텍스트를 등록하거나 link.xml 로 보존하고, 확실히 하려면 false 로 둔다.
    /// </summary>
    public bool AllowReflectionSerialization { get; set; } = true;

    /// <summary>
    /// 429(요청 과다)를 받으면 Retry-After 만큼 기다렸다가 다시 보내는 횟수 (기본 0 — 다시 보내지 않고 <see cref="ApiError.IsRateLimited"/> 로 돌려준다).
    /// 기다릴 시간이 <see cref="MaxRateLimitDelay"/> 보다 길면 다시 보내지 않는다. 본문까지 같은 요청을 다시 보내므로 Idempotency-Key 를 붙인 호출이 안전하다.
    /// </summary>
    public int RateLimitRetries { get; set; }

    /// <summary>429 재시도 때 기다릴 최대 시간 (기본 10초).</summary>
    public TimeSpan MaxRateLimitDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>현재 시각 (토큰 만료 판단용 — 테스트에서 바꾼다).</summary>
    public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;
}

/// <summary>클라이언트가 만드는 오류 문구 (서버 문구는 서버가 번역한다).</summary>
internal static class ClientText
{
    public static string NetworkError(string? language) => IsKorean(language)
        ? "서버에 연결할 수 없습니다. 네트워크를 확인해 주세요."
        : "Cannot reach the server. Please check your network.";

    public static string Timeout(string? language) => IsKorean(language)
        ? "서버 응답이 늦습니다. 잠시 후 다시 시도해 주세요."
        : "The server took too long to respond. Please try again.";

    public static string InvalidResponse(string? language) => IsKorean(language)
        ? "서버 응답을 해석하지 못했습니다."
        : "Could not read the server response.";

    public static string NotSignedIn(string? language) => IsKorean(language)
        ? "로그인이 필요합니다."
        : "Please sign in.";

    public static string Failure(string? language, int status) => IsKorean(language)
        ? $"요청을 처리하지 못했습니다 ({status})."
        : $"The request failed ({status}).";

    // 서버 기본 언어가 ko 이므로 언어를 정하지 않았으면 한국어
    private static bool IsKorean(string? language) => string.IsNullOrEmpty(language) || language!.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
}
