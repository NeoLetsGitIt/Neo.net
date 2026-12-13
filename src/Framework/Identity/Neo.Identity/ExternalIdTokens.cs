using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity.Contracts;

namespace Neo.Identity;

/// <summary>
/// 네이티브 ID 토큰 제공자 설정: Neo:Identity:External:{Apple|Google}:ClientIds.
/// 웹 OAuth 로그인(ClientId · ClientSecret)과 별개다 — 네이티브 SDK 가 발급받는 토큰의 aud(번들 ID · 서비스 ID · OAuth 클라이언트 ID)를 모두 적는다.
/// </summary>
public sealed class ExternalIdTokenProviderOptions
{
    /// <summary>허용할 aud 목록. 비어 있으면 이 제공자의 ID 토큰 로그인은 꺼진다.</summary>
    public string[] ClientIds { get; set; } = Array.Empty<string>();

    /// <summary>OIDC 메타데이터 주소 (기본: 제공자의 공개 주소). 서명 키(JWKS)는 여기서 찾아 캐시한다.</summary>
    public string? MetadataAddress { get; set; }
}

/// <summary>검증을 통과한 ID 토큰의 사용자 정보.</summary>
public sealed record ExternalIdentity(string Provider, string Subject, string? Email, bool EmailVerified, string? Name, bool IsPrivateEmail);

/// <summary>네이티브 ID 토큰 검증 (서명 · iss · aud · 만료 · nonce). 테스트·다른 제공자를 위해 바꿀 수 있다.</summary>
public interface IExternalIdTokenValidator
{
    /// <summary>제공자가 설정돼 있는지 (ClientIds 가 있는지).</summary>
    bool IsEnabled(string provider);

    Task<Result<ExternalIdentity>> ValidateAsync(string provider, string idToken, string? nonce, CancellationToken cancellationToken = default);
}

/// <summary>
/// OIDC 메타데이터의 JWKS 로 ID 토큰을 검증한다. 메타데이터·키는 제공자별로 캐시하고(ConfigurationManager, 기본 하루),
/// 모르는 키(kid)로 서명된 토큰이 오면 한 번 새로 받아 다시 확인한다 (제공자의 키 교체).
/// HTTP 는 IHttpClientFactory 의 "Neo.IdToken" 클라이언트로 보낸다 — 프록시 설정·테스트 대체가 그 이름으로 된다.
/// </summary>
public sealed class OidcExternalIdTokenValidator : IExternalIdTokenValidator
{
    public const string HttpClientName = "Neo.IdToken";

    private static readonly Dictionary<string, (string Metadata, string[] Issuers)> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        [ExternalTokenProviders.Apple] = ("https://appleid.apple.com/.well-known/openid-configuration", new[] { "https://appleid.apple.com" }),
        [ExternalTokenProviders.Google] = ("https://accounts.google.com/.well-known/openid-configuration", new[] { "https://accounts.google.com", "accounts.google.com" }),
    };

    private readonly IReadOnlyDictionary<string, ExternalIdTokenProviderOptions> _providers;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<OidcExternalIdTokenValidator> _logger;
    private readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> _configurations = new(StringComparer.OrdinalIgnoreCase);
    private readonly JsonWebTokenHandler _handler = new();

    public OidcExternalIdTokenValidator(IReadOnlyDictionary<string, ExternalIdTokenProviderOptions> providers, IHttpClientFactory http, ILogger<OidcExternalIdTokenValidator> logger)
    {
        _providers = providers;
        _http = http;
        _logger = logger;
    }

    /// <summary>"apple" · "GOOGLE" → 정식 이름. 모르는 제공자면 null.</summary>
    public static string? Normalize(string? provider)
        => provider is not null && Defaults.ContainsKey(provider.Trim())
            ? Defaults.Keys.First(k => string.Equals(k, provider.Trim(), StringComparison.OrdinalIgnoreCase))
            : null;

    public bool IsEnabled(string provider)
        => Normalize(provider) is { } name && _providers.TryGetValue(name, out var options) && options.ClientIds.Length > 0;

    public async Task<Result<ExternalIdentity>> ValidateAsync(string provider, string idToken, string? nonce, CancellationToken cancellationToken = default)
    {
        var name = Normalize(provider);
        if (name is null || !_providers.TryGetValue(name, out var options) || options.ClientIds.Length == 0)
            return Result.Failure<ExternalIdentity>(ExternalTokenErrors.ProviderDisabled(provider));
        if (string.IsNullOrWhiteSpace(idToken)) return Result.Failure<ExternalIdentity>(ExternalTokenErrors.Invalid());

        var manager = _configurations.GetOrAdd(name, n => new ConfigurationManager<OpenIdConnectConfiguration>(
            options.MetadataAddress ?? Defaults[n].Metadata, new OpenIdConnectConfigurationRetriever(), new FactoryDocumentRetriever(_http)));

        TokenValidationResult result;
        try
        {
            result = await ValidateWithAsync(manager, name, options, idToken, cancellationToken).ConfigureAwait(false);
            if (result.Exception is SecurityTokenSignatureKeyNotFoundException)
            {
                manager.RequestRefresh();   // 제공자가 키를 바꿨을 수 있다
                result = await ValidateWithAsync(manager, name, options, idToken, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or IOException)
        {
            _logger.LogError(ex, "{Provider} OIDC 메타데이터를 받지 못했습니다", name);
            return Result.Failure<ExternalIdentity>(ExternalTokenErrors.Unavailable(name));
        }

        if (!result.IsValid)
        {
            _logger.LogInformation("{Provider} ID 토큰 거부: {Reason}", name, result.Exception?.GetType().Name);
            return Result.Failure<ExternalIdentity>(ExternalTokenErrors.Invalid());
        }

        var claims = result.Claims;
        string? Claim(string type) => claims.TryGetValue(type, out var value) ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null;

        if (!NonceMatches(Claim("nonce"), nonce)) return Result.Failure<ExternalIdentity>(ExternalTokenErrors.Invalid());

        var subject = Claim(JwtRegisteredClaimNames.Sub);
        if (string.IsNullOrEmpty(subject)) return Result.Failure<ExternalIdentity>(ExternalTokenErrors.Invalid());

        return Result.Success(new ExternalIdentity(
            name,
            subject,
            Claim(JwtRegisteredClaimNames.Email),
            IsTrue(Claim("email_verified")),
            Claim("name"),
            IsTrue(Claim("is_private_email"))));
    }

    private async Task<TokenValidationResult> ValidateWithAsync(
        ConfigurationManager<OpenIdConnectConfiguration> manager, string name, ExternalIdTokenProviderOptions options, string idToken, CancellationToken cancellationToken)
    {
        var configuration = await manager.GetConfigurationAsync(cancellationToken).ConfigureAwait(false);
        return await _handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuers = Defaults[name].Issuers.Append(configuration.Issuer).Where(i => !string.IsNullOrEmpty(i)).Distinct().ToArray(),
            ValidAudiences = options.ClientIds,
            IssuerSigningKeys = configuration.SigningKeys,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
        }).ConfigureAwait(false);
    }

    /// <summary>요청에 nonce 가 있으면 토큰의 nonce 가 원문 또는 원문의 SHA-256(16진수)과 같아야 한다. 요청에 없으면 토큰에도 없어야 한다.</summary>
    internal static bool NonceMatches(string? tokenNonce, string? requestNonce)
    {
        if (string.IsNullOrEmpty(requestNonce)) return string.IsNullOrEmpty(tokenNonce);
        if (string.IsNullOrEmpty(tokenNonce)) return false;
        var hashed = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(requestNonce)));
        return FixedEquals(tokenNonce, requestNonce) || FixedEquals(tokenNonce.ToLowerInvariant(), hashed);
    }

    private static bool FixedEquals(string a, string b)
        => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    // Apple 은 "true" 문자열, Google 은 불리언
    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>요청마다 IHttpClientFactory 에서 클라이언트를 받는 문서 수신기 (DNS 변경·처리기 수명 관리를 팩토리에 맡긴다).</summary>
    private sealed class FactoryDocumentRetriever(IHttpClientFactory http) : IDocumentRetriever
    {
        public async Task<string> GetDocumentAsync(string address, CancellationToken cancel)
        {
            if (!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("OIDC 메타데이터는 https 주소여야 합니다: " + address);
            using var response = await http.CreateClient(HttpClientName).GetAsync(address, cancel).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        }
    }
}

/// <summary>ID 토큰 로그인 오류 (요청 언어로).</summary>
public static class ExternalTokenErrors
{
    public const string InvalidCode = "account.external_token_invalid";

    /// <summary>서명·발급자·대상(aud)·만료·nonce 중 하나라도 맞지 않는 토큰 (401).</summary>
    public static Error Invalid() => new(InvalidCode, NeoText.Get("account.external_token_invalid"), ErrorType.Unauthorized);

    public static Error ProviderDisabled(string? provider)
        => Error.Validation(NeoText.Get("account.external_token_provider_disabled", provider ?? string.Empty),
            new Dictionary<string, string[]> { [nameof(ExternalTokenRequest.Provider)] = new[] { NeoText.Get("account.external_token_provider_disabled", provider ?? string.Empty) } });

    public static Error Unavailable(string provider)
        => Error.Failure("account.external_token_unavailable", NeoText.Get("account.external_token_unavailable", provider));
}
