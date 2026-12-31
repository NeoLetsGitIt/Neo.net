using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Ai.Contracts;

namespace Neo.Ai;

public static class AiModelBuilderExtensions
{
    /// <summary>AI 사용 기록 테이블(NeoAiUsages)을 DbContext 모델에 넣는다 (OnModelCreating 에서).</summary>
    public static ModelBuilder AddNeoAi(this ModelBuilder builder)
    {
        NeoAiUsage.Configure(builder);
        return builder;
    }
}

public static class AiServiceCollectionExtensions
{
    /// <summary>
    /// <see cref="IAiService"/> 를 TContext 위에 등록한다 (설정 <c>Neo:Ai</c>).
    /// TContext 의 OnModelCreating 에 <c>modelBuilder.AddNeoAi()</c> 가 있어야 한다.
    /// </summary>
    public static IServiceCollection AddNeoAi<TContext>(this IServiceCollection services, IConfiguration configuration, Action<AiOptions>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<AiOptions>(configuration.GetSection(AiOptions.SectionName));
        if (configure is not null) services.PostConfigure(configure);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AiPrompts>();
        services.TryAddSingleton<IAiModelClient, ClaudeModelClient>();
        services.TryAddSingleton<IAiService, AiService<TContext>>();
        return services;
    }
}

public static class AiEndpointExtensions
{
    /// <summary>
    /// 로그인한 회원에게 모델 선택 설정을 준다 (<c>GET api/ai/settings</c>).
    /// 아무 글이나 AI 에 보내는 API 는 일부러 없다 — 지시문은 서버의 기능 코드가 정하고 <see cref="IAiService"/> 를 부른다.
    /// </summary>
    public static IEndpointRouteBuilder MapNeoAiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(AiRoutes.Settings, (IAiService ai) => Results.Ok(ai.Settings))
            .RequireAuthorization().WithTags("Ai").WithName("GetAiSettings").Produces<AiSettingsDto>();
        return endpoints;
    }
}
