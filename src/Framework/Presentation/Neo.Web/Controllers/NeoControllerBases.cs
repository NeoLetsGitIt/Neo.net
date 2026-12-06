using Microsoft.AspNetCore.Mvc;
using Neo.Core.Results;
using Neo.Web.Errors;

namespace Neo.Web.Controllers;

/// <summary>
/// REST API 컨트롤러 기반 클래스. 서비스의 Result 를 HTTP 응답으로 일관되게 변환한다.
/// 성공 → 200/201/204 + 데이터, 실패 → ProblemDetails (400/404/409/...)
/// </summary>
[ApiController]
public abstract class NeoApiControllerBase : ControllerBase
{
    protected IActionResult FromResult(Result result)
        => result.IsSuccess ? NoContent() : ProblemFrom(result.Error);

    protected ActionResult<T> FromResult<T>(Result<T> result)
        => result.IsSuccess ? Ok(result.Value) : ProblemFrom(result.Error);

    /// <summary>생성 성공 시 201 Created + Location 헤더.</summary>
    protected ActionResult<T> CreatedFromResult<T>(Result<T> result, string actionName, Func<T, object> routeValues)
        => result.IsSuccess ? CreatedAtAction(actionName, routeValues(result.Value), result.Value) : ProblemFrom(result.Error);

    protected ObjectResult ProblemFrom(Error error)
    {
        var problem = ProblemDetailsMapper.ToProblemDetails(error, HttpContext);
        return new ObjectResult(problem)
        {
            StatusCode = problem.Status,
            ContentTypes = { "application/problem+json" },
        };
    }
}

public enum AlertType
{
    Success,
    Info,
    Warning,
    Danger,
}

/// <summary>
/// 화면(MVC) 컨트롤러 기반 클래스. 서비스 오류를 ModelState 로 옮기고, 리다이렉트 후 알림 메시지를 전달한다.
/// </summary>
public abstract class NeoMvcControllerBase : Controller
{
    public const string AlertMessageKey = "Neo.Alert.Message";
    public const string AlertTypeKey = "Neo.Alert.Type";

    /// <summary>Error 의 필드별 상세를 ModelState 에 추가한다 (폼에 그대로 표시됨).</summary>
    protected void AddErrors(Error error)
    {
        if (error.Details is { Count: > 0 })
        {
            foreach (var (field, messages) in error.Details)
                foreach (var message in messages)
                    ModelState.AddModelError(field, message);
        }
        else
        {
            ModelState.AddModelError(string.Empty, error.Message);
        }
    }

    /// <summary>다음 요청(리다이렉트 후 화면)에 표시할 알림.</summary>
    protected void Alert(string message, AlertType type = AlertType.Success)
    {
        TempData[AlertMessageKey] = message;
        TempData[AlertTypeKey] = type.ToString().ToLowerInvariant();
    }

    /// <summary>실패 Result 를 오류 상태 코드에 맞는 화면 응답으로 변환한다.</summary>
    protected IActionResult ErrorView(Error error)
    {
        Response.StatusCode = ProblemDetailsMapper.ToStatusCode(error.Type);
        return error.Type == ErrorType.NotFound ? NotFound() : BadRequest(error.Message);
    }
}
