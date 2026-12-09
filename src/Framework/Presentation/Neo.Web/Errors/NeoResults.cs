using System.Globalization;
using Microsoft.AspNetCore.Http;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Web.Errors;

/// <summary>Minimal API 용 Result → IResult 변환 (컨트롤러의 FromResult 와 같은 규칙).</summary>
public static class NeoResults
{
    public static IResult From(Result result, HttpContext? httpContext = null)
        => result.IsSuccess ? Results.NoContent() : Problem(result.Error, httpContext);

    public static IResult From<T>(Result<T> result, HttpContext? httpContext = null)
        => result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error, httpContext);

    /// <summary>성공이면 200 과 함께 ETag 헤더 (행 버전) 를 붙인다. 클라이언트는 그 값을 PUT · DELETE 의 If-Match 로 돌려준다.</summary>
    public static IResult From<T>(Result<T> result, HttpContext httpContext, Func<T, long> version)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(version);
        if (!result.IsSuccess) return Problem(result.Error, httpContext);
        SetETag(httpContext, version(result.Value));
        return Results.Ok(result.Value);
    }

    public static IResult Problem(Error error, HttpContext? httpContext = null)
    {
        var problem = ProblemDetailsMapper.ToProblemDetails(error, httpContext);
        return Results.Json(problem, statusCode: problem.Status, contentType: "application/problem+json");
    }

    // ───────────────────────── ETag · If-Match (행 버전) ─────────────────────────

    /// <summary>행 버전 → 강한 ETag 값 (<c>"42"</c>).</summary>
    public static string ETag(long version) => $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    public static void SetETag(HttpContext httpContext, long version)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        httpContext.Response.Headers.ETag = ETag(version);
    }

    /// <summary>
    /// If-Match 헤더 → 행 버전. 헤더가 없거나 <c>*</c> 면 <paramref name="version"/> 은 null (검사하지 않는다 — 마지막에 쓴 쪽이 이긴다).
    /// <c>"42"</c> · <c>W/"42"</c> 를 받는다. 값이 여럿이거나 정수가 아니면 false (400 으로 돌려준다).
    /// </summary>
    public static bool TryParseIfMatch(string? ifMatch, out long? version)
    {
        version = null;
        var value = ifMatch?.Trim();
        if (string.IsNullOrEmpty(value) || value == "*") return true;

        if (value.StartsWith("W/", StringComparison.Ordinal)) value = value[2..];
        if (value.Length < 3 || value[0] != '"' || value[^1] != '"') return false;
        if (!long.TryParse(value.AsSpan(1, value.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)) return false;

        version = parsed;
        return true;
    }

    /// <summary>If-Match 형식이 잘못되었을 때의 400 응답.</summary>
    public static IResult InvalidIfMatch(HttpContext? httpContext = null)
    {
        var message = NeoText.Get("neo.error.invalid_if_match");
        return Problem(Error.Validation(message, new Dictionary<string, string[]> { ["If-Match"] = [message] }), httpContext);
    }
}
