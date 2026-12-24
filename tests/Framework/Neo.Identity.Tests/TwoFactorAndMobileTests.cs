using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.App.Account;
using Neo.App.Mvvm;
using Neo.App.Session;
using Neo.App.Settings;
using Neo.Identity.Contracts;
using Neo.Testing;

namespace Neo.Identity.Tests;

/// <summary>2단계 인증(TOTP)과 앱 소셜 로그인(모바일 콜백 → JWT), 다국어 응답.</summary>
public class TwoFactorAndMobileTests : IClassFixture<AccountFlowFactory>
{
    private const string Password = "Passw0rd!";
    private const string AppRedirect = "neotest://auth";
    private const string Home = "home";
    private readonly AccountFlowFactory _factory;

    public TwoFactorAndMobileTests(AccountFlowFactory factory) => _factory = factory;

    private HttpClient Browser() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static string Antiforgery(string html)
        => Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

    private async Task<string> RegisterAndConfirmAsync(HttpClient client)
    {
        var email = $"tfa-{Guid.NewGuid():N}@neo.test";
        await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password });
        await client.GetStringAsync(_factory.Emails.LastLink(email));
        return email;
    }

    private static async Task<TokenResponse> TokenAsync(HttpClient client, LoginRequest request)
    {
        var response = await client.PostAsJsonAsync("/" + AccountRoutes.Token, request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    /// <summary>가입 → 인증 → 인증 앱 등록 → 2단계 인증 켜기. (이메일, 공유 키, 복구 코드)</summary>
    private async Task<(string Email, string Key, IReadOnlyList<string> RecoveryCodes)> EnableTwoFactorAsync()
    {
        var client = Browser();
        var email = await RegisterAndConfirmAsync(client);
        var token = await TokenAsync(client, new LoginRequest { Email = email, Password = Password });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var setup = (await (await client.PostAsync("/" + AccountRoutes.TwoFactorSetup, null)).Content.ReadFromJsonAsync<TwoFactorSetupDto>())!;
        Assert.StartsWith("otpauth://totp/", setup.AuthenticatorUri);

        var wrong = await client.PostAsJsonAsync("/" + AccountRoutes.TwoFactorEnable, new TwoFactorCodeRequest { Code = "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var enabled = await client.PostAsJsonAsync("/" + AccountRoutes.TwoFactorEnable, new TwoFactorCodeRequest { Code = Totp.Code(setup.SharedKey) });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        var codes = (await enabled.Content.ReadFromJsonAsync<RecoveryCodesDto>())!.Codes;
        Assert.Equal(10, codes.Count);

        var status = await client.GetFromJsonAsync<TwoFactorStatusDto>("/" + AccountRoutes.TwoFactor);
        Assert.True(status!.Enabled);
        return (email, setup.SharedKey, codes);
    }

    [Fact]
    public async Task Token_requires_second_factor_once_enabled()
    {
        var (email, key, recovery) = await EnableTwoFactorAsync();
        var client = Browser();

        var noCode = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password });
        Assert.Equal(HttpStatusCode.Unauthorized, noCode.StatusCode);
        Assert.Contains("account.two_factor_required", await noCode.Content.ReadAsStringAsync());

        var badCode = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password, TwoFactorCode = "123456" });
        Assert.Equal(HttpStatusCode.BadRequest, badCode.StatusCode);

        await TokenAsync(client, new LoginRequest { Email = email, Password = Password, TwoFactorCode = Totp.Code(key) });
        await TokenAsync(client, new LoginRequest { Email = email, Password = Password, RecoveryCode = recovery[0] });

        // 복구 코드는 한 번만
        var reused = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password, RecoveryCode = recovery[0] });
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);
    }

    [Fact]
    public async Task Cookie_login_goes_through_two_factor_page()
    {
        var (email, key, _) = await EnableTwoFactorAsync();
        var browser = Browser();

        var page = await browser.GetStringAsync("/account/login?ReturnUrl=%2Fsecure");
        var step1 = await browser.PostAsync("/account/login?ReturnUrl=%2Fsecure", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = Antiforgery(page),
            ["Input.Email"] = email,
            ["Input.Password"] = Password,
        }));
        var next = new Uri(new Uri("http://localhost"), step1.Headers.Location!).PathAndQuery;
        Assert.StartsWith("/account/login-2fa", next);

        // 아직 로그인되지 않았다
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/secure")).StatusCode);

        var tfaPage = await browser.GetStringAsync(next);
        var step2 = await browser.PostAsync(next, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login-2fa",
            ["__RequestVerificationToken"] = Antiforgery(tfaPage),
            ["Input.Code"] = Totp.Code(key),
        }));
        Assert.Equal("/secure", new Uri(new Uri("http://localhost"), step2.Headers.Location!).PathAndQuery);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/secure")).StatusCode);
    }

    [Fact]
    public async Task Mobile_login_only_redirects_to_allowed_app_addresses()
    {
        var browser = Browser();

        var evil = await browser.GetAsync("/" + AccountRoutes.MobileLogin("Google", "https://evil.example/steal"));
        Assert.Equal(HttpStatusCode.BadRequest, evil.StatusCode);

        var ok = await browser.GetAsync("/" + AccountRoutes.MobileLogin("Google", AppRedirect));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.Equal("accounts.google.com", ok.Headers.Location!.Host);

        var providers = await browser.GetFromJsonAsync<List<ExternalProviderDto>>("/" + AccountRoutes.ExternalProviders);
        Assert.Contains(providers!, p => p.Name == "Google");
    }

    /// <summary>
    /// WebAuthenticator 대신: 외부 로그인 쿠키를 심고(= 제공자 로그인 완료) 모바일 콜백을 호출해
    /// 서버가 앱 주소로 돌려준 조각(#...)을 그대로 돌려준다.
    /// </summary>
    private sealed class FakeWebAuthenticator : IExternalAuthenticator
    {
        private readonly HttpClient _browser;
        private readonly string _email;
        private readonly string _key;

        public FakeWebAuthenticator(HttpClient browser, string email, string key)
        {
            _browser = browser;
            _email = email;
            _key = key;
        }

        public bool IsSupported => true;

        public Uri? StartedWith { get; private set; }

        public async Task<IReadOnlyDictionary<string, string>?> AuthenticateAsync(Uri startUrl, Uri callbackUrl, CancellationToken cancellationToken = default)
        {
            StartedWith = startUrl;
            await _browser.GetAsync($"/test/external-signin?provider=Google&key={_key}&email={Uri.EscapeDataString(_email)}&name=App", cancellationToken);
            var callback = await _browser.GetAsync($"/{AccountRoutes.MobileCallback}?redirectUri={Uri.EscapeDataString(callbackUrl.OriginalString)}", cancellationToken);

            var location = callback.Headers.Location!.OriginalString;
            Assert.StartsWith(callbackUrl.OriginalString + "#", location);
            return location[(location.IndexOf('#') + 1)..]
                .Split('&')
                .Select(p => p.Split('=', 2))
                .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        }
    }

    [Fact]
    public async Task App_social_login_receives_jwt_and_can_call_api()
    {
        var email = $"mobile-{Guid.NewGuid():N}@neo.test";
        var clock = new FakeClock(DateTime.UtcNow);
        var session = new AuthSession(new AccountTokenRefresher(() => new AccountApiClient(_factory.CreateDefaultClient(), NullLogger<AccountApiClient>.Instance)), clock);
        var navigation = new RecordingNavigation();
        var authenticator = new FakeWebAuthenticator(Browser(), email, Guid.NewGuid().ToString("N"));

        var accounts = new AccountApiClient(_factory.CreateDefaultClient(), NullLogger<AccountApiClient>.Instance);
        var vm = new LoginViewModel(accounts, session, navigation,
            new JsonFileSettingsStore(Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N"), "s.json")),
            new NeoAppAccountOptions { HomeRoute = Home, MobileRedirectUri = AppRedirect }, authenticator);

        await vm.OnNavigatedToAsync(new Dictionary<string, object?>());
        var google = Assert.Single(vm.Providers, p => p.Name == "Google");

        var result = await vm.SocialLoginAsync(google);

        Assert.True(result.IsSuccess, vm.ErrorMessage);
        Assert.Contains("account/mobile-login/Google", authenticator.StartedWith!.ToString());
        Assert.True(session.IsAuthenticated);
        Assert.Equal(Home, navigation.Routes[^1]);

        // 받은 토큰으로 보호된 API 호출
        var api = _factory.CreateDefaultClient(new Neo.Network.Http.BearerTokenHandler(session));
        var me = await api.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.Equal(email, me!.Email);

        // 액세스 토큰이 만료되면 리프레시 토큰으로 이어서 쓴다
        var firstToken = await session.GetAccessTokenAsync();
        clock.Advance(TimeSpan.FromHours(2));
        Assert.True(session.IsAuthenticated);
        me = await api.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.Equal(email, me!.Email);
        Assert.NotEqual(firstToken, await session.GetAccessTokenAsync());
    }

    [Fact]
    public async Task App_social_login_reports_server_errors()
    {
        // 같은 이메일로 이미 가입된 계정 → 서버가 #error=... 로 돌려준다
        var email = await RegisterAndConfirmAsync(Browser());
        var vm = new LoginViewModel(
            new AccountApiClient(_factory.CreateDefaultClient(), NullLogger<AccountApiClient>.Instance),
            new AuthSession(), new RecordingNavigation(),
            new JsonFileSettingsStore(Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N"), "s.json")),
            new NeoAppAccountOptions { HomeRoute = Home, MobileRedirectUri = AppRedirect },
            new FakeWebAuthenticator(Browser(), email, Guid.NewGuid().ToString("N")));

        var result = await vm.SocialLoginAsync(new ExternalProviderDto("Google", "Google"));

        Assert.True(result.IsFailure);
        Assert.Equal("account.external_email_exists", result.Error.Code);
        Assert.True(vm.HasError);
    }

    [Fact]
    public async Task Responses_follow_accept_language_and_culture_cookie()
    {
        var client = Browser();
        var request = new HttpRequestMessage(HttpMethod.Post, "/" + AccountRoutes.Register) { Content = JsonContent.Create(new RegisterRequest { Email = $"lang-{Guid.NewGuid():N}@neo.test", Password = "short" }) };
        request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        var english = await client.SendAsync(request);
        var body = await english.Content.ReadAsStringAsync();
        Assert.Contains("Passwords must be at least 8 characters.", body);
        Assert.Contains("Invalid input", body);
        Assert.Equal("en", english.Content.Headers.ContentLanguage.Single()); // en-US → 지원 문화권 en 으로 대체

        // 화면: /culture/en 이 쿠키를 설정하고 돌아간다 (프레임워크 회원 화면 문구)
        var switched = await client.GetAsync("/culture/en?returnUrl=%2Faccount%2Flogin");
        Assert.Equal("/account/login", switched.Headers.Location!.OriginalString);
        Assert.Contains("Forgot password", await client.GetStringAsync("/account/login"));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/culture/xx")).StatusCode);
        Assert.Contains("비밀번호 찾기", await Browser().GetStringAsync("/account/login")); // 쿠키 없으면 기본(ko)
    }

    private sealed class RecordingNavigation : INavigationService
    {
        public List<string> Routes { get; } = new();

        public Task NavigateToAsync(string route, IReadOnlyDictionary<string, object?>? parameters = null)
        {
            Routes.Add(route);
            return Task.CompletedTask;
        }

        public Task GoBackAsync() => Task.CompletedTask;
    }
}
