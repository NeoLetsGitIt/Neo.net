using Neo.Web.Idempotency;
using Neo.Web.RateLimiting;
using Neo.Web.Versioning;

namespace Neo.Web;

/// <summary>appsettings 의 "Neo:Web" 섹션.</summary>
public sealed class NeoWebOptions
{
    public const string SectionName = "Neo:Web";

    /// <summary>API 경로 접두사. 이 경로의 예외는 항상 ProblemDetails JSON 으로 응답한다.</summary>
    public string ApiPathPrefix { get; set; } = "/api";

    /// <summary>화면 요청의 예외를 보여줄 오류 페이지 경로. null 이면 모든 요청에 ProblemDetails 응답.</summary>
    public string? ErrorPagePath { get; set; } = "/Home/Error";

    public string ApiTitle { get; set; } = "Neo API";

    /// <summary>Swagger UI 사용 (기본: 개발 환경에서만).</summary>
    public bool EnableSwagger { get; set; } = true;

    public bool SwaggerInProduction { get; set; }

    /// <summary>CORS 허용 Origin. 비어 있으면 CORS 미사용.</summary>
    public string[] CorsOrigins { get; set; } = Array.Empty<string>();

    public string HealthCheckPath { get; set; } = "/health";

    /// <summary>
    /// 데이터 보호 키(로그인 쿠키, 이메일 인증·비밀번호 재설정 토큰 암호화) 저장 경로.
    /// 컨테이너/여러 서버 환경에서는 반드시 영구 볼륨(또는 공유 저장소)으로 지정해야 재시작 후에도 로그인이 유지된다.
    /// </summary>
    public string? DataProtectionKeysPath { get; set; }

    /// <summary>데이터 보호 애플리케이션 이름 (여러 인스턴스가 같은 키를 쓰려면 동일해야 한다).</summary>
    public string? DataProtectionApplicationName { get; set; }

    /// <summary>
    /// 리버스 프록시(nginx, ingress, 로드밸런서) 뒤에서 X-Forwarded-For/Proto 를 신뢰한다.
    /// 원래 스킴(https)·클라이언트 IP 를 알아야 메일 링크, 리디렉션, 로그가 정확해진다.
    /// </summary>
    public bool UseForwardedHeaders { get; set; }

    /// <summary>지원 문화권. 요청 문화권은 ?culture= → 쿠키(/culture/{c} 로 설정) → Accept-Language 순으로 정한다.</summary>
    public string[] SupportedCultures { get; set; } = { "ko", "en" };

    /// <summary>요청에서 문화권을 알 수 없을 때, 그리고 번역이 없을 때 쓰는 문화권.</summary>
    public string DefaultCulture { get; set; } = "ko";

    /// <summary>서비스 메시지 카탈로그 폴더 (콘텐츠 루트 기준). 이 폴더의 "*.{문화권}.json" 을 읽는다.</summary>
    public string LocalizationPath { get; set; } = "Resources";

    /// <summary>요청 제한 ("Neo:Web:RateLimit" — Enabled 가 true 일 때만).</summary>
    public NeoRateLimitOptions RateLimit { get; set; } = new();

    /// <summary>최소 클라이언트 버전 ("Neo:Web:ClientVersion" — Minimum 이 있을 때만).</summary>
    public NeoClientVersionOptions ClientVersion { get; set; } = new();

    /// <summary>Idempotency-Key ("Neo:Web:Idempotency" — RequireIdempotency · [Idempotent] 가 붙은 엔드포인트에만).</summary>
    public NeoIdempotencyOptions Idempotency { get; set; } = new();
}
