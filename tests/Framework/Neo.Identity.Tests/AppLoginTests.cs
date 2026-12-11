using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Identity.Tests;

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

/// <summary>게스트 로그인 + Apple · Google ID 토큰이 켜진 TestHost.</summary>
public sealed class AppLoginFactory : WebApplicationFactory<Program>
{
    public FakeIdTokenIssuer Issuer { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:DatabaseName", "neo-applogin-" + Guid.NewGuid().ToString("N"));
        builder.UseSetting("Neo:Identity:Guest:Enabled", "true");
        builder.UseSetting("Neo:Identity:External:Apple:ClientIds:0", FakeIdTokenIssuer.AppleAudience);
        builder.UseSetting("Neo:Identity:External:Google:ClientIds:0", FakeIdTokenIssuer.GoogleAudience);
        builder.ConfigureTestServices(services =>
            services.AddHttpClient(OidcExternalIdTokenValidator.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Issuer.CreateHandler()));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) Issuer.Dispose();
    }
}

/// <summary>게스트(기기) 로그인 · 승격, 네이티브 ID 토큰 로그인 · 연결.</summary>
public class AppLoginTests : IClassFixture<AppLoginFactory>
{
    private const string Password = "Passw0rd!";
    private readonly AppLoginFactory _factory;

    public AppLoginTests(AppLoginFactory factory) => _factory = factory;

    private FakeIdTokenIssuer Issuer => _factory.Issuer;

    private static GuestLoginRequest NewDevice() => new()
    {
        DeviceId = Guid.NewGuid().ToString("N"),
        DeviceSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        DeviceName = "Pixel 9",
    };

    private static async Task<TokenResponse> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {text}");
        using var json = JsonDocument.Parse(text);
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    private HttpClient Authorized(string accessToken)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private Task<HttpResponseMessage> PostAsync<T>(string route, T body, HttpClient? client = null)
        => (client ?? _factory.CreateClient()).PostAsJsonAsync("/" + route, body);

    // ─────────────────────────────────────────────── 게스트

    [Fact]
    public async Task Guest_login_creates_an_account_once_and_signs_in_again_with_the_same_secret()
    {
        var device = NewDevice();
        var first = await OkAsync(await PostAsync(AccountRoutes.Guest, device));
        Assert.True(first.User.IsGuest);
        Assert.Equal(string.Empty, first.User.Email);
        Assert.False(string.IsNullOrEmpty(first.RefreshToken));

        var again = await OkAsync(await PostAsync(AccountRoutes.Guest, device));
        Assert.Equal(first.User.Id, again.User.Id);

        // 리프레시 · Me 도 게스트로 동작
        var refreshed = await OkAsync(await PostAsync(AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = again.RefreshToken! }));
        var me = await Authorized(refreshed.AccessToken).GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.True(me!.IsGuest);

        // 비밀값이 틀리면 401 (기기 ID 는 비밀이 아니다)
        await AssertProblemAsync(await PostAsync(AccountRoutes.Guest, new GuestLoginRequest { DeviceId = device.DeviceId, DeviceSecret = new string('x', 40) }),
            HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task Guest_input_is_validated()
    {
        var response = await PostAsync(AccountRoutes.Guest, new GuestLoginRequest { DeviceId = "short", DeviceSecret = "too-short" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("DeviceId", text);
        Assert.Contains("DeviceSecret", text);
    }

    [Fact]
    public async Task Upgrade_keeps_the_user_id_and_retires_the_guest_credentials()
    {
        var device = NewDevice();
        var guest = await OkAsync(await PostAsync(AccountRoutes.Guest, device));
        var email = $"upgraded-{Guid.NewGuid():N}@neo.test";

        var upgraded = await OkAsync(await PostAsync(AccountRoutes.GuestUpgrade, new GuestUpgradeRequest { Email = email, Password = Password, DisplayName = "용사" }, Authorized(guest.AccessToken)));
        Assert.Equal(guest.User.Id, upgraded.User.Id);   // 진행 데이터가 같은 ID 에 남는다
        Assert.False(upgraded.User.IsGuest);
        Assert.Equal(email, upgraded.User.Email);
        Assert.Equal("용사", upgraded.User.DisplayName);

        // 게스트 때의 리프레시 토큰은 폐기, 새 토큰은 동작
        await AssertProblemAsync(await PostAsync(AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = guest.RefreshToken! }), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        await OkAsync(await PostAsync(AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = upgraded.RefreshToken! }));

        // 이메일 · 비밀번호로 로그인되고, 같은 기기 ID 로 게스트를 다시 만들 수 없다
        var login = await OkAsync(await PostAsync(AccountRoutes.Token, new LoginRequest { Email = email, Password = Password }));
        Assert.Equal(guest.User.Id, login.User.Id);
        await AssertProblemAsync(await PostAsync(AccountRoutes.Guest, device), HttpStatusCode.Conflict, "account.guest_upgraded");

        // 이미 정식 계정이면 다시 승격할 수 없다
        await AssertProblemAsync(await PostAsync(AccountRoutes.GuestUpgrade, new GuestUpgradeRequest { Email = "x" + email, Password = Password }, Authorized(login.AccessToken)),
            HttpStatusCode.Conflict, "account.not_guest");
    }

    [Fact]
    public async Task Upgrade_rejects_a_taken_email_and_a_weak_password_without_changing_the_guest()
    {
        var taken = $"taken-{Guid.NewGuid():N}@neo.test";
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(AccountRoutes.Register, new RegisterRequest { Email = taken, Password = Password })).StatusCode);
        var guest = await OkAsync(await PostAsync(AccountRoutes.Guest, NewDevice()));
        var client = Authorized(guest.AccessToken);

        await AssertProblemAsync(await PostAsync(AccountRoutes.GuestUpgrade, new GuestUpgradeRequest { Email = taken, Password = Password }, client), HttpStatusCode.Conflict, "account.duplicate");

        var weak = await PostAsync(AccountRoutes.GuestUpgrade, new GuestUpgradeRequest { Email = $"weak-{Guid.NewGuid():N}@neo.test", Password = "short" }, client);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        var me = await client.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.True(me!.IsGuest);
    }

    [Fact]
    public async Task Guest_login_is_off_unless_enabled()
    {
        using var off = _factory.WithWebHostBuilder(b => b.UseSetting("Neo:Identity:Guest:Enabled", "false"));
        var response = await off.CreateClient().PostAsJsonAsync("/" + AccountRoutes.Guest, NewDevice());
        await AssertProblemAsync(response, HttpStatusCode.NotFound, "account.guest_disabled");
    }

    [Fact]
    public async Task Guests_are_exempt_from_required_email_confirmation()
    {
        using var strict = _factory.WithWebHostBuilder(b => b.UseSetting("Neo:Identity:RequireConfirmedEmail", "true"));
        var client = strict.CreateClient();
        var guest = await OkAsync(await client.PostAsJsonAsync("/" + AccountRoutes.Guest, NewDevice()));
        await OkAsync(await client.PostAsJsonAsync("/" + AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = guest.RefreshToken! }));

        // 승격하면 일반 계정과 같이 이메일 인증 전에는 토큰을 받을 수 없다
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", guest.AccessToken);
        var upgraded = await client.PostAsJsonAsync("/" + AccountRoutes.GuestUpgrade, new GuestUpgradeRequest { Email = $"strict-{Guid.NewGuid():N}@neo.test", Password = Password });
        await AssertProblemAsync(upgraded, HttpStatusCode.Forbidden, AccountErrors.EmailNotConfirmedCode);
    }

    // ─────────────────────────────────────────────── ID 토큰

    [Theory]
    [InlineData("apple")]
    [InlineData("Google")]
    public async Task Id_token_signs_up_once_then_signs_in(string provider)
    {
        var canonical = provider.Equals("apple", StringComparison.OrdinalIgnoreCase) ? ExternalTokenProviders.Apple : ExternalTokenProviders.Google;
        var subject = Guid.NewGuid().ToString("N");
        var email = $"{canonical.ToLowerInvariant()}-{subject}@neo.test";

        var first = await OkAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest
        {
            Provider = provider, IdToken = Issuer.CreateToken(canonical, subject, email), DisplayName = "첫 이름",
        }));
        Assert.Equal(email, first.User.Email);
        Assert.True(first.User.EmailConfirmed);   // email_verified + 믿는 제공자
        Assert.Equal("첫 이름", first.User.DisplayName);
        Assert.False(first.User.IsGuest);

        // 두 번째부터는 이메일이 없어도(Apple 은 첫 로그인 뒤 생략될 수 있다) 같은 계정
        var second = await OkAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = provider, IdToken = Issuer.CreateToken(canonical, subject) }));
        Assert.Equal(first.User.Id, second.User.Id);
    }

    [Fact]
    public async Task Id_token_with_bad_signature_audience_expiry_or_nonce_is_rejected()
    {
        async Task Rejected(string token, string? nonce = null)
            => await AssertProblemAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = "apple", IdToken = token, Nonce = nonce }),
                HttpStatusCode.Unauthorized, ExternalTokenErrors.InvalidCode);

        var subject = Guid.NewGuid().ToString("N");
        var email = $"bad-{subject}@neo.test";
        await Rejected(Issuer.CreateToken(ExternalTokenProviders.Apple, subject, email, key: Issuer.UnknownKey));          // JWKS 에 없는 키
        await Rejected(Issuer.CreateToken(ExternalTokenProviders.Apple, subject, email, audience: "com.other.app"));       // 다른 앱의 토큰
        await Rejected(Issuer.CreateToken(ExternalTokenProviders.Apple, subject, email, expires: DateTime.UtcNow.AddMinutes(-10)));   // 만료
        await Rejected(Issuer.CreateToken(ExternalTokenProviders.Apple, subject, email, nonce: "server-nonce"), nonce: "other-nonce"); // nonce 불일치
        await Rejected(Issuer.CreateToken(ExternalTokenProviders.Apple, subject, email), nonce: "expected-nonce");        // nonce 를 기대했는데 없음
        await Rejected("not-a-jwt");

        // nonce: 원문 그대로이거나 원문의 SHA-256 (Sign in with Apple 방식)
        var raw = "raw-nonce-123";
        var hashed = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        await OkAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = "apple", IdToken = Issuer.CreateToken(ExternalTokenProviders.Apple, subject, email, nonce: hashed), Nonce = raw }));
        await OkAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = "google", IdToken = Issuer.CreateToken(ExternalTokenProviders.Google, subject, "g" + email, nonce: raw), Nonce = raw }));

        // 다른 제공자의 aud 로 만든 토큰도 거부 (Google 토큰을 Apple 이라고 보냄)
        await Rejected(Issuer.CreateToken(ExternalTokenProviders.Google, Guid.NewGuid().ToString("N"), "x" + email));
    }

    [Fact]
    public async Task Id_token_does_not_take_over_an_existing_email_account_and_unknown_provider_is_400()
    {
        var email = $"existing-{Guid.NewGuid():N}@neo.test";
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password })).StatusCode);

        await AssertProblemAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest
        {
            Provider = "apple", IdToken = Issuer.CreateToken(ExternalTokenProviders.Apple, Guid.NewGuid().ToString("N"), email),
        }), HttpStatusCode.Conflict, "account.external_email_exists");

        // 처음인데 이메일이 없으면 가입할 수 없다
        var noEmail = await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = "google", IdToken = Issuer.CreateToken(ExternalTokenProviders.Google, Guid.NewGuid().ToString("N")) });
        Assert.Equal(HttpStatusCode.BadRequest, noEmail.StatusCode);

        var unknown = await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = "kakao", IdToken = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Linking_an_id_token_upgrades_a_guest_and_then_the_id_token_signs_into_the_same_user()
    {
        var device = NewDevice();
        var guest = await OkAsync(await PostAsync(AccountRoutes.Guest, device));
        var subject = Guid.NewGuid().ToString("N");
        var email = $"linked-{subject}@privaterelay.appleid.com";

        var linked = await OkAsync(await PostAsync(AccountRoutes.ExternalTokenLink,
            new ExternalTokenRequest { Provider = "apple", IdToken = Issuer.CreateToken(ExternalTokenProviders.Apple, subject, email, name: "애플 사용자") }, Authorized(guest.AccessToken)));
        Assert.Equal(guest.User.Id, linked.User.Id);
        Assert.False(linked.User.IsGuest);
        Assert.Equal(email, linked.User.Email);
        Assert.Equal("애플 사용자", linked.User.DisplayName);

        var signIn = await OkAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = "apple", IdToken = Issuer.CreateToken(ExternalTokenProviders.Apple, subject) }));
        Assert.Equal(guest.User.Id, signIn.User.Id);
        await AssertProblemAsync(await PostAsync(AccountRoutes.Guest, device), HttpStatusCode.Conflict, "account.guest_upgraded");
        await AssertProblemAsync(await PostAsync(AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = guest.RefreshToken! }), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);

        // 같은 Apple 계정을 다른 사용자에게 연결할 수 없다
        var other = await OkAsync(await PostAsync(AccountRoutes.Guest, NewDevice()));
        await AssertProblemAsync(await PostAsync(AccountRoutes.ExternalTokenLink,
            new ExternalTokenRequest { Provider = "apple", IdToken = Issuer.CreateToken(ExternalTokenProviders.Apple, subject) }, Authorized(other.AccessToken)),
            HttpStatusCode.Conflict, "account.login_already_linked");
    }

    [Fact]
    public async Task Signing_keys_are_cached()
    {
        var before = Issuer.MetadataRequests;
        for (var i = 0; i < 3; i++)
        {
            var subject = Guid.NewGuid().ToString("N");
            await OkAsync(await PostAsync(AccountRoutes.ExternalToken, new ExternalTokenRequest { Provider = "google", IdToken = Issuer.CreateToken(ExternalTokenProviders.Google, subject, $"cache-{subject}@neo.test") }));
        }

        Assert.True(Issuer.MetadataRequests - before <= 1, $"메타데이터 요청 {Issuer.MetadataRequests - before}번");
    }
}
