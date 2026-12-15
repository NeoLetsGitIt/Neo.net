using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Neo.Core.Results;

namespace Neo.Web.Errors;

/// <summary>미들웨어에서 ProblemDetails 응답을 쓴다 (엔드포인트 밖 — 요청 제한 · 최소 버전 · 멱등 키 · 접근 차단).</summary>
public static class ProblemWriter
{
    public static Task WriteAsync(HttpContext httpContext, Error error, int? statusCode = null)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var problem = ProblemDetailsMapper.ToProblemDetails(error, httpContext, statusCode);
        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status400BadRequest;
        return Results.Json(problem, statusCode: problem.Status, contentType: "application/problem+json").ExecuteAsync(httpContext);
    }

    /// <summary>인증된 요청의 사용자 ID (NameIdentifier, 없으면 sub). 인증 안 됐으면 null.</summary>
    internal static string? UserIdOf(HttpContext httpContext)
        => httpContext.User.Identity?.IsAuthenticated == true
            ? httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? httpContext.User.FindFirstValue("sub")
            : null;
}
