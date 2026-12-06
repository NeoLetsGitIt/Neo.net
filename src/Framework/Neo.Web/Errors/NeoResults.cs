using Microsoft.AspNetCore.Http;
using Neo.Core.Results;

namespace Neo.Web.Errors;

/// <summary>Minimal API 용 Result → IResult 변환 (컨트롤러의 FromResult 와 같은 규칙).</summary>
public static class NeoResults
{
    public static IResult From(Result result, HttpContext? httpContext = null)
        => result.IsSuccess ? Results.NoContent() : Problem(result.Error, httpContext);

    public static IResult From<T>(Result<T> result, HttpContext? httpContext = null)
        => result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, httpContext);

    public static IResult Problem(Error error, HttpContext? httpContext = null)
    {
        var problem = ProblemDetailsMapper.ToProblemDetails(error, httpContext);
        return Results.Json(problem, statusCode: problem.Status, contentType: "application/problem+json");
    }
}
