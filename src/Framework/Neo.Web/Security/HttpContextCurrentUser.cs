using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Neo.Core.Abstractions;

namespace Neo.Web.Security;

/// <summary>
/// 현재 스코프의 사용자(ClaimsPrincipal)를 명시적으로 지정할 때 사용한다.
/// HttpContext 가 없는 곳(Blazor 대화형 회로, 백그라운드 작업)에서 서비스를 호출하기 전에 설정한다.
/// </summary>
public sealed class CurrentPrincipalAccessor
{
    public ClaimsPrincipal? Principal { get; set; }
}

/// <summary>
/// 클레임 기반 현재 사용자. 우선순위: CurrentPrincipalAccessor.Principal → HttpContext.User.
/// </summary>
public sealed class HttpContextCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly CurrentPrincipalAccessor _principalAccessor;

    public HttpContextCurrentUser(IHttpContextAccessor httpContextAccessor, CurrentPrincipalAccessor principalAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
        _principalAccessor = principalAccessor;
    }

    private ClaimsPrincipal? Principal => _principalAccessor.Principal ?? _httpContextAccessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public string? UserId => Principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Principal?.FindFirstValue("sub");

    public string? UserName => Principal?.Identity?.Name ?? Principal?.FindFirstValue("name");

    public IReadOnlyCollection<string> Roles
        => Principal?.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray() ?? Array.Empty<string>();

    public bool IsInRole(string role) => Principal?.IsInRole(role) == true;
}
