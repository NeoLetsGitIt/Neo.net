using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Neo.Core.Abstractions;

namespace Neo.Web.Security;

/// <summary>appsettings 의 "Neo:Jwt" 섹션.</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Neo:Jwt";

    public string Issuer { get; set; } = "neo";

    public string Audience { get; set; } = "neo";

    /// <summary>HMAC-SHA256 서명 키 (32자 이상). 운영에서는 비밀 저장소에서 주입할 것.</summary>
    public string SigningKey { get; set; } = string.Empty;

    public int ExpiresMinutes { get; set; } = 60;

    /// <summary>
    /// 리프레시 토큰 유효 기간 (일). 토큰 발급(api/account/token) 때 함께 발급하고 token/refresh 로 회전한다.
    /// 0 이하면 리프레시 토큰을 발급하지 않는다 (Neo.Identity).
    /// </summary>
    public int RefreshTokenDays { get; set; } = 30;

    /// <summary>
    /// 회전된 리프레시 토큰을 이 시간(초) 안에 다시 받으면 탈취로 보지 않고 갱신해 준다 — 응답을 받기 전에 연결이 끊긴 클라이언트의 재시도.
    /// 단, 그 사이 후속 토큰이 아직 쓰이지 않았을 때만. 0 이면 끈다 (회전된 토큰이 다시 오면 바로 같은 로그인의 토큰을 모두 폐기).
    /// </summary>
    public int RefreshReuseGraceSeconds { get; set; } = 30;
}

/// <summary>
/// 쿼리 문자열 <c>access_token</c> 으로 JWT 를 받아도 되는 경로 (WebSocket 은 헤더를 붙일 수 없다 — SignalR 허브 등).
/// Neo.Realtime 의 MapNeoHub 가 경로를 더하고, JWT 인증(OnMessageReceived)과 Neo.Identity 의 스킴 선택이 이 목록을 본다.
/// 목록에 없는 경로의 쿼리 토큰은 무시한다 (토큰이 주소·로그에 남는 일을 허브로만 좁힌다).
/// </summary>
public sealed class JwtQueryTokenPaths
{
    public const string QueryName = "access_token";

    private readonly List<string> _paths = new();
    private readonly object _gate = new();

    public void Add(string path)
    {
        var normalized = "/" + path.Trim().Trim('/');
        lock (_gate)
        {
            if (!_paths.Contains(normalized, StringComparer.OrdinalIgnoreCase)) _paths.Add(normalized);
        }
    }

    public bool Matches(Microsoft.AspNetCore.Http.PathString path)
    {
        lock (_gate)
        {
            return _paths.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>요청이 허용 경로이고 쿼리에 토큰이 있으면 그 토큰.</summary>
    public string? GetToken(Microsoft.AspNetCore.Http.HttpRequest request)
    {
        var token = request.Query[QueryName].ToString();
        return !string.IsNullOrEmpty(token) && Matches(request.Path) ? token : null;
    }
}

public sealed record AccessToken(string Token, DateTime ExpiresAtUtc);

public interface IJwtTokenService
{
    AccessToken CreateToken(string userId, string? userName = null, IEnumerable<string>? roles = null, IEnumerable<Claim>? extraClaims = null);
}

public sealed class JwtTokenService : IJwtTokenService
{
    private readonly JwtOptions _options;
    private readonly IClock _clock;
    private readonly JsonWebTokenHandler _handler = new();

    public JwtTokenService(JwtOptions options, IClock clock)
    {
        _options = options;
        _clock = clock;
    }

    public AccessToken CreateToken(string userId, string? userName = null, IEnumerable<string>? roles = null, IEnumerable<Claim>? extraClaims = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId),
            new(ClaimTypes.NameIdentifier, userId),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };
        if (userName is not null) claims.Add(new Claim(ClaimTypes.Name, userName));
        if (roles is not null) claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        if (extraClaims is not null) claims.AddRange(extraClaims);

        var now = _clock.UtcNow;
        var expires = now.AddMinutes(_options.ExpiresMinutes);
        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now,
            IssuedAt = now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(JwtKeys.Create(_options.SigningKey), SecurityAlgorithms.HmacSha256),
        });

        return new AccessToken(token, expires);
    }
}

internal static class JwtKeys
{
    public static SymmetricSecurityKey Create(string signingKey)
    {
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Neo:Jwt:SigningKey 는 32바이트 이상이어야 합니다.");
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
    }
}

public static class JwtServiceCollectionExtensions
{
    /// <summary>JWT Bearer 인증과 토큰 발급 서비스를 등록한다 (API / 모바일 앱 인증용).</summary>
    /// <param name="setAsDefaultScheme">
    /// true: JWT 를 기본 인증 방식으로 (API 전용 서비스).
    /// false: 스킴만 추가 (쿠키 인증과 함께 쓰는 경우 — AddNeoIdentity 가 요청별로 선택한다).
    /// </param>
    public static IServiceCollection AddNeoJwtAuthentication(this IServiceCollection services, IConfiguration configuration, bool setAsDefaultScheme = true)
    {
        var options = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
        var key = JwtKeys.Create(options.SigningKey);

        services.AddSingleton(options);
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.TryAddSingleton<JwtQueryTokenPaths>();

        var authentication = setAsDefaultScheme
            ? services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            : services.AddAuthentication();

        authentication
            .AddJwtBearer(jwt =>
            {
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = options.Issuer,
                    ValidateAudience = true,
                    ValidAudience = options.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = key,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = ClaimTypes.Name,
                    RoleClaimType = ClaimTypes.Role,
                };

                // WebSocket(SignalR 허브)은 Authorization 헤더를 못 붙이므로 허용된 경로에서만 ?access_token= 을 받는다.
                jwt.Events = new JwtBearerEvents
                {
                    OnMessageReceived = ctx =>
                    {
                        if (string.IsNullOrEmpty(ctx.Token)
                            && ctx.HttpContext.RequestServices.GetService<JwtQueryTokenPaths>()?.GetToken(ctx.Request) is { } queryToken)
                        {
                            ctx.Token = queryToken;
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        return services;
    }
}
