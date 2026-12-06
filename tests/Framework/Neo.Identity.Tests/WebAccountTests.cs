using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Identity.Tests;

/// <summary>
/// 기본 설정(이메일 인증 없음, 소셜 로그인 없음)의 프레임워크 웹 앱.
/// wwwroot 를 임시 폴더로 바꿔 /app/index.html (SPA 빌드 결과 대신)을 둔다.
/// </summary>
public sealed class PlainHostFactory : WebApplicationFactory<Program>
{
    public string WebRoot { get; } = Directory.CreateTempSubdirectory("neo-spa-").FullName;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Path.Combine(WebRoot, "app"));
        File.WriteAllText(Path.Combine(WebRoot, "app", "index.html"), "<!doctype html><div id=\"root\">neo-spa</div>");
        builder.UseSetting("Neo:Database:DatabaseName", "neo-web-" + Guid.NewGuid().ToString("N"));
        builder.UseWebRoot(WebRoot);
    }
}

/// <summary>회원 API(JSON 쿠키·JWT), 정적 SSR 로그인 화면, 보호된 화면, SPA 폴백.</summary>
public class WebAccountTests : IClassFixture<PlainHostFactory>
{
    private const string Password = "Passw0rd!";
    private readonly PlainHostFactory _factory;

    public WebAccountTests(PlainHostFactory factory) => _factory = factory;

    private HttpClient Browser(bool followRedirects = false)
        => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = followRedirects, HandleCookies = true });

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@neo.test";

    private static async Task RegisterAsync(HttpClient client, string email)
    {
        var registered = await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password, DisplayName = "테스터" });
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
    }

    [Fact]
    public async Task Json_cookie_login_lets_spa_call_api_until_logout()
    {
        var browser = Browser();
        var email = NewEmail();
        await RegisterAsync(browser, email);

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/" + AccountRoutes.Me)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(TestHostRoutes.SecureApi)).StatusCode);

        var login = await browser.PostAsJsonAsync("/" + AccountRoutes.Login, new LoginRequest { Email = email, Password = Password });
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);

        var me = await browser.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.Equal(email, me!.Email);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(TestHostRoutes.SecureApi)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/" + AccountRoutes.SignOut, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/" + AccountRoutes.Me)).StatusCode);
    }

    [Fact]
    public async Task Json_cookie_login_failure_is_problem_details_with_code()
    {
        var response = await Browser().PostAsJsonAsync("/" + AccountRoutes.Login, new LoginRequest { Email = "nobody@neo.test", Password = "wrong-password1" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.False(string.IsNullOrEmpty(problem!["code"]?.GetValue<string>()));
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Jwt_token_authorizes_api_calls()
    {
        var client = Browser();
        var email = NewEmail();
        await RegisterAsync(client, email);

        var issued = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var token = (await issued.Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.Equal(email, token.User.Email);

        var api = _factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        Assert.Equal(email, (await api.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!.Email);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(TestHostRoutes.SecureApi)).StatusCode);
    }

    [Fact]
    public async Task External_providers_do_not_include_the_internal_cookie_or_jwt_scheme()
    {
        // 소셜 로그인 설정이 없으면 목록은 비어 있어야 한다 (Neo.Smart 정책 스킴이 "제공자"로 보이던 버그 방지).
        var providers = await Browser().GetFromJsonAsync<List<ExternalProviderDto>>("/" + AccountRoutes.ExternalProviders);
        Assert.Empty(providers!);
    }

    [Fact]
    public async Task Register_rejects_duplicates_and_weak_passwords_in_korean()
    {
        var client = Browser();
        var email = NewEmail();
        await RegisterAsync(client, email);

        var duplicate = await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var weak = await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = NewEmail(), Password = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        Assert.Contains("비밀번호는 8자 이상", await weak.Content.ReadAsStringAsync());

        var wrong = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = "wrong-password1" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
    }

    [Fact]
    public async Task Protected_page_redirects_anonymous_user_to_login()
    {
        var response = await Browser().GetAsync(TestHostRoutes.SecurePage);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/account/login", response.Headers.Location!.PathAndQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cookie_login_through_static_ssr_form_grants_access()
    {
        var email = NewEmail();
        await RegisterAsync(Browser(), email);

        var browser = Browser();
        var page = await browser.GetStringAsync("/account/login?ReturnUrl=%2Fsecure");
        var antiforgery = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(antiforgery));

        var login = await browser.PostAsync("/account/login?ReturnUrl=%2Fsecure", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = antiforgery,
            ["Input.Email"] = email,
            ["Input.Password"] = Password,
        }));

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal(TestHostRoutes.SecurePage, new Uri(new Uri("http://localhost"), login.Headers.Location!).PathAndQuery);

        var protectedPage = await browser.GetAsync(TestHostRoutes.SecurePage);
        Assert.Equal(HttpStatusCode.OK, protectedPage.StatusCode);
        Assert.Contains(TestHostRoutes.SecurePageText, await protectedPage.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Spa_routes_fall_back_to_index_without_hiding_api()
    {
        var browser = Browser();

        var deepLink = await browser.GetAsync("/app/items/3");
        Assert.Equal(HttpStatusCode.OK, deepLink.StatusCode);
        Assert.Equal("text/html", deepLink.Content.Headers.ContentType?.MediaType);
        Assert.Contains("neo-spa", await deepLink.Content.ReadAsStringAsync());
        Assert.Equal("no-cache", deepLink.Headers.CacheControl?.ToString());

        var api = await browser.GetAsync("/" + AccountRoutes.ExternalProviders);
        Assert.Equal("application/json", api.Content.Headers.ContentType?.MediaType);

        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/api/does-not-exist")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(TestHostRoutes.SecureApi)).StatusCode); // 로그인 화면으로 리다이렉트하지 않는다
    }
}
