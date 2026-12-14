using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Results;
using Neo.Web.Errors;

namespace Neo.Web.Security;

/// <summary>
/// 로그인한 사용자의 요청을 막을지 정한다 (제재 · 휴면 등). 등록된 모든 가드를 인증 직후 요청마다 확인하고,
/// 하나라도 오류를 돌려주면 그 오류의 ProblemDetails 로 끝낸다 (허브 협상 · 연결 포함).
/// Neo.Identity 의 제재(AddNeoSanctions)가 구현한다. 요청마다 불리므로 구현은 캐시해야 한다.
/// </summary>
public interface IUserAccessGuard
{
    /// <summary>막아야 하면 오류, 아니면 null.</summary>
    ValueTask<Error?> CheckAsync(string userId, CancellationToken cancellationToken = default);
}

/// <summary>이 엔드포인트는 <see cref="IUserAccessGuard"/> 를 건너뛴다 (로그아웃 · 이의 신청 등 제재 중에도 열어 둘 API).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class SkipUserAccessGuardAttribute : Attribute
{
}

public static class UserAccessGuards
{
    /// <summary><see cref="IUserAccessGuard"/> 를 건너뛴다.</summary>
    public static TBuilder SkipUserAccessGuard<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new SkipUserAccessGuardAttribute());

    /// <summary>등록된 가드를 차례로 확인한다. 막히면 첫 오류.</summary>
    public static async ValueTask<Error?> CheckAsync(IServiceProvider services, string userId, CancellationToken cancellationToken = default)
    {
        foreach (var guard in services.GetServices<IUserAccessGuard>())
        {
            if (await guard.CheckAsync(userId, cancellationToken).ConfigureAwait(false) is { } error) return error;
        }

        return null;
    }
}

/// <summary>인증 직후 <see cref="IUserAccessGuard"/> 를 확인한다. 가드가 없으면 그냥 지나간다.</summary>
public sealed class UserAccessGuardMiddleware
{
    private readonly RequestDelegate _next;

    public UserAccessGuardMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var userId = ProblemWriter.UserIdOf(context);
        if (userId is null || context.GetEndpoint()?.Metadata.GetMetadata<SkipUserAccessGuardAttribute>() is not null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var error = await UserAccessGuards.CheckAsync(context.RequestServices, userId, context.RequestAborted).ConfigureAwait(false);
        if (error is null)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        await ProblemWriter.WriteAsync(context, error).ConfigureAwait(false);
    }
}
