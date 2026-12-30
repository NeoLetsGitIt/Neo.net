using System.Security.Claims;
using AspNet.Security.OAuth.KakaoTalk;
using AspNet.Security.OAuth.Naver;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Neo.Core.Localization;
using Neo.Identity.Contracts;
using Neo.Infrastructure.Caching;
using Neo.Infrastructure.Notifications;
using Neo.Infrastructure.Realtime;
using Neo.Web;
using Neo.Web.Errors;
using Neo.Web.Security;

namespace Neo.Identity;

/// <summary>appsettings 의 "Neo:Identity" 섹션.</summary>
public sealed class NeoIdentityOptions
{
    public const string SectionName = "Neo:Identity";

    /// <summary>메일 제목·본문에 쓰는 서비스 이름.</summary>
    public string ServiceName { get; set; } = "Neo";

    /// <summary>메일 링크의 기준 주소 (예: https://heroes.example.com). 비우면 현재 요청 주소를 사용한다.</summary>
    public string? PublicBaseUrl { get; set; }

    public int PasswordMinLength { get; set; } = 8;
    public bool PasswordRequireDigit { get; set; } = true;
    public bool PasswordRequireUppercase { get; set; }
    public bool PasswordRequireNonAlphanumeric { get; set; }

    /// <summary>true 면 이메일 인증 전에는 로그인(쿠키/토큰)할 수 없다.</summary>
    public bool RequireConfirmedEmail { get; set; }

    /// <summary>가입 시 인증 메일을 보낸다 (RequireConfirmedEmail 과 별개로, 주소 확인용).</summary>
    public bool SendConfirmationEmail { get; set; } = true;

    /// <summary>
    /// 이메일을 검증된 것으로 믿을 외부 로그인 제공자 (스킴 이름). 여기에 있는 제공자로 가입하면 EmailConfirmed=true.
    /// Google 은 검증된 주소만 제공한다. Apple(네이티브 ID 토큰)은 email_verified 가 true 일 때만. 카카오/네이버는 계정 설정에 따라 달라 기본으로 믿지 않는다.
    /// </summary>
    public string[] TrustedExternalEmailProviders { get; set; } = { "Google", "Apple" };

    /// <summary>
    /// 이메일을 주지 않아도 가입할 수 있는 외부 로그인 제공자 (스킴 이름). 카카오는 이메일 항목에 비즈 앱 전환과 심사가 필요하고,
    /// 네이버는 이용자가 이메일 제공을 뺄 수 있다. 이렇게 가입한 계정은 이메일이 비어 있고 그 소셜 계정으로만 로그인한다.
    /// </summary>
    public string[] EmailOptionalProviders { get; set; } = { KakaoTalkAuthenticationDefaults.AuthenticationScheme, NaverAuthenticationDefaults.AuthenticationScheme };

    /// <summary>게스트(기기) 로그인 (Neo:Identity:Guest). 기본은 꺼짐.</summary>
    public GuestLoginOptions Guest { get; set; } = new();

    /// <summary>표시 이름 규칙 (Neo:Identity:DisplayName) — 게스트 로그인의 표시 이름 · 표시 이름 바꾸기.</summary>
    public DisplayNameOptions DisplayName { get; set; } = new();

    /// <summary>
    /// 인증 없이 계정을 만들 수 있는 앱 로그인 엔드포인트(guest · external-token)에 붙일 ASP.NET Core 레이트 리밋 정책 이름.
    /// 정책은 서비스가 AddRateLimiter 로 등록하고 UseRateLimiter 를 켠다. 비우면 붙이지 않는다.
    /// </summary>
    public string? AppLoginRateLimitPolicy { get; set; }

    /// <summary>로그인 연속 실패 허용 횟수 (초과 시 잠금).</summary>
    public int MaxFailedAccessAttempts { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 10;

    /// <summary>
    /// 동시에 계산할 비밀번호 · 기기 비밀값 해시 수. 0 이면 서버 코어의 4분의 1 (적어도 1).
    /// 로그인이 몰릴 때 해시가 모든 코어를 차지해 다른 요청이 멈추는 것을 막는다.
    /// </summary>
    public int MaxConcurrentPasswordHashes { get; set; }

    /// <summary>이메일 인증·비밀번호 재설정 링크 유효 시간.</summary>
    public int TokenLifespanHours { get; set; } = 24;

    public string LoginPath { get; set; } = "/account/login";
    public string AccessDeniedPath { get; set; } = "/account/access-denied";
    public string ManagePath { get; set; } = "/account/manage";

    /// <summary>2단계 인증 코드 입력 화면 (비밀번호·외부 로그인 후 이동).</summary>
    public string TwoFactorPath { get; set; } = "/account/login-2fa";

    /// <summary>
    /// 앱 소셜 로그인 후 토큰을 돌려줄 수 있는 앱 주소 (예: "neoheroes://auth"). 토큰으로 로그인하는 웹 화면은 이 서버의 경로(예: "/app/")를 넣는다.
    /// 목록에 없는 주소로는 토큰을 보내지 않는다.
    /// </summary>
    public string[] MobileRedirectUris { get; set; } = Array.Empty<string>();

    public int CookieExpireDays { get; set; } = 14;

    /// <summary>회원 제재 (Neo:Identity:Sanctions). 기본 꺼짐.</summary>
    public SanctionOptions Sanctions { get; set; } = new();
}

public static class IdentityExtensions
{
    /// <summary>요청에 따라 쿠키(화면) 또는 JWT(Authorization: Bearer — API/앱)로 인증하는 스킴.</summary>
    public const string SmartScheme = "Neo.Smart";

    /// <summary>외부 로그인 설정 섹션: Neo:Identity:External:{Google|KakaoTalk|Naver}:{ClientId,ClientSecret}</summary>
    public const string ExternalSectionName = NeoIdentityOptions.SectionName + ":External";

    /// <summary>
    /// ASP.NET Core Identity(회원/역할/비밀번호/잠금/이메일 인증/소셜 로그인)를 등록한다.
    /// - 화면: 쿠키 인증 (/api 요청은 로그인 페이지로 리다이렉트하지 않고 401/403)
    /// - API/앱: Neo:Jwt:SigningKey 가 있으면 JWT 도 함께 받는다 (요청 헤더로 자동 선택)
    /// - 소셜: Neo:Identity:External:* 의 ClientId 가 있는 제공자만 활성화
    /// TContext 는 NeoIdentityDbContext&lt;TUser&gt; 를 상속하고, AddNeoSqlServer 등으로 등록돼 있어야 한다.
    /// </summary>
    public static IServiceCollection AddNeoIdentity<TUser, TContext>(this IServiceCollection services, IConfiguration configuration, Action<NeoIdentityOptions>? configure = null)
        where TUser : NeoUser, new()
        where TContext : DbContext
    {
        var options = configuration.GetSection(NeoIdentityOptions.SectionName).Get<NeoIdentityOptions>() ?? new NeoIdentityOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        services.AddIdentity<TUser, IdentityRole>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.SignIn.RequireConfirmedEmail = options.RequireConfirmedEmail;
                o.Password.RequiredLength = options.PasswordMinLength;
                o.Password.RequireDigit = options.PasswordRequireDigit;
                o.Password.RequireUppercase = options.PasswordRequireUppercase;
                o.Password.RequireNonAlphanumeric = options.PasswordRequireNonAlphanumeric;
                o.Password.RequireLowercase = false;
                o.Lockout.MaxFailedAccessAttempts = options.MaxFailedAccessAttempts;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(options.LockoutMinutes);
            })
            .AddEntityFrameworkStores<TContext>()
            .AddSignInManager<NeoSignInManager<TUser>>()
            .AddErrorDescriber<LocalizedIdentityErrorDescriber>()
            .AddDefaultTokenProviders();

        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(options.TokenLifespanHours));

        services.ConfigureApplicationCookie(cookie =>
        {
            cookie.LoginPath = options.LoginPath;
            cookie.AccessDeniedPath = options.AccessDeniedPath;
            cookie.ExpireTimeSpan = TimeSpan.FromDays(options.CookieExpireDays);
            cookie.SlidingExpiration = true;
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.SameSite = SameSiteMode.Lax;
            cookie.Events.OnRedirectToLogin = ctx => ApiAwareRedirect(ctx.HttpContext, ctx.RedirectUri, StatusCodes.Status401Unauthorized);
            cookie.Events.OnRedirectToAccessDenied = ctx => ApiAwareRedirect(ctx.HttpContext, ctx.RedirectUri, StatusCodes.Status403Forbidden);
        });

        var jwtEnabled = !string.IsNullOrWhiteSpace(configuration[$"{JwtOptions.SectionName}:SigningKey"]);
        if (jwtEnabled)
            services.AddNeoJwtAuthentication(configuration, setAsDefaultScheme: false);

        var authentication = services.AddAuthentication(o =>
            {
                o.DefaultScheme = SmartScheme;
                o.DefaultAuthenticateScheme = SmartScheme;
                o.DefaultChallengeScheme = SmartScheme;
                o.DefaultForbidScheme = SmartScheme;
            })
            // 표시 이름을 비워야 외부 로그인 목록(GetExternalAuthenticationSchemesAsync)에 나오지 않는다.
            .AddPolicyScheme(SmartScheme, displayName: null, policy =>
                policy.ForwardDefaultSelector = ctx =>
                    jwtEnabled && (ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                                   // WebSocket(SignalR 허브): 허용된 경로에서만 ?access_token= 으로 JWT 를 받는다 (Neo.Realtime)
                                   || ctx.RequestServices.GetService<JwtQueryTokenPaths>()?.GetToken(ctx.Request) is not null)
                        ? JwtBearerDefaults.AuthenticationScheme
                        : IdentityConstants.ApplicationScheme);

        AddExternalProviders(authentication, configuration.GetSection(ExternalSectionName));

        services.AddHttpContextAccessor();
        services.TryAddScoped<AccountLinkBuilder>();
        services.TryAddSingleton<IAccountEmailTemplates, DefaultAccountEmailTemplates>();
        services.TryAddSingleton<LoggingNotificationSender>();
        services.TryAddSingleton<IEmailSender>(sp => sp.GetRequiredService<LoggingNotificationSender>());
        services.TryAddSingleton(sp => PasswordHashGate.From(sp.GetRequiredService<NeoIdentityOptions>()));
        services.TryAddScoped<AccountMembers<TUser>>();
        services.TryAddScoped<AccountMailer<TUser>>();
        services.TryAddScoped<UserCreatedNotifier>();
        services.TryAddScoped<AccountTokenService<TUser>>();
        services.TryAddScoped<AccountService<TUser>>();
        services.TryAddScoped<IAccountService>(sp => sp.GetRequiredService<AccountService<TUser>>());
        services.TryAddScoped<IAccountTokenService>(sp => sp.GetRequiredService<AccountTokenService<TUser>>());
        services.TryAddScoped<IAccountAppLoginService>(sp => sp.GetRequiredService<AccountService<TUser>>());

        // 게스트(이메일 없는 계정)를 저장할 수 있게 기본 사용자 검증을 바꾼다 — 그 밖의 규칙은 같다
        services.Replace(ServiceDescriptor.Scoped<IUserValidator<TUser>, NeoUserValidator<TUser>>());

        // 네이티브 ID 토큰(Apple · Google): ClientIds 가 있는 제공자만 켜진다
        var external = configuration.GetSection(ExternalSectionName);
        var idTokenProviders = new[] { ExternalTokenProviders.Apple, ExternalTokenProviders.Google }
            .ToDictionary(p => p, p => external.GetSection(p).Get<ExternalIdTokenProviderOptions>() ?? new ExternalIdTokenProviderOptions(), StringComparer.OrdinalIgnoreCase);
        services.AddHttpClient(OidcExternalIdTokenValidator.HttpClientName);
        services.TryAddSingleton<IExternalIdTokenValidator>(sp => new OidcExternalIdTokenValidator(
            idTokenProviders, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<OidcExternalIdTokenValidator>>()));
        services.TryAddScoped<IRefreshTokenStore, EfRefreshTokenStore<TContext>>();

        // 회원 제재: 켜면 로그인 · 토큰 갱신(IssueAsync)과 모든 인증 요청(IUserAccessGuard)에서 확인한다
        if (options.Sanctions.Enabled)
        {
            services.AddMemoryCache();
            services.TryAddSingleton(new CacheOptions());
            services.TryAddSingleton<ICacheService, MemoryCacheService>();   // AddNeoRedis 가 Redis 로 바꾼다
            services.TryAddSingleton<IRealtimeConnectionManager, NullRealtimeConnectionManager>();   // AddNeoRealtime<THub> 가 SignalR 로 바꾼다
            services.TryAddScoped<ISanctionStore, EfSanctionStore<TContext>>();
            services.TryAddScoped<ISanctionService, SanctionService<TUser>>();
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IUserAccessGuard, SanctionAccessGuard>());
        }

        return services;
    }

    /// <summary>
    /// 설정된 소셜 로그인 제공자를 등록한다. 각 개발자 콘솔에 등록할 리디렉션 URI:
    /// Google: /signin-google, 카카오: /signin-kakaotalk, 네이버: /signin-naver
    /// </summary>
    private static void AddExternalProviders(AuthenticationBuilder authentication, IConfigurationSection external)
    {
        if (TryGetClient(external, "Google", out var google))
        {
            authentication.AddGoogle(o =>
            {
                (o.ClientId, o.ClientSecret) = google;
                Configure(o, external.GetSection("Google"));
                o.ClaimActions.MapJsonKey("urn:google:picture", "picture");
            });
        }

        if (TryGetClient(external, "KakaoTalk", out var kakao))
        {
            authentication.AddKakaoTalk(KakaoTalkAuthenticationDefaults.AuthenticationScheme, "카카오", o =>
            {
                // 동의 항목은 카카오 개발자 콘솔에 켠 것을 그대로 묻는다. 콘솔에 없는 항목(이메일은 비즈 앱만)을 요청하면 로그인이 거절된다 (KOE205).
                (o.ClientId, o.ClientSecret) = kakao;
                Configure(o, external.GetSection("KakaoTalk"));
            });
        }

        if (TryGetClient(external, "Naver", out var naver))
        {
            authentication.AddNaver(NaverAuthenticationDefaults.AuthenticationScheme, "네이버", o =>
            {
                (o.ClientId, o.ClientSecret) = naver;
                Configure(o, external.GetSection("Naver"));
            });
        }
    }

    /// <summary>제공자 공통 설정: 추가로 요청할 항목(Scopes), 이용자가 취소했거나 제공자가 거절했을 때 시작한 화면으로 돌아가기.</summary>
    private static void Configure(OAuthOptions options, IConfigurationSection section)
    {
        foreach (var scope in section.GetSection("Scopes").Get<string[]>() ?? []) options.Scope.Add(scope);

        options.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            // 빈 scope 는 보내지 않는다 — 제공자가 콘솔 설정대로 묻게
            context.Response.Redirect(context.RedirectUri.Replace("&scope=&", "&", StringComparison.Ordinal));
            return Task.CompletedTask;
        };
        options.Events.OnAccessDenied = context =>
        {
            context.Response.Redirect(RemoteError(context.HttpContext, context.ReturnUrl));
            context.HandleResponse();
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(IdentityExtensions).FullName!)
                .LogWarning(context.Failure, "소셜 로그인 실패: {Provider}", context.Scheme.Name);
            context.Response.Redirect(RemoteError(context.HttpContext, context.Properties?.RedirectUri));
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }

    /// <summary>콜백 엔드포인트에 실패를 알린다. 시작한 곳을 모르면(위조됐거나 오래된 요청) 로그인 화면으로.</summary>
    private static string RemoteError(HttpContext http, string? callback)
        => string.IsNullOrEmpty(callback)
            ? WithError(http.RequestServices.GetRequiredService<NeoIdentityOptions>().LoginPath, NeoText.Get("account.external_cancelled"))
            : QueryHelpers.AddQueryString(callback, "remoteError", "failed");

    private static bool TryGetClient(IConfigurationSection external, string provider, out (string ClientId, string ClientSecret) client)
    {
        var section = external.GetSection(provider);
        client = (section["ClientId"] ?? string.Empty, section["ClientSecret"] ?? string.Empty);
        return !string.IsNullOrWhiteSpace(client.ClientId);
    }

    /// <summary>
    /// 회원 엔드포인트를 등록한다.
    /// <list type="bullet">
    /// <item>API(JSON): register, token, me, confirm-email, resend-confirmation, forgot-password, reset-password, change-password</item>
    /// <item>화면(폼/리디렉션): logout, external-login (React 등은 GET external-login/{provider}), external-callback, link-external(+callback), unlink-external</item>
    /// </list>
    /// </summary>
    public static IEndpointRouteBuilder MapNeoAccountEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup(string.Empty).WithTags("Account");

        // ── API ────────────────────────────────────────────
        api.MapPost(AccountRoutes.Register, async (RegisterRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.RegisterAsync(request, ct), http))
            .WithName("Register").Produces<UserDto>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost(AccountRoutes.Token, async (LoginRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.IssueTokenAsync(request, ct), http))
            .WithName("IssueToken").Produces<TokenResponse>().ProducesProblem(StatusCodes.Status401Unauthorized);

        // 리프레시 토큰 (앱·게임 클라이언트): 회전 갱신 · 이 기기 로그아웃. 인증 헤더 없이 리프레시 토큰 자체로 호출한다.
        api.MapPost(AccountRoutes.TokenRefresh, async (RefreshTokenRequest request, IAccountTokenService tokens, HttpContext http, CancellationToken ct)
            => NeoResults.From(await tokens.RefreshTokenAsync(request, ct), http))
            .WithName("RefreshToken").Produces<TokenResponse>().ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapPost(AccountRoutes.TokenRevoke, async (RefreshTokenRequest request, IAccountTokenService tokens, HttpContext http, CancellationToken ct)
            => NeoResults.From(await tokens.RevokeTokenAsync(request, ct), http))
            .WithName("RevokeToken").Produces(StatusCodes.Status204NoContent);

        // 앱·게임 로그인: 게스트(기기) · 네이티브 ID 토큰(Apple · Google). 인증 없이 계정을 만들 수 있어 레이트 리밋 정책을 붙일 수 있다.
        var appLogin = endpoints.MapGroup(string.Empty).WithTags("Account");
        if (endpoints.ServiceProvider.GetService<NeoIdentityOptions>()?.AppLoginRateLimitPolicy is { Length: > 0 } policy)
            appLogin.RequireRateLimiting(policy);

        appLogin.MapPost(AccountRoutes.Guest, async (GuestLoginRequest request, IAccountAppLoginService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.GuestLoginAsync(request, ct), http))
            .WithName("GuestLogin").Produces<TokenResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status409Conflict);

        appLogin.MapPost(AccountRoutes.ExternalToken, async (ExternalTokenRequest request, IAccountAppLoginService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.ExternalTokenLoginAsync(request, ct), http))
            .WithName("ExternalTokenLogin").Produces<TokenResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost(AccountRoutes.GuestUpgrade, async (GuestUpgradeRequest request, ClaimsPrincipal user, IAccountAppLoginService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.UpgradeGuestAsync(id, request, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("UpgradeGuest").Produces<TokenResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost(AccountRoutes.ExternalTokenLink, async (ExternalTokenRequest request, ClaimsPrincipal user, IAccountAppLoginService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.LinkExternalTokenAsync(id, request, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("LinkExternalToken").Produces<TokenResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status409Conflict);

        // 쿠키 로그인 (같은 출처의 SPA 용 — React 등). 실패 코드가 account.two_factor_required 면 login/2fa 로 이어간다.
        // CSRF: 쿠키는 SameSite=Lax 이고, 본문이 JSON 인 POST 는 다른 사이트의 폼으로 보낼 수 없다(교차 출처면 CORS 사전 요청).
        api.MapPost(AccountRoutes.Login, async (LoginRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.SignInAsync(request, ct), http))
            .WithName("CookieLogin").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapPost(AccountRoutes.LoginTwoFactor, async (TwoFactorCodeRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.TwoFactorSignInAsync(request, ct), http))
            .WithName("CookieLoginTwoFactor").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapPost(AccountRoutes.LoginRecovery, async (TwoFactorCodeRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.RecoveryCodeSignInAsync(request.Code, ct), http))
            .WithName("CookieLoginRecovery").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapPost(AccountRoutes.SignOut, async (IAccountService accounts) =>
        {
            await accounts.SignOutAsync();
            return Results.NoContent();
        }).WithName("CookieLogout").Produces(StatusCodes.Status204NoContent).SkipUserAccessGuard();

        api.MapGet(AccountRoutes.Me, async (ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.GetUserAsync(id, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("GetMe").Produces<UserDto>().ProducesProblem(StatusCodes.Status401Unauthorized);

        api.MapPut(AccountRoutes.DisplayName, async (ChangeDisplayNameRequest request, ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.ChangeDisplayNameAsync(id, request, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("ChangeDisplayName").Produces<UserDto>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost(AccountRoutes.ConfirmEmail, async (ConfirmEmailRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.ConfirmEmailAsync(request, ct), http))
            .WithName("ConfirmEmail").Produces(StatusCodes.Status204NoContent).ProducesValidationProblem();

        api.MapPost(AccountRoutes.ResendConfirmation, async (EmailRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.ResendConfirmationAsync(request, ct), http))
            .WithName("ResendConfirmation").Produces(StatusCodes.Status204NoContent);

        api.MapPost(AccountRoutes.ForgotPassword, async (EmailRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.ForgotPasswordAsync(request, ct), http))
            .WithName("ForgotPassword").Produces(StatusCodes.Status204NoContent);

        api.MapPost(AccountRoutes.ResetPassword, async (ResetPasswordRequest request, IAccountService accounts, HttpContext http, CancellationToken ct)
            => NeoResults.From(await accounts.ResetPasswordAsync(request, ct), http))
            .WithName("ResetPassword").Produces(StatusCodes.Status204NoContent).ProducesValidationProblem();

        api.MapPost(AccountRoutes.ChangePassword, async (ChangePasswordRequest request, ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct) =>
        {
            var id = UserId(user);
            if (id is null) return Results.Unauthorized();
            var viaCookie = user.Identity?.AuthenticationType == IdentityConstants.ApplicationScheme;
            return NeoResults.From(await accounts.ChangePasswordAsync(id, request, refreshCookie: viaCookie, ct), http);
        }).RequireAuthorization()
            .WithName("ChangePassword").Produces(StatusCodes.Status204NoContent).ProducesValidationProblem();

        api.MapGet(AccountRoutes.ExternalProviders, async (IAccountService accounts) => Results.Ok(await accounts.GetExternalProvidersAsync()))
            .WithName("GetExternalProviders").Produces<IReadOnlyList<ExternalProviderDto>>();

        // ── 연결된 로그인 수단 ──────────────────────────────
        api.MapGet(AccountRoutes.Logins, async (ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.GetLoginsAsync(id, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("GetAccountLogins").Produces<AccountLoginsDto>();

        api.MapDelete(AccountRoutes.Logins + "/{provider}", async (string provider, ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.UnlinkExternalLoginAsync(id, provider, ViaCookie(user), ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("UnlinkAccountLogin").Produces(StatusCodes.Status204NoContent).ProducesValidationProblem();

        // 연결 시작: 브라우저를 보낼 주소를 돌려준다. 이 응답이 심는 상관 쿠키가 있어야 왕복을 마칠 수 있으므로,
        // 다른 사람이 만든 주소를 눌러 그 사람 계정에 내 소셜 계정이 연결되는 일이 없다.
        api.MapPost(AccountRoutes.ExternalLoginLink, async (string provider, ExternalLinkRequest request, ClaimsPrincipal user, IAccountService accounts, NeoIdentityOptions options, HttpContext http) =>
        {
            if (UserId(user) is not { } id) return Results.Unauthorized();
            if (!await IsProviderAsync(accounts, provider)) return Results.BadRequest();

            string callback;
            if (ViaCookie(user)) callback = $"/{AccountRoutes.LinkExternalCallback}?returnUrl={Uri.EscapeDataString(Local(request.ReturnUrl))}";
            else if (IsAllowedMobileRedirect(options, request.ReturnUrl)) callback = MobileCallback(request.ReturnUrl!, request.State);
            else return Results.BadRequest();

            await http.ChallengeAsync(provider, accounts.CreateExternalLoginProperties(provider, callback, id));
            var url = http.Response.Headers.Location.ToString();
            http.Response.Headers.Location = default;
            http.Response.StatusCode = StatusCodes.Status200OK;
            return Results.Ok(new ExternalLinkDto(url));
        }).RequireAuthorization()
            .WithName("LinkExternalLogin").Produces<ExternalLinkDto>().Produces(StatusCodes.Status400BadRequest);

        // ── 2단계 인증 (앱/API 에서 관리) ──────────────────────
        api.MapGet(AccountRoutes.TwoFactor, async (ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.GetTwoFactorStatusAsync(id, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("GetTwoFactorStatus").Produces<TwoFactorStatusDto>();

        api.MapPost(AccountRoutes.TwoFactorSetup, async (ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.GetAuthenticatorSetupAsync(id, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("SetupTwoFactor").Produces<TwoFactorSetupDto>();

        api.MapPost(AccountRoutes.TwoFactorEnable, async (TwoFactorCodeRequest request, ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.EnableTwoFactorAsync(id, request.Code, ViaCookie(user), ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("EnableTwoFactor").Produces<RecoveryCodesDto>().ProducesValidationProblem();

        api.MapPost(AccountRoutes.TwoFactorDisable, async (ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.DisableTwoFactorAsync(id, ViaCookie(user), ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("DisableTwoFactor").Produces(StatusCodes.Status204NoContent);

        api.MapPost(AccountRoutes.TwoFactorRecoveryCodes, async (ClaimsPrincipal user, IAccountService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.RegenerateRecoveryCodesAsync(id, ct), http) : Results.Unauthorized())
            .RequireAuthorization()
            .WithName("RegenerateRecoveryCodes").Produces<RecoveryCodesDto>();

        // ── 앱 소셜 로그인 (시스템 브라우저 ↔ 앱 주소) ────────────
        // link=true: 앱에서 이미 로그인한 계정(게스트 등)에 연결하려고 연다 — 계정을 만들지 않고 토큰 대신 link_ticket 을 돌려준다
        endpoints.MapGet("account/mobile-login/{provider}", async (string provider, string redirectUri, string? state, bool? link, IAccountService accounts, NeoIdentityOptions options) =>
        {
            if (!IsAllowedMobileRedirect(options, redirectUri) || !await IsProviderAsync(accounts, provider)) return Results.BadRequest();
            return Results.Challenge(accounts.CreateExternalLoginProperties(provider, MobileCallback(redirectUri, state) + (link == true ? "&link=true" : string.Empty)), new[] { provider });
        }).ExcludeFromDescription();

        endpoints.MapGet(AccountRoutes.MobileCallback, async (string redirectUri, string? state, bool? link, string? remoteError, IAccountService accounts, IAccountAppLoginService appLogins, NeoIdentityOptions options) =>
        {
            if (!IsAllowedMobileRedirect(options, redirectUri)) return Results.BadRequest(NeoText.Get("account.mobile_redirect_invalid"));
            if (!string.IsNullOrEmpty(remoteError)) return Results.Redirect(FragmentError(redirectUri, "account.external_cancelled", NeoText.Get("account.external_cancelled"), state));

            if (link == true)
            {
                var ticket = await appLogins.CreateExternalLinkTicketAsync();
                return Results.Redirect(ticket.IsFailure
                    ? FragmentError(redirectUri, ticket.Error.Code, ticket.Error.Message, state)
                    : $"{redirectUri}#link_ticket={Uri.EscapeDataString(ticket.Value)}" + (string.IsNullOrEmpty(state) ? string.Empty : $"&state={Uri.EscapeDataString(state)}"));
            }

            var result = await accounts.IssueTokenForExternalLoginAsync();
            if (result.IsFailure) return Results.Redirect(FragmentError(redirectUri, result.Error.Code, result.Error.Message, state));

            // 토큰은 URL 조각(#)으로 넘긴다 — 서버 로그·Referer 에 남지 않는다.
            var t = result.Value;
            var fragment = string.Join('&',
                "access_token=" + Uri.EscapeDataString(t.AccessToken),
                "expires_at=" + new DateTimeOffset(DateTime.SpecifyKind(t.ExpiresAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                "user_id=" + Uri.EscapeDataString(t.User.Id),
                "email=" + Uri.EscapeDataString(t.User.Email),
                "name=" + Uri.EscapeDataString(t.User.DisplayName ?? t.User.Email));
            if (t.RefreshToken is not null) fragment += "&refresh_token=" + Uri.EscapeDataString(t.RefreshToken);
            if (t.RefreshExpiresAtUtc is { } refreshExpires)
                fragment += "&refresh_expires_at=" + new DateTimeOffset(DateTime.SpecifyKind(refreshExpires, DateTimeKind.Utc)).ToUnixTimeSeconds();
            if (!string.IsNullOrEmpty(state)) fragment += "&state=" + Uri.EscapeDataString(state);
            return Results.Redirect($"{redirectUri}#{fragment}");
        }).ExcludeFromDescription();

        endpoints.MapPost(AccountRoutes.ExternalLinkTicket, async (ExternalLinkTicketRequest request, ClaimsPrincipal user, IAccountAppLoginService accounts, HttpContext http, CancellationToken ct)
            => UserId(user) is { } id ? NeoResults.From(await accounts.LinkExternalTicketAsync(id, request, ct), http) : Results.Unauthorized())
            .RequireAuthorization().ExcludeFromDescription();

        // ── 화면용 (폼 POST 는 안티포저리 토큰 검증) ──────────────
        // API 계약(OpenAPI)에는 넣지 않는다 — 브라우저 폼·리디렉션용이라 TS 클라이언트 생성 대상이 아니다.
        var pages = endpoints.MapGroup(string.Empty).ExcludeFromDescription();
        pages.MapPost(AccountRoutes.Logout, async (IAccountService accounts, [FromForm] string? returnUrl) =>
        {
            await accounts.SignOutAsync();
            return Results.LocalRedirect(Local(returnUrl));
        }).SkipUserAccessGuard();

        pages.MapPost(AccountRoutes.ExternalLogin, async ([FromForm] string provider, [FromForm] string? returnUrl, IAccountService accounts) =>
        {
            if (!await IsProviderAsync(accounts, provider)) return Results.BadRequest();
            var callback = $"/{AccountRoutes.ExternalCallback}?returnUrl={Uri.EscapeDataString(Local(returnUrl))}";
            return Results.Challenge(accounts.CreateExternalLoginProperties(provider, callback), new[] { provider });
        });

        // 서버 화면이 아닌 곳(React 등)에서 시작 — 안티포저리 토큰을 얻을 수 없어 GET 이다. 로그인만 하고 연결은 하지 않으므로
        // 다른 사이트가 이 주소를 열게 해도 이용자가 자기 소셜 계정으로 로그인될 뿐이다.
        pages.MapGet(AccountRoutes.ExternalLogin + "/{provider}", async (string provider, string? returnUrl, string? errorUrl, bool? rememberMe, IAccountService accounts) =>
        {
            if (!await IsProviderAsync(accounts, provider)) return Results.BadRequest();
            var callback = $"/{AccountRoutes.ExternalCallback}?returnUrl={Uri.EscapeDataString(Local(returnUrl))}&errorUrl={Uri.EscapeDataString(Local(errorUrl))}&rememberMe={(rememberMe == true ? "true" : "false")}";
            return Results.Challenge(accounts.CreateExternalLoginProperties(provider, callback), new[] { provider });
        });

        pages.MapGet(AccountRoutes.ExternalCallback, async (string? returnUrl, string? errorUrl, bool? rememberMe, string? remoteError, IAccountService accounts, NeoIdentityOptions options) =>
        {
            if (!string.IsNullOrEmpty(remoteError))
            {
                var cancelled = NeoText.Get("account.external_cancelled");
                return Results.Redirect(errorUrl is null ? WithError(options.LoginPath, cancelled) : FragmentError(Local(errorUrl), "account.external_cancelled", cancelled));
            }

            var result = await accounts.SignInWithExternalLoginAsync(rememberMe == true);
            if (result.IsSuccess) return Results.LocalRedirect(Local(returnUrl));

            // 2단계 인증도 오류 코드(account.two_factor_required)로 알린다 — 화면이 코드를 받아 login/2fa 로 이어간다.
            if (errorUrl is not null) return Results.Redirect(FragmentError(Local(errorUrl), result.Error.Code, result.Error.Message));

            // 2단계 인증 계정: Identity 가 2단계 대기 쿠키를 만들었으므로 코드 입력 화면으로 보낸다.
            return result.Error.Code == AccountErrors.TwoFactorRequiredCode
                ? Results.LocalRedirect($"{options.TwoFactorPath}?returnUrl={Uri.EscapeDataString(Local(returnUrl))}")
                : Results.Redirect(WithError(options.LoginPath, result.Error.Message));
        });

        pages.MapPost(AccountRoutes.LinkExternal, async ([FromForm] string provider, ClaimsPrincipal user, IAccountService accounts) =>
        {
            if (UserId(user) is not { } id || !await IsProviderAsync(accounts, provider)) return Results.BadRequest();
            return Results.Challenge(accounts.CreateExternalLoginProperties(provider, "/" + AccountRoutes.LinkExternalCallback, id), new[] { provider });
        }).RequireAuthorization();

        pages.MapGet(AccountRoutes.LinkExternalCallback, async (string? returnUrl, string? remoteError, ClaimsPrincipal user, IAccountService accounts, NeoIdentityOptions options) =>
        {
            var result = !string.IsNullOrEmpty(remoteError) ? Neo.Core.Results.Result.Failure(new Neo.Core.Results.Error("account.external_cancelled", NeoText.Get("account.external_cancelled"), Neo.Core.Results.ErrorType.Unauthorized))
                : UserId(user) is { } id ? await accounts.LinkExternalLoginAsync(id)
                : Neo.Core.Results.Result.Failure(Neo.Core.Results.Error.Unauthorized());
            if (returnUrl is not null)
                return Results.Redirect(result.IsSuccess ? Local(returnUrl) : FragmentError(Local(returnUrl), result.Error.Code, result.Error.Message));
            return Results.Redirect(result.IsSuccess ? WithMessage(options.ManagePath, NeoText.Get("account.login_linked")) : WithError(options.ManagePath, result.Error.Message));
        }).RequireAuthorization();

        pages.MapPost(AccountRoutes.UnlinkExternal, async ([FromForm] string provider, ClaimsPrincipal user, IAccountService accounts, NeoIdentityOptions options) =>
        {
            var result = UserId(user) is { } id ? await accounts.UnlinkExternalLoginAsync(id, provider) : Neo.Core.Results.Result.Failure(Neo.Core.Results.Error.Unauthorized());
            return Results.Redirect(result.IsSuccess ? WithMessage(options.ManagePath, NeoText.Get("account.login_unlinked")) : WithError(options.ManagePath, result.Error.Message));
        }).RequireAuthorization();

        return endpoints;
    }

    /// <summary>
    /// 관리자용 제재 API (Neo:Identity:Sanctions:Enabled 와 AdminRole 역할 필요):
    /// GET · POST <see cref="SanctionRoutes.UserSanctions"/> (기록 · 적용), POST <see cref="SanctionRoutes.Lift"/> (해제).
    /// </summary>
    public static IEndpointRouteBuilder MapNeoSanctionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var options = endpoints.ServiceProvider.GetRequiredService<NeoIdentityOptions>();
        if (!options.Sanctions.Enabled)
            throw new InvalidOperationException("MapNeoSanctionEndpoints 를 쓰려면 Neo:Identity:Sanctions:Enabled 를 true 로 설정하세요.");

        var admin = endpoints.MapGroup(string.Empty).WithTags("Sanctions").RequireAuthorization(p => p.RequireRole(options.Sanctions.AdminRole));

        admin.MapGet(SanctionRoutes.UserSanctions, async (string userId, ISanctionService sanctions, CancellationToken ct)
            => Results.Ok(await sanctions.ListAsync(userId, ct)))
            .WithName("ListSanctions").Produces<IReadOnlyList<SanctionDto>>();

        admin.MapPost(SanctionRoutes.UserSanctions, async (string userId, ApplySanctionRequest request, ClaimsPrincipal user, ISanctionService sanctions, HttpContext http, CancellationToken ct)
            => NeoResults.From(await sanctions.ApplyAsync(userId, request, UserId(user), ct), http))
            .WithName("ApplySanction").Produces<SanctionDto>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);

        admin.MapPost(SanctionRoutes.Lift, async (Guid sanctionId, LiftSanctionRequest request, ClaimsPrincipal user, ISanctionService sanctions, HttpContext http, CancellationToken ct)
            => NeoResults.From(await sanctions.LiftAsync(sanctionId, request, UserId(user), ct), http))
            .WithName("LiftSanction").Produces<SanctionDto>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    /// <summary>역할이 없으면 만든다 (시작 시 시드용).</summary>
    public static async Task EnsureRolesAsync(this IServiceProvider services, params string[] roles)
    {
        await using var scope = services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in roles)
        {
            if (!await manager.RoleExistsAsync(role))
                await manager.CreateAsync(new IdentityRole(role));
        }
    }

    private static async Task<bool> IsProviderAsync(IAccountService accounts, string provider)
        => (await accounts.GetExternalProvidersAsync()).Any(p => p.Name == provider);

    private static string? UserId(ClaimsPrincipal user)
        => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");

    private static bool ViaCookie(ClaimsPrincipal user) => user.Identity?.AuthenticationType == IdentityConstants.ApplicationScheme;

    /// <summary>토큰을 보낼 앱 주소는 설정의 허용 목록과 정확히 일치해야 한다 (임의 주소로 토큰 유출 방지).</summary>
    private static bool IsAllowedMobileRedirect(NeoIdentityOptions options, string? redirectUri)
        => !string.IsNullOrWhiteSpace(redirectUri) && options.MobileRedirectUris.Contains(redirectUri, StringComparer.Ordinal);

    private static string MobileCallback(string redirectUri, string? state)
        => $"/{AccountRoutes.MobileCallback}?redirectUri={Uri.EscapeDataString(redirectUri)}" + (string.IsNullOrEmpty(state) ? string.Empty : $"&state={Uri.EscapeDataString(state)}");

    private static string FragmentError(string url, string code, string message, string? state = null)
        => $"{url}#error={Uri.EscapeDataString(code)}&error_description={Uri.EscapeDataString(message)}" + (string.IsNullOrEmpty(state) ? string.Empty : $"&state={Uri.EscapeDataString(state)}");

    private static string WithError(string path, string message) => $"{path}?error={Uri.EscapeDataString(message)}";

    private static string WithMessage(string path, string message) => $"{path}?message={Uri.EscapeDataString(message)}";

    private static Task ApiAwareRedirect(HttpContext context, string redirectUri, int apiStatus)
    {
        var options = context.RequestServices.GetService<NeoWebOptions>();
        var apiPrefix = options?.ApiPathPrefix ?? "/api";
        // API 와 실시간 허브(MapNeoHub 가 등록한 경로)는 로그인 화면으로 보내지 않고 상태 코드만
        if (context.Request.Path.StartsWithSegments(apiPrefix, StringComparison.OrdinalIgnoreCase)
            || context.RequestServices.GetService<JwtQueryTokenPaths>()?.Matches(context.Request.Path) == true)
        {
            context.Response.StatusCode = apiStatus;
            return Task.CompletedTask;
        }

        context.Response.Redirect(redirectUri);
        return Task.CompletedTask;
    }

    /// <summary>오픈 리다이렉트 방지: 같은 사이트의 상대 경로만 허용한다.</summary>
    public static string Local(string? url)
        => !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
            ? url
            : "/";
}
