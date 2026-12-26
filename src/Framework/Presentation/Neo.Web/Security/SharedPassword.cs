using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Web.Errors;

namespace Neo.Web.Security;

/// <summary>공용 비밀번호 잠금 설정 ("Neo:SharedPassword").</summary>
public sealed class SharedPasswordOptions
{
    public const string SectionName = "Neo:SharedPassword";

    /// <summary>함께 쓰는 비밀번호. 비어 있으면 아무도 들어올 수 없다. 저장소에 넣지 말고 환경 변수(Neo__SharedPassword__Password)로 준다.</summary>
    public string Password { get; set; } = "";

    /// <summary>한 번 들어온 기기에 다시 묻지 않는 날 수.</summary>
    public int Days { get; set; } = 90;

    /// <summary>한 주소에서 WindowMinutes 동안 시도할 수 있는 횟수 (맞은 것도 센다).</summary>
    public int Attempts { get; set; } = 10;

    public int WindowMinutes { get; set; } = 5;

    /// <summary>같은 호스트에서 여러 앱을 띄우면 서로 다르게 준다 (쿠키는 포트를 구분하지 않는다).</summary>
    public string CookieName { get; set; } = "neo-shared";
}

/// <param name="Token">true 면 쿠키 대신 토큰(accessToken)을 돌려준다 — 폰 앱처럼 주소가 다른 화면에서 쓴다.</param>
public sealed record SharedPasswordLogin(string? Password, bool Token = false);

/// <summary>
/// 회원 없이 비밀번호 하나로 잠그는 작은 앱용 (집 안 와이파이에서만 쓰는 도구 등). 회원 · 권한이 필요하면 Neo.Identity 를 쓴다.
/// <code>
/// builder.AddNeoWeb();
/// builder.AddNeoSharedPassword();
/// app.UseNeoWeb();
/// app.MapNeoSharedPassword();                                              // POST /api/login {password, token}
/// app.MapGet("/api/things", …).RequireAuthorization(SharedPassword.Policy);
/// </code>
/// 비밀번호를 바꾸면 전에 들어온 기기는 모두 다시 넣어야 한다. 화면 쪽은 npm @neo/app 의 login · fetchImage.
/// 다시 켜도 로그인이 유지되게 하려면 Neo:Web:DataProtectionKeysPath 를 준다.
/// </summary>
public static class SharedPassword
{
    /// <summary>쿠키나 토큰으로 들어온 기기만 통과하는 정책.</summary>
    public const string Policy = "neo.shared_password";

    private const string Cookie = CookieAuthenticationDefaults.AuthenticationScheme;
    private const string Bearer = BearerTokenDefaults.AuthenticationScheme;
    private const string Stamp = "neo.shared_password";

    public static WebApplicationBuilder AddNeoSharedPassword(this WebApplicationBuilder builder, Action<SharedPasswordOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = builder.Configuration.GetSection(SharedPasswordOptions.SectionName).Get<SharedPasswordOptions>() ?? new SharedPasswordOptions();
        configure?.Invoke(options);

        var lifetime = TimeSpan.FromDays(options.Days);
        var stamp = options.Password.Length == 0 ? null : Hash(options.Password);
        builder.Services.AddSingleton(new Gate(options, stamp));
        builder.Services.AddAuthentication(Cookie)
            .AddBearerToken(Bearer, o => o.BearerTokenExpiration = lifetime)
            .AddCookie(Cookie, o =>
            {
                o.Cookie.Name = options.CookieName;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.ExpireTimeSpan = lifetime;
                // 로그인 화면으로 보내지 않고 상태 코드로 알린다. 화면은 401 이면 비밀번호를 묻는다
                o.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                o.Events.OnRedirectToAccessDenied = o.Events.OnRedirectToLogin;
            });
        builder.Services.AddAuthorizationBuilder().AddPolicy(Policy, p => p
            .AddAuthenticationSchemes(Cookie, Bearer)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => stamp is not null && Same(context.User.FindFirstValue(Stamp), stamp)));
        return builder;
    }

    public static RouteHandlerBuilder MapNeoSharedPassword(this WebApplication app, string pattern = "/api/login")
        => app.MapPost(pattern, (SharedPasswordLogin request, HttpContext http, Gate gate) => LoginAsync(request, http, gate));

    private static async Task<IResult> LoginAsync(SharedPasswordLogin request, HttpContext http, Gate gate)
    {
        using var lease = gate.Attempts.AttemptAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "");
        if (!lease.IsAcquired)
        {
            var seconds = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) : 60;
            http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var problem = ProblemDetailsMapper.ToProblemDetails(new Error("rate_limited", NeoText.Get("neo.error.rate_limited", seconds)), http);
            problem.Status = StatusCodes.Status429TooManyRequests;
            problem.Extensions["retryAfterSeconds"] = seconds;
            return Results.Json(problem, statusCode: problem.Status, contentType: "application/problem+json");
        }

        if (gate.Stamp is null || !Same(Hash(request.Password ?? ""), gate.Stamp))
            return NeoResults.Problem(new Error("wrong_password", NeoText.Get("neo.error.wrong_password"), ErrorType.Forbidden), http);

        var user = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "shared"), new(Stamp, gate.Stamp)], "SharedPassword"));
        if (request.Token) return Results.SignIn(user, authenticationScheme: Bearer);
        await http.SignInAsync(Cookie, user, new AuthenticationProperties { IsPersistent = true }).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool Same(string? a, string b)
        => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a ?? ""), Encoding.ASCII.GetBytes(b));

    internal sealed class Gate(SharedPasswordOptions options, string? stamp) : IDisposable
    {
        public string? Stamp { get; } = stamp;

        public PartitionedRateLimiter<string> Attempts { get; } = PartitionedRateLimiter.Create<string, string>(address =>
            RateLimitPartition.GetFixedWindowLimiter(address, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.Attempts,
                Window = TimeSpan.FromMinutes(options.WindowMinutes),
            }));

        public void Dispose() => Attempts.Dispose();
    }
}
