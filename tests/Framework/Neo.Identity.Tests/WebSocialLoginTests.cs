using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AspNet.Security.OAuth.KakaoTalk;
using AspNet.Security.OAuth.Naver;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Neo.Identity.Contracts;

namespace Neo.Identity.Tests;

/// <summary>제공자 서버 흉내: 인가 코드를 그대로 액세스 토큰으로 바꿔 주고, 그 토큰의 이용자 정보를 제공자마다의 모양으로 돌려준다.</summary>
public sealed class FakeSocialServer : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, string> _profiles = new();

    public string NewCode(string provider, string key, string? email, string name)
    {
        var code = Guid.NewGuid().ToString("N");
        _profiles[code] = provider switch
        {
            "KakaoTalk" => JsonSerializer.Serialize(new { id = key, kakao_account = email is null ? (object)new { profile = new { nickname = name } } : new { email, profile = new { nickname = name } } }),
            "Naver" => JsonSerializer.Serialize(new { resultcode = "00", message = "success", response = email is null ? (object)new { id = key, name, nickname = name } : new { id = key, email, name, nickname = name } }),
            _ => JsonSerializer.Serialize(new { sub = key, id = key, email, name }),
        };
        return code;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string json;
        if (request.Headers.Authorization is { Parameter: { } token } && _profiles.TryGetValue(token, out var profile)) json = profile;
        else
        {
            var sent = request.RequestUri!.Query + "&" + (request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var code = QueryHelpers.ParseQuery(sent)["code"].ToString();
            json = JsonSerializer.Serialize(new { access_token = code, token_type = "bearer", expires_in = "3600" });
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}

/// <summary>세 제공자(가짜 키)와 게스트 로그인을 켠 TestHost. 제공자 서버만 흉내 내고 OAuth 처리(상관 쿠키 · state)는 실제 그대로다.</summary>
public sealed class WebSocialFactory : WebApplicationFactory<Program>
{
    public const string AppReturn = "neo-test://auth";
    public FakeSocialServer Social { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:DatabaseName", "neo-websocial-" + Guid.NewGuid().ToString("N"));
        builder.UseSetting("Neo:Identity:RequireConfirmedEmail", "true");
        builder.UseSetting("Neo:Identity:Guest:Enabled", "true");
        builder.UseSetting("Neo:Identity:MobileRedirectUris:1", "/app/");
        builder.UseSetting("Neo:Identity:MobileRedirectUris:2", AppReturn);
        foreach (var provider in new[] { "Google", "KakaoTalk", "Naver" })
        {
            builder.UseSetting($"Neo:Identity:External:{provider}:ClientId", "test-id");
            builder.UseSetting($"Neo:Identity:External:{provider}:ClientSecret", "test-secret");
        }

        builder.ConfigureTestServices(services =>
        {
            void Fake<T>(string scheme) where T : OAuthOptions => services.Configure<T>(scheme, o => o.BackchannelHttpHandler = Social);
            Fake<GoogleOptions>("Google");
            Fake<KakaoTalkAuthenticationOptions>("KakaoTalk");
            Fake<NaverAuthenticationOptions>("Naver");
        });
    }
}

/// <summary>React 같은 웹 화면의 소셜 로그인: 쿠키 로그인 · 토큰 로그인 · 계정 연결 · 게스트 승격 · 취소.</summary>
public class WebSocialLoginTests(WebSocialFactory factory) : IClassFixture<WebSocialFactory>
{
    private const string Password = "Passw0rd!";

    private HttpClient Browser() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost"),
    });

    private static string NewKey() => RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString();
    private static string NewEmail() => $"social-{Guid.NewGuid():N}@neo.test";
    private static string Start(string provider) => "/" + AccountRoutes.ExternalLoginStart(provider, "/app/", "/app/login");

    /// <summary>제공자 화면에서 동의(또는 취소)한 뒤 마지막으로 돌아온 주소.</summary>
    private async Task<string> ReturnFromProviderAsync(HttpClient browser, Uri authorize, string provider, string key, string? email, string name = "홍길동", bool cancel = false)
    {
        var query = QueryHelpers.ParseQuery(authorize.Query);
        var back = new Uri(query["redirect_uri"].ToString());
        Assert.Equal($"/signin-{provider.ToLowerInvariant()}", back.AbsolutePath);
        var answer = cancel ? "error=access_denied" : "code=" + factory.Social.NewCode(provider, key, email, name);
        var signin = await browser.GetAsync($"{back.AbsolutePath}?{answer}&state={Uri.EscapeDataString(query["state"].ToString())}");
        Assert.True(signin.StatusCode == HttpStatusCode.Redirect, $"{signin.StatusCode} {await signin.Content.ReadAsStringAsync()}");
        var callback = await browser.GetAsync(signin.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return callback.Headers.Location!.OriginalString;
    }

    private async Task<string> LoginAsync(HttpClient browser, string provider, string key, string? email, string? start = null, bool cancel = false)
    {
        var challenge = await browser.GetAsync(start ?? Start(provider));
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        return await ReturnFromProviderAsync(browser, challenge.Headers.Location!, provider, key, email, cancel: cancel);
    }

    private static Dictionary<string, string> Fragment(string url)
        => QueryHelpers.ParseQuery(url[(url.IndexOf('#') + 1)..]).ToDictionary(p => p.Key, p => p.Value.ToString());

    private static async Task<HttpResponseMessage> StartLinkAsync(HttpClient browser, string provider, string returnUrl, string? state = null, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/" + AccountRoutes.ExternalLoginLink.Replace("{provider}", provider))
        {
            Content = JsonContent.Create(new ExternalLinkRequest { ReturnUrl = returnUrl, State = state }),
        };
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await browser.SendAsync(request);
    }

    private static async Task<Uri> LinkUrlAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return new Uri((await response.Content.ReadFromJsonAsync<ExternalLinkDto>())!.Url);
    }

    private static async Task<TokenResponse> GuestAsync(HttpClient browser)
        => (await (await browser.PostAsJsonAsync("/" + AccountRoutes.Guest, new GuestLoginRequest
        {
            DeviceId = Guid.NewGuid().ToString("N"), DeviceSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        })).Content.ReadFromJsonAsync<TokenResponse>())!;

    private async Task<UserDto> MeAsync(string bearer)
    {
        var client = Browser();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return (await client.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!;
    }

    [Theory]
    [InlineData("Google")]
    [InlineData("KakaoTalk")]
    [InlineData("Naver")]
    public async Task Web_login_signs_up_then_signs_in_the_same_account(string provider)
    {
        var (key, email) = (NewKey(), provider == "Google" ? NewEmail() : null);   // 카카오 · 네이버는 이메일 없이도 된다
        var browser = Browser();
        Assert.Equal("/app/", await LoginAsync(browser, provider, key, email));
        var me = (await browser.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!;
        Assert.Equal(email ?? "", me.Email);
        Assert.Equal("홍길동", me.DisplayName);
        Assert.False(me.IsGuest);

        var again = Browser();
        Assert.Equal("/app/", await LoginAsync(again, provider, key, email));
        Assert.Equal(me.Id, (await again.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!.Id);
    }

    [Fact]
    public async Task Login_cookie_is_persistent_when_remember_me_is_on()
    {
        async Task<string> CookieAsync(bool remember)
        {
            var browser = Browser();
            var challenge = await browser.GetAsync("/" + AccountRoutes.ExternalLoginStart("Google", "/app/", "/app/login", remember));
            var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
            var signin = await browser.GetAsync($"/signin-google?code={factory.Social.NewCode("Google", NewKey(), NewEmail(), "x")}&state={Uri.EscapeDataString(query["state"].ToString())}");
            var callback = await browser.GetAsync(signin.Headers.Location);
            return callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal));
        }

        Assert.Contains("expires=", await CookieAsync(true));
        Assert.DoesNotContain("expires=", await CookieAsync(false));
    }

    [Fact]
    public async Task Kakao_is_asked_only_for_what_the_console_allows()
    {
        var challenge = await Browser().GetAsync(Start("KakaoTalk"));
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        Assert.Equal("test-id", query["client_id"]);
        Assert.False(query.ContainsKey("scope"), challenge.Headers.Location.Query);
    }

    [Theory]
    [InlineData("Google")]
    [InlineData("KakaoTalk")]
    [InlineData("Naver")]
    public async Task Cancelling_returns_to_the_login_screen(string provider)
    {
        var browser = Browser();
        var back = await LoginAsync(browser, provider, NewKey(), null, cancel: true);
        Assert.StartsWith("/app/login#", back);
        Assert.Equal("account.external_cancelled", Fragment(back)["error"]);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/" + AccountRoutes.Me)).StatusCode);
    }

    [Fact]
    public async Task Forged_state_goes_to_the_login_page_instead_of_an_error()
    {
        var response = await Browser().GetAsync("/signin-google?code=x&state=forged");
        Assert.StartsWith("/account/login?error=", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Return_addresses_stay_on_this_site_and_unknown_providers_are_refused()
    {
        var browser = Browser();
        Assert.Equal("/", await LoginAsync(browser, "Google", NewKey(), NewEmail(), "/" + AccountRoutes.ExternalLoginStart("Google", "https://evil.example/", "//evil.example")));
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(Start("Evil"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync(Start("KakaoTalk").Replace("KakaoTalk", "kakao"))).StatusCode);
    }

    [Fact]
    public async Task Existing_email_is_not_taken_over_but_the_signed_in_owner_can_link_and_unlink()
    {
        var (email, key) = (NewEmail(), NewKey());
        // 구글로 가입한 사람이 같은 이메일의 네이버를 쓴다
        var owner = Browser();
        await LoginAsync(owner, "Google", key, email);
        var me = (await owner.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!;

        var naver = NewKey();
        var stranger = await LoginAsync(Browser(), "Naver", naver, email);
        Assert.Equal("account.external_email_exists", Fragment(stranger)["error"]);

        Assert.Equal(HttpStatusCode.Unauthorized, (await StartLinkAsync(Browser(), "Naver", "/app/settings")).StatusCode);
        var url = await LinkUrlAsync(await StartLinkAsync(owner, "Naver", "/app/settings"));
        Assert.Equal("/app/settings", await ReturnFromProviderAsync(owner, url, "Naver", naver, email));

        var byNaver = Browser();
        Assert.Equal("/app/", await LoginAsync(byNaver, "Naver", naver, email));
        Assert.Equal(me.Id, (await byNaver.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!.Id);

        var logins = (await owner.GetFromJsonAsync<AccountLoginsDto>("/" + AccountRoutes.Logins))!;
        Assert.Equal(["Google", "Naver"], logins.Linked.Select(l => l.Name).Order());
        Assert.Equal(["KakaoTalk"], logins.Available.Select(l => l.Name));

        // 하나는 끊을 수 있고, 마지막 하나는 끊을 수 없다
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/{AccountRoutes.Logins}/Naver")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.DeleteAsync($"/{AccountRoutes.Logins}/Google")).StatusCode);
    }

    [Fact]
    public async Task Link_address_made_by_someone_else_does_not_work_in_my_browser()
    {
        var attacker = Browser();
        await LoginAsync(attacker, "Google", NewKey(), NewEmail());
        var url = await LinkUrlAsync(await StartLinkAsync(attacker, "Naver", "/app/"));

        // 피해자의 브라우저에는 상관 쿠키가 없다 → 제공자에서 돌아와도 거절
        var state = QueryHelpers.ParseQuery(url.Query)["state"].ToString();
        var victim = Browser();
        var signin = await victim.GetAsync($"/signin-naver?code={factory.Social.NewCode("Naver", NewKey(), null, "x")}&state={Uri.EscapeDataString(state)}");
        Assert.Contains("remoteError", signin.Headers.Location!.OriginalString);
        Assert.False(signin.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("Identity.External=", StringComparison.Ordinal) && !c.Contains("expires=Thu, 01 Jan 1970")));
    }

    [Fact]
    public async Task Token_screen_gets_tokens_with_its_state_only_at_allowed_paths()
    {
        var browser = Browser();
        Assert.Equal(HttpStatusCode.BadRequest, (await browser.GetAsync("/" + AccountRoutes.MobileLogin("Google", "/other/"))).StatusCode);

        var back = await LoginAsync(browser, "KakaoTalk", NewKey(), null, "/" + AccountRoutes.MobileLogin("KakaoTalk", "/app/") + "&state=abc123");
        Assert.StartsWith("/app/#", back);
        var fragment = Fragment(back);
        Assert.Equal("abc123", fragment["state"]);
        var me = await MeAsync(fragment["access_token"]);
        Assert.Equal(("", "홍길동", false), (me.Email, me.DisplayName, me.IsGuest));
    }

    [Fact]
    public async Task Guest_keeps_the_same_account_when_linking_and_other_devices_join_it()
    {
        var key = NewKey();
        var phone = Browser();
        var guest = await GuestAsync(phone);
        Assert.Equal(HttpStatusCode.BadRequest, (await StartLinkAsync(phone, "KakaoTalk", "https://evil.example/", bearer: guest.AccessToken)).StatusCode);

        var url = await LinkUrlAsync(await StartLinkAsync(phone, "KakaoTalk", "/app/", "s1", guest.AccessToken));
        var linked = Fragment(await ReturnFromProviderAsync(phone, url, "KakaoTalk", key, null));
        Assert.Equal((guest.User.Id, "s1"), (linked["user_id"], linked["state"]));
        Assert.False((await MeAsync(linked["access_token"])).IsGuest);

        // 다른 기기의 게스트가 같은 카카오로 들어오면 그 계정으로 바뀐다
        var pc = Browser();
        var other = await GuestAsync(pc);
        url = await LinkUrlAsync(await StartLinkAsync(pc, "KakaoTalk", "/app/", "s2", other.AccessToken));
        Assert.Equal(guest.User.Id, Fragment(await ReturnFromProviderAsync(pc, url, "KakaoTalk", key, null))["user_id"]);

        // 게스트가 아닌 계정은 남의 소셜 계정을 연결할 수 없다
        var member = Fragment(await LoginAsync(Browser(), "Google", NewKey(), NewEmail(), "/" + AccountRoutes.MobileLogin("Google", "/app/")));
        var third = Browser();
        url = await LinkUrlAsync(await StartLinkAsync(third, "KakaoTalk", "/app/", "s3", member["access_token"]));
        Assert.Equal("account.login_already_linked", Fragment(await ReturnFromProviderAsync(third, url, "KakaoTalk", key, null))["error"]);
    }

    /// <summary>폰의 브라우저(앱의 로그인을 모른다)를 다녀와 받은 조각.</summary>
    private async Task<Dictionary<string, string>> AppTicketAsync(string provider, string key, string? email = null)
    {
        var back = await LoginAsync(Browser(), provider, key, email, "/" + AccountRoutes.MobileLogin(provider, WebSocialFactory.AppReturn) + "&state=s1&link=true");
        Assert.StartsWith(WebSocialFactory.AppReturn + "#", back);
        return Fragment(back);
    }

    private async Task<HttpResponseMessage> RedeemAsync(string ticket, string? bearer)
    {
        var app = Browser();
        if (bearer is not null) app.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await app.PostAsJsonAsync("/" + AccountRoutes.ExternalLinkTicket, new ExternalLinkTicketRequest(ticket, "app"));
    }

    [Fact]
    public async Task Guest_in_an_app_keeps_the_account_through_the_phone_browser()
    {
        var key = NewKey();
        var guest = await GuestAsync(Browser());
        var fragment = await AppTicketAsync("KakaoTalk", key);
        Assert.Equal("s1", fragment["state"]);
        Assert.False(fragment.ContainsKey("access_token"));

        // 표만으로는 아무 일도 없다: 앱의 토큰이 함께 와야 한다. 고친 표는 받지 않는다
        Assert.Equal(HttpStatusCode.Unauthorized, (await RedeemAsync(fragment["link_ticket"], null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RedeemAsync(fragment["link_ticket"] + "x", guest.AccessToken)).StatusCode);
        Assert.True((await MeAsync(guest.AccessToken)).IsGuest);

        var linked = (await (await RedeemAsync(fragment["link_ticket"], guest.AccessToken)).Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal((guest.User.Id, false), (linked.User.Id, linked.User.IsGuest));
        Assert.NotNull(linked.RefreshToken);

        // 다른 폰의 게스트가 같은 카카오로 들어오면 그 계정으로 바뀐다
        var other = await GuestAsync(Browser());
        var joined = (await (await RedeemAsync((await AppTicketAsync("KakaoTalk", key))["link_ticket"], other.AccessToken)).Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(guest.User.Id, joined.User.Id);

        // 회원은 남의 소셜 계정을 연결할 수 없다
        var member = Fragment(await LoginAsync(Browser(), "Google", NewKey(), NewEmail(), "/" + AccountRoutes.MobileLogin("Google", "/app/")));
        Assert.Equal(HttpStatusCode.Conflict, (await RedeemAsync((await AppTicketAsync("KakaoTalk", key))["link_ticket"], member["access_token"])).StatusCode);
    }

    [Fact]
    public async Task Password_account_must_still_confirm_its_email()
    {
        var (browser, email) = (Browser(), NewEmail());
        await browser.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password });
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsJsonAsync("/" + AccountRoutes.Login, new LoginRequest { Email = email, Password = Password })).StatusCode);
    }
}
