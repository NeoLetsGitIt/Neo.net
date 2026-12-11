using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Neo.Identity.Contracts;

namespace Neo.Identity.TestHost;

/// <summary>가짜 Apple · Google: OIDC 메타데이터와 JWKS 를 돌려주고, 테스트 키로 ID 토큰을 만든다.</summary>
public sealed class FakeIdTokenIssuer : IDisposable
{
    public const string AppleAudience = "com.neo.game";
    public const string GoogleAudience = "neo-game.apps.googleusercontent.com";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RSA _other = RSA.Create(2048);

    public RsaSecurityKey Key => new(_rsa) { KeyId = "test-key" };

    /// <summary>JWKS 에 없는 키 (서명 검증 실패 확인).</summary>
    public RsaSecurityKey UnknownKey => new(_other) { KeyId = "unknown-key" };

    public int MetadataRequests;

    public static string Issuer(string provider) => provider == ExternalTokenProviders.Apple ? "https://appleid.apple.com" : "https://accounts.google.com";

    public string CreateToken(
        string provider, string subject, string? email = null, bool emailVerified = true, string? audience = null,
        string? nonce = null, DateTime? expires = null, RsaSecurityKey? key = null, string? name = null)
    {
        var claims = new Dictionary<string, object> { ["sub"] = subject };
        if (email is not null)
        {
            claims["email"] = email;
            // Apple 은 문자열 "true", Google 은 불리언
            claims["email_verified"] = provider == ExternalTokenProviders.Apple ? (emailVerified ? "true" : "false") : emailVerified;
        }

        if (nonce is not null) claims["nonce"] = nonce;
        if (name is not null) claims["name"] = name;
        var now = DateTime.UtcNow;
        var exp = expires ?? now.AddMinutes(10);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer(provider),
            Audience = audience ?? (provider == ExternalTokenProviders.Apple ? AppleAudience : GoogleAudience),
            IssuedAt = exp.AddMinutes(-20) < now ? exp.AddMinutes(-20) : now,
            NotBefore = exp.AddMinutes(-20) < now ? exp.AddMinutes(-20) : now,
            Expires = exp,
            Claims = claims,
            SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.RsaSha256),
        });
    }

    public HttpMessageHandler CreateHandler() => new Handler(this);

    public void Dispose()
    {
        _rsa.Dispose();
        _other.Dispose();
    }

    private sealed class Handler(FakeIdTokenIssuer issuer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            string? body = url switch
            {
                "https://appleid.apple.com/.well-known/openid-configuration" => Metadata("https://appleid.apple.com", "https://appleid.apple.com/auth/keys"),
                "https://accounts.google.com/.well-known/openid-configuration" => Metadata("https://accounts.google.com", "https://www.googleapis.com/oauth2/v3/certs"),
                "https://appleid.apple.com/auth/keys" or "https://www.googleapis.com/oauth2/v3/certs" => Jwks(),
                _ => null,
            };
            if (url.EndsWith("openid-configuration", StringComparison.Ordinal)) Interlocked.Increment(ref issuer.MetadataRequests);
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        private static string Metadata(string iss, string jwks)
            => JsonSerializer.Serialize(new Dictionary<string, object> { ["issuer"] = iss, ["jwks_uri"] = jwks, ["id_token_signing_alg_values_supported"] = new[] { "RS256" } });

        private string Jwks()
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(issuer.Key);
            return JsonSerializer.Serialize(new { keys = new[] { new { kty = jwk.Kty, kid = jwk.Kid, use = "sig", alg = "RS256", n = jwk.N, e = jwk.E } } });
        }
    }
}
