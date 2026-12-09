using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Neo.Core.Exceptions;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Web.Errors;

/// <summary>
/// 전역 예외 처리기 (.NET 8 IExceptionHandler).
/// - API 요청(/api/** 또는 JSON 요청): ProblemDetails JSON 응답
/// - 화면(MVC) 요청: 처리하지 않고 오류 페이지(NeoWebOptions.ErrorPagePath)로 넘긴다
/// </summary>
public sealed class NeoExceptionHandler : IExceptionHandler
{
    private readonly IProblemDetailsService _problemDetails;
    private readonly ILogger<NeoExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;
    private readonly NeoWebOptions _options;

    public NeoExceptionHandler(IProblemDetailsService problemDetails, ILogger<NeoExceptionHandler> logger, IHostEnvironment environment, NeoWebOptions options)
    {
        _problemDetails = problemDetails;
        _logger = logger;
        _environment = environment;
        _options = options;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        Error error;
        int status;

        if (exception is NeoException neo)
        {
            error = neo.ToError();
            status = ProblemDetailsMapper.ToStatusCode(error.Type);
            _logger.LogInformation("처리된 예외 {Code}: {Message}", neo.Code, neo.Message);
        }
        else
        {
            var message = _environment.IsDevelopment() ? exception.Message : NeoText.Get("neo.error.server");
            error = Error.Failure("server.error", message);
            status = StatusCodes.Status500InternalServerError;
            _logger.LogError(exception, "처리되지 않은 예외: {Path}", httpContext.Request.Path);
        }

        var api = IsApiRequest(httpContext);
        if (!api && _options.ErrorPagePath is not null)
            return false;

        httpContext.Response.StatusCode = status;
        var problem = ProblemDetailsMapper.ToProblemDetails(error, httpContext, status);
        if (await _problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem, Exception = exception }).ConfigureAwait(false))
            return true;

        // Accept 가 JSON 을 받지 않는다고 해도(text/html 등) API · 오류 페이지 없는 서비스는 ProblemDetails 로 답한다 (넘길 곳이 없다).
        await httpContext.Response.WriteAsJsonAsync(problem, (JsonSerializerOptions?)null, "application/problem+json", cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// ExceptionHandlingPath(오류 페이지)가 있으면 미들웨어가 처리기를 부르기 전에 Request.Path 를 그 경로로 바꾼다 —
    /// 원래 경로는 IExceptionHandlerPathFeature 에서 읽는다.
    /// </summary>
    private bool IsApiRequest(HttpContext context)
    {
        var path = context.Features.Get<IExceptionHandlerPathFeature>()?.Path is { } original ? new PathString(original) : context.Request.Path;
        return path.StartsWithSegments(_options.ApiPathPrefix, StringComparison.OrdinalIgnoreCase)
               || context.Request.Headers.Accept.Any(a => a?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true);
    }
}
