using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Neo.Config.Web;

/// <summary>설정 API 권한 정책 이름 (model/CommonDB/Config 의 Api read · write 와 같다).</summary>
public static class NeoConfigPolicies
{
    public const string Read = "NeoConfig.Read";
    public const string Write = "NeoConfig.Write";
}

public static class NeoConfigWebExtensions
{
    /// <summary>
    /// 설정 API 정책의 기본 정의: 둘 다 로그인만 요구한다. 설정 값에는 비밀이 섞일 수 있어 조회도 공개하지 않는다 (docs/ENTITY_CODEGEN.md §7.3).
    /// 역할 등을 요구하려면 이 호출 뒤에 같은 이름으로 다시 정의한다 (나중 정의가 이긴다).
    /// </summary>
    public static IServiceCollection AddNeoConfigPolicies(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(NeoConfigPolicies.Read, p => p.RequireAuthenticatedUser())
            .AddPolicy(NeoConfigPolicies.Write, p => p.RequireAuthenticatedUser());
        return services;
    }

    /// <summary>
    /// 설정 API 전체를 등록한다 (<c>api/config/…</c>): 서버 CRUD(<c>servers</c>) + 설정 값(<c>values</c> — 손으로 쓴 SP).
    /// 그룹에 손코드 엔드포인트를 더하려면 Map&lt;엔티티&gt;Api · MapConfigProcedureApi 를 직접 부른다.
    /// </summary>
    public static IEndpointRouteBuilder MapNeoConfigApi(this IEndpointRouteBuilder app)
    {
        app.MapConfigServerApi();
        app.MapConfigProcedureApi();
        return app;
    }
}
