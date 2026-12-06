using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
            });

        return services;
    }
}
