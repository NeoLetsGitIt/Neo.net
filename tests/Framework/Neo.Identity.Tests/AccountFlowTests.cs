using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Identity.Contracts;
using Neo.Infrastructure.Notifications;

namespace Neo.Identity.Tests;

/// <summary>보낸 메일을 기록한다 (메일 링크로 인증/재설정 흐름을 검증).</summary>
public sealed class CapturingEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public IReadOnlyList<EmailMessage> To(string email) => _sent.Where(m => m.To.Contains(email)).ToList();

    /// <summary>해당 주소로 간 마지막 메일의 첫 링크 (경로+쿼리).</summary>
    public string LastLink(string email)
    {
        var body = To(email).Last().Body;
        var href = WebUtility.HtmlDecode(Regex.Match(body, "href=\"([^\"]+)\"").Groups[1].Value);
        return new Uri(href).PathAndQuery;
    }
}

/// <summary>
/// 이메일 인증 필수 + Google 로그인(가짜 클라이언트) + 메일 캡처.
/// /test/external-signin 은 Google 왕복 대신 외부 로그인 쿠키를 직접 심는 테스트 전용 엔드포인트다.
/// </summary>
public sealed class AccountFlowFactory : WebApplicationFactory<Program>
{
    public CapturingEmailSender Emails { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:DatabaseName", "neo-account-" + Guid.NewGuid().ToString("N"));
        builder.UseSetting("Neo:Identity:RequireConfirmedEmail", "true");
        builder.UseSetting("Neo:Identity:External:Google:ClientId", "test-google-client");
        builder.UseSetting("Neo:Identity:External:Google:ClientSecret", "test-google-secret");

        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IEmailSender>(Emails));
            services.AddTransient<IStartupFilter, FakeExternalSignInStartupFilter>();
        });
    }

    private sealed class FakeExternalSignInStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // app.Map 을 쓰면 PathBase 가 바뀌어 쿠키 경로가 /test/... 로 좁아지므로 경로를 직접 비교한다.
            app.Use(async (ctx, nextMiddleware) =>
            {
                if (!ctx.Request.Path.Equals("/test/external-signin"))
                {
                    await nextMiddleware();
                    return;
                }

                var q = ctx.Request.Query;
                var provider = q["provider"].ToString();
                var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, q["key"].ToString()), new(ClaimTypes.Name, q["name"].ToString()) };
                if (!string.IsNullOrEmpty(q["email"])) claims.Add(new Claim(ClaimTypes.Email, q["email"].ToString()));

                var properties = new AuthenticationProperties();
                properties.Items["LoginProvider"] = provider;
                if (!string.IsNullOrEmpty(q["xsrf"])) properties.Items["XsrfId"] = q["xsrf"].ToString(); // 계정 연결 흐름
                await ctx.SignInAsync(IdentityConstants.ExternalScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, provider)), properties);
            });
            next(app);
        };
    }
}

public class AccountFlowTests : IClassFixture<AccountFlowFactory>
{
    private const string Password = "Passw0rd!";
    private readonly AccountFlowFactory _factory;

    public AccountFlowTests(AccountFlowFactory factory) => _factory = factory;

    private HttpClient Browser() => _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static string NewEmail() => $"flow-{Guid.NewGuid():N}@neo.test";

    private Task<HttpResponseMessage> TokenAsync(HttpClient client, string email, string password)
        => client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = password });

    private async Task<string> RegisterAndConfirmAsync(HttpClient client)
    {
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password })).StatusCode);
        var page = await client.GetStringAsync(_factory.Emails.LastLink(email));
        Assert.Contains("인증되었습니다", page);
        return email;
    }

    private static string Antiforgery(string html)
        => Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

    private static async Task LoginWithFormAsync(HttpClient browser, string email)
    {
        var page = await browser.GetStringAsync("/account/login");
        var response = await browser.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = Antiforgery(page),
            ["Input.Email"] = email,
            ["Input.Password"] = Password,
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task Login_is_blocked_until_email_is_confirmed()
    {
        var client = Browser();
        var email = NewEmail();
        await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password, DisplayName = "인증" });

        var mail = Assert.Single(_factory.Emails.To(email));
        Assert.Contains("이메일 주소를 인증", mail.Subject);

        var blocked = await TokenAsync(client, email, Password);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Contains("account.email_not_confirmed", await blocked.Content.ReadAsStringAsync());

        var confirmPage = await client.GetStringAsync(_factory.Emails.LastLink(email));
        Assert.Contains("인증되었습니다", confirmPage);

        Assert.Equal(HttpStatusCode.OK, (await TokenAsync(client, email, Password)).StatusCode);
    }

    [Fact]
    public async Task Tampered_confirmation_link_is_rejected()
    {
        var client = Browser();
        var email = NewEmail();
        await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password });

        var link = _factory.Emails.LastLink(email);
        var userId = Regex.Match(link, "userId=([^&]+)").Groups[1].Value;
        var bad = await client.PostAsJsonAsync("/" + AccountRoutes.ConfirmEmail, new ConfirmEmailRequest { UserId = Uri.UnescapeDataString(userId), Code = "bm90LWEtdG9rZW4" });

        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await TokenAsync(client, email, Password)).StatusCode);
    }

    [Fact]
    public async Task Password_can_be_reset_with_emailed_code_once()
    {
        var client = Browser();
        var email = await RegisterAndConfirmAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/" + AccountRoutes.ForgotPassword, new EmailRequest { Email = email })).StatusCode);
        var link = _factory.Emails.LastLink(email);
        Assert.StartsWith("/account/reset-password", link);
        Assert.Contains("비밀번호 재설정", await client.GetStringAsync(link)); // 화면이 열린다

        var code = Uri.UnescapeDataString(Regex.Match(link, "code=([^&]+)").Groups[1].Value);
        var reset = new ResetPasswordRequest { Email = email, Code = code, NewPassword = "NewPassw0rd!" };

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/" + AccountRoutes.ResetPassword, reset)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(client, email, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TokenAsync(client, email, "NewPassw0rd!")).StatusCode);

        // 같은 링크는 다시 쓸 수 없다 (보안 스탬프 변경)
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/" + AccountRoutes.ResetPassword, reset)).StatusCode);
    }

    [Fact]
    public async Task Forgot_password_does_not_reveal_unknown_accounts()
    {
        var email = NewEmail();
        var response = await Browser().PostAsJsonAsync("/" + AccountRoutes.ForgotPassword, new EmailRequest { Email = email });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(_factory.Emails.To(email));
    }

    [Fact]
    public async Task Jwt_user_can_change_password()
    {
        var client = Browser();
        var email = await RegisterAndConfirmAsync(client);
        var token = (await (await TokenAsync(client, email, Password)).Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var wrong = await client.PostAsJsonAsync("/" + AccountRoutes.ChangePassword, new ChangePasswordRequest { CurrentPassword = "nope", NewPassword = "Chang3dPass" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("CurrentPassword", await wrong.Content.ReadAsStringAsync());

        var ok = await client.PostAsJsonAsync("/" + AccountRoutes.ChangePassword, new ChangePasswordRequest { CurrentPassword = Password, NewPassword = "Chang3dPass" });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TokenAsync(Browser(), email, "Chang3dPass")).StatusCode);
    }

    [Fact]
    public async Task Google_button_challenges_google_with_configured_client()
    {
        var browser = Browser();
        var page = await browser.GetStringAsync("/account/login?ReturnUrl=%2Fsecure");
        Assert.Contains("Google 로 계속하기", page);

        var challenge = await browser.PostAsync("/" + AccountRoutes.ExternalLogin, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Antiforgery(page),
            ["provider"] = "Google",
            ["returnUrl"] = "/secure",
        }));

        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        Assert.Equal("accounts.google.com", challenge.Headers.Location!.Host);
        Assert.Contains("client_id=test-google-client", challenge.Headers.Location.Query);

        var unknown = await browser.PostAsync("/" + AccountRoutes.ExternalLogin, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Antiforgery(page),
            ["provider"] = "Evil",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task First_external_login_creates_confirmed_account_and_signs_in()
    {
        var browser = Browser();
        var email = NewEmail();
        var key = Guid.NewGuid().ToString("N");

        await browser.GetAsync($"/test/external-signin?provider=Google&key={key}&email={Uri.EscapeDataString(email)}&name={Uri.EscapeDataString("홍길동")}");
        var callback = await browser.GetAsync($"/{AccountRoutes.ExternalCallback}?returnUrl=%2Fsecure");

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/secure", callback.Headers.Location!.OriginalString);

        var me = await browser.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me);
        Assert.Equal(email, me!.Email);
        Assert.Equal("홍길동", me.DisplayName);
        Assert.True(me.EmailConfirmed); // Google 은 신뢰 제공자

        // 두 번째부터는 같은 계정으로 로그인
        var again = Browser();
        await again.GetAsync($"/test/external-signin?provider=Google&key={key}&email={Uri.EscapeDataString(email)}&name=x");
        Assert.Equal("/", (await again.GetAsync("/" + AccountRoutes.ExternalCallback)).Headers.Location!.OriginalString);
        Assert.Equal(me.Id, (await again.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!.Id);
    }

    [Fact]
    public async Task External_login_is_not_auto_linked_to_existing_email_but_can_be_linked_explicitly()
    {
        var api = Browser();
        var email = await RegisterAndConfirmAsync(api);
        var key = Guid.NewGuid().ToString("N");

        // 같은 이메일의 외부 계정으로 들어오면 자동 연결하지 않고 안내한다
        var stranger = Browser();
        await stranger.GetAsync($"/test/external-signin?provider=Google&key={key}&email={Uri.EscapeDataString(email)}&name=x");
        var refused = await stranger.GetAsync("/" + AccountRoutes.ExternalCallback);
        Assert.StartsWith("/account/login?error=", refused.Headers.Location!.OriginalString);
        Assert.Contains("이미 가입된", Uri.UnescapeDataString(refused.Headers.Location.OriginalString));

        // 본인이 비밀번호로 로그인한 뒤 연결
        var owner = Browser();
        await LoginWithFormAsync(owner, email);
        var me = (await owner.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!;
        await owner.GetAsync($"/test/external-signin?provider=Google&key={key}&email={Uri.EscapeDataString(email)}&name=x&xsrf={me.Id}");
        var linked = await owner.GetAsync("/" + AccountRoutes.LinkExternalCallback);
        Assert.StartsWith("/account/manage?message=", linked.Headers.Location!.OriginalString);

        var manage = await owner.GetStringAsync("/account/manage");
        Assert.Contains("연결됨", manage);

        // 이제 외부 로그인으로 같은 계정에 들어온다
        var viaGoogle = Browser();
        await viaGoogle.GetAsync($"/test/external-signin?provider=Google&key={key}&email={Uri.EscapeDataString(email)}&name=x");
        await viaGoogle.GetAsync("/" + AccountRoutes.ExternalCallback);
        Assert.Equal(me.Id, (await viaGoogle.GetFromJsonAsync<UserDto>("/" + AccountRoutes.Me))!.Id);
    }
}
