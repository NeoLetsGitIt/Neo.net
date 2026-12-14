using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Web.Errors;

/// <summary>Error 를 RFC 7807 ProblemDetails 로 변환한다. API 오류 응답 형식의 단일 기준.</summary>
public static class ProblemDetailsMapper
{
    public static int ToStatusCode(ErrorType type) => type switch
    {
        ErrorType.Validation => StatusCodes.Status400BadRequest,
        ErrorType.NotFound => StatusCodes.Status404NotFound,
        ErrorType.Conflict => StatusCodes.Status409Conflict,
        ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
        ErrorType.Forbidden => StatusCodes.Status403Forbidden,
        ErrorType.PreconditionFailed => StatusCodes.Status412PreconditionFailed,
        _ => StatusCodes.Status400BadRequest,
    };

    public static ProblemDetails ToProblemDetails(Error error, HttpContext? httpContext = null, int? statusCode = null)
    {
        var status = statusCode ?? ToStatusCode(error.Type);

        ProblemDetails problem = error.Details is { Count: > 0 }
            ? new ValidationProblemDetails(error.Details.ToDictionary(kv => kv.Key, kv => kv.Value))
            : new ProblemDetails();

        problem.Status = status;
        problem.Title = error.Type switch
        {
            ErrorType.Validation => NeoText.Get("neo.problem.validation"),
            ErrorType.NotFound => NeoText.Get("neo.problem.not_found"),
            ErrorType.Conflict => NeoText.Get("neo.problem.conflict"),
            ErrorType.Unauthorized => NeoText.Get("neo.problem.unauthorized"),
            ErrorType.Forbidden => NeoText.Get("neo.problem.forbidden"),
            ErrorType.PreconditionFailed => NeoText.Get("neo.problem.precondition_failed"),
            _ when status == StatusCodes.Status429TooManyRequests => NeoText.Get("neo.problem.too_many_requests"),
            _ when status == StatusCodes.Status426UpgradeRequired => NeoText.Get("neo.problem.upgrade_required"),
            _ when status == StatusCodes.Status422UnprocessableEntity => NeoText.Get("neo.problem.unprocessable"),
            _ => NeoText.Get(status >= 500 ? "neo.problem.server" : "neo.problem.failure"),
        };
        problem.Detail = error.Message;
        problem.Extensions["code"] = error.Code;
        if (error.Extensions is { Count: > 0 } extensions)
        {
            foreach (var pair in extensions)
            {
                if (pair.Key is not ("code" or "traceId")) problem.Extensions[pair.Key] = pair.Value;
            }
        }

        if (httpContext is not null)
        {
            problem.Instance = httpContext.Request.Path;
            problem.Extensions["traceId"] = httpContext.TraceIdentifier;
        }

        return problem;
    }
}
