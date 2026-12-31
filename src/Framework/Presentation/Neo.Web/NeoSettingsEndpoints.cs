using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Core.Configuration;

namespace Neo.Web;

public static class NeoSettingsEndpoints
{
    public const string ReloadRoute = "neo/settings/reload";

    /// <summary>다른 사이트의 페이지가 이 PC 의 브라우저로 부르지 못하게 꼭 붙이는 헤더 (값은 아무것이나).</summary>
    public const string Header = "X-Neo-Settings";

    /// <summary>
    /// 설정을 다시 읽는 주소와, 화면이 받아 갈 주소를 만든다.
    /// <list type="bullet">
    /// <item><c>POST /neo/settings/reload</c> (<c>?check=true</c> 는 검사만): 같은 컴퓨터(컨테이너)에서 직접 부를 때만 있다. 프록시를 거친 요청에는 404</item>
    /// <item><c>GET /{화면}/settings.json</c>: 고친 것이 없으면 204</item>
    /// </list>
    /// </summary>
    public static IEndpointRouteBuilder MapNeoSettings(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(ReloadRoute, (HttpContext http, NeoSettings settings, ILoggerFactory loggers, bool check = false) =>
        {
            if (!IsLocal(http)) return Results.NotFound();
            var result = check ? settings.Check() : settings.Reload();
            var log = loggers.CreateLogger("Neo.Settings");
            if (!result.Succeeded) log.LogWarning("설정을 바꾸지 않았습니다. {Problems}", string.Join('\n', result.Problems));
            else if (!check) log.LogInformation("설정을 다시 읽었습니다: {Files}", string.Join(", ", result.Applied));
            return Results.Json(new { applied = result.Applied, problems = result.Problems }, statusCode: result.Succeeded ? 200 : 422);
        }).ExcludeFromDescription().AllowAnonymous().DisableAntiforgery();

        foreach (var web in endpoints.ServiceProvider.GetServices<NeoWebSettings>())
            endpoints.MapGet($"{web.Spa}/settings.json", (HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "no-cache";
                return web.Json is { } json ? Results.Text(json, "application/json") : Results.NoContent();
            }).ExcludeFromDescription().AllowAnonymous();
        return endpoints;
    }

    private static bool IsLocal(HttpContext http)
    {
        var headers = http.Request.Headers;
        return http.Connection.RemoteIpAddress is { } from && IPAddress.IsLoopback(from)
            && headers.ContainsKey(Header)
            && !headers.ContainsKey("X-Forwarded-For") && !headers.ContainsKey("X-Original-For") && !headers.ContainsKey("Forwarded") && !headers.ContainsKey("Via")
            && (http.Request.Host.Host is "localhost" || (IPAddress.TryParse(http.Request.Host.Host.Trim('[', ']'), out var host) && IPAddress.IsLoopback(host)));
    }
}
