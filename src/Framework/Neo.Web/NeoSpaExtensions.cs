using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Neo.Web;

/// <summary>
/// 같은 서버에서 SPA(React 등) 빌드 결과를 제공한다.
/// 빌드 결과(index.html + assets/)는 wwwroot/{basePath}/ 에 둔다 — clients/apps/*-web 의 vite build 가 그곳으로 출력한다.
/// 같은 출처이므로 CORS 없이 쿠키 로그인(api/account/login)을 그대로 쓴다.
/// </summary>
public static class NeoSpaExtensions
{
    /// <summary>
    /// <paramref name="basePath"/> 아래의 화면 주소(예: /app/heroes/3)를 모두 index.html 로 보낸다 (클라이언트 라우팅).
    /// 정적 파일(assets/*)은 UseNeoWeb 의 UseStaticFiles 가 먼저 처리한다. Blazor 등 다른 화면과 함께 쓸 수 있다.
    /// </summary>
    public static IEndpointConventionBuilder MapNeoSpa(this IEndpointRouteBuilder endpoints, string basePath = "app")
    {
        basePath = basePath.Trim('/');
        return endpoints.MapFallbackToFile($"{basePath}/{{**path}}", $"{basePath}/index.html", new StaticFileOptions
        {
            // index.html 은 배포마다 바뀌므로 캐시하지 않는다 (assets 파일 이름에는 해시가 있어 오래 캐시해도 된다).
            OnPrepareResponse = ctx => ctx.Context.Response.Headers[HeaderNames.CacheControl] = "no-cache",
        });
    }
}
