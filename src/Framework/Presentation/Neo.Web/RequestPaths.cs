using Microsoft.AspNetCore.Http;

namespace Neo.Web;

/// <summary>요청 제한 · 클라이언트 버전 확인처럼 전체에 거는 검사에서 빼는 경로: 상태 확인과 설정의 ExemptPaths (접두 경로).</summary>
internal static class RequestPaths
{
    public static bool IsExempt(PathString path, NeoWebOptions web, IEnumerable<string> exemptPaths)
        => path.StartsWithSegments(web.HealthCheckPath, StringComparison.OrdinalIgnoreCase)
            || exemptPaths.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
}
