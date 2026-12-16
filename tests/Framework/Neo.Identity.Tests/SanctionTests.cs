using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Core.Abstractions;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;
using Neo.Infrastructure.Realtime;

namespace Neo.Identity.Tests;

/// <summary>제재를 켠 호스트 (시계를 바꿀 수 있다).</summary>
public sealed class SanctionFactory : WebApplicationFactory<Program>
{
    public AdjustableClock Clock { get; } = new();

    /// <summary>실시간 연결 말고 다른 연결(존 서버 월드 세션 등)도 끊으라는 호출.</summary>
    public RecordingConnections OtherConnections { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:DatabaseName", "neo-sanction-" + Guid.NewGuid().ToString("N"));
        builder.UseSetting("Neo:Identity:Sanctions:Enabled", "true");
        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IClock>(Clock));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IAdditionalConnectionManager>(OtherConnections));
        });
    }
}

public sealed class RecordingConnections : IAdditionalConnectionManager
{
    public System.Collections.Concurrent.ConcurrentQueue<(string UserId, string Reason)> Calls { get; } = new();

    public Task DisconnectUserAsync(string userId, string reason, CancellationToken cancellationToken = default)
    {
        Calls.Enqueue((userId, reason));
        return Task.CompletedTask;
    }
}

/// <summary>회원 제재: 관리자 API · 로그인 · 토큰 갱신 · API 호출 차단 · 기간 만료 · 해제.</summary>
public class SanctionTests : IClassFixture<SanctionFactory>
{
    private const string Password = "Passw0rd!";
    private readonly SanctionFactory _factory;

    public SanctionTests(SanctionFactory factory) => _factory = factory;

    private async Task<(HttpClient Client, string Email, TokenResponse Token)> LoginAsync(string? role = null)
    {
        var client = _factory.CreateClient();
        var email = $"sanction-{Guid.NewGuid():N}@neo.test";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password })).StatusCode);
        if (role is not null)
        {
            await _factory.Services.EnsureRolesAsync(role);
            await using var scope = _factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<NeoUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByEmailAsync(email))!, role)).Succeeded);
        }

        var token = await TokenAsync(client, email);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        var response = (await token.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", response.AccessToken);
        return (client, email, response);
    }

    private static Task<HttpResponseMessage> TokenAsync(HttpClient client, string email)
        => client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password });

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(code, json.GetProperty("code").GetString());
        return json;
    }

    private static async Task<SanctionDto> ApplyAsync(HttpClient admin, string userId, ApplySanctionRequest request)
    {
        var response = await admin.PostAsJsonAsync("/" + SanctionRoutes.ForUser(userId), request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SanctionDto>())!;
    }

    [Fact]
    public async Task Sanctioned_user_cannot_use_api_login_or_refresh_until_lifted()
    {
        var (admin, _, _) = await LoginAsync("Admin");
        var (player, email, token) = await LoginAsync();
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync(TestHostRoutes.SecureApi)).StatusCode);

        var sanction = await ApplyAsync(admin, token.User.Id, new ApplySanctionRequest { Reason = "cheating", Note = "speed hack" });
        Assert.True(sanction.IsActive);
        Assert.Null(sanction.EndsAtUtc);
        Assert.Equal("cheating", sanction.Reason);
        Assert.Contains((token.User.Id, "sanctioned"), _factory.OtherConnections.Calls); // 존 서버 월드 세션 등 다른 연결도 끊는다

        // 이미 받은 액세스 토큰으로도 막힌다 (인증 직후 가드)
        var api = await ProblemAsync(await player.GetAsync(TestHostRoutes.SecureApi), HttpStatusCode.Forbidden, SanctionProblemFields.Code);
        Assert.Equal("cheating", api.GetProperty(SanctionProblemFields.Reason).GetString());
        Assert.Equal(JsonValueKind.Null, api.GetProperty(SanctionProblemFields.EndsAtUtc).ValueKind);

        // 로그인 · 갱신 모두 403 — 리프레시 토큰은 폐기하지 않는다
        await ProblemAsync(await TokenAsync(_factory.CreateClient(), email), HttpStatusCode.Forbidden, SanctionProblemFields.Code);
        var refresh = new RefreshTokenRequest { RefreshToken = token.RefreshToken! };
        await ProblemAsync(await _factory.CreateClient().PostAsJsonAsync("/" + AccountRoutes.TokenRefresh, refresh), HttpStatusCode.Forbidden, SanctionProblemFields.Code);

        // 기록 조회
        var list = await admin.GetFromJsonAsync<List<SanctionDto>>("/" + SanctionRoutes.ForUser(token.User.Id));
        Assert.Single(list!, s => s.Id == sanction.Id && s.IsActive);

        // 해제 → 같은 리프레시 토큰으로 이어 쓴다
        var lifted = await admin.PostAsJsonAsync("/" + SanctionRoutes.LiftOf(sanction.Id), new LiftSanctionRequest { Reason = "appeal" });
        Assert.Equal(HttpStatusCode.OK, lifted.StatusCode);
        var dto = (await lifted.Content.ReadFromJsonAsync<SanctionDto>())!;
        Assert.False(dto.IsActive);
        Assert.Equal("appeal", dto.LiftReason);
        Assert.NotNull(dto.LiftedBy);

        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().PostAsJsonAsync("/" + AccountRoutes.TokenRefresh, refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync(TestHostRoutes.SecureApi)).StatusCode);

        // 두 번 해제하면 409
        await ProblemAsync(await admin.PostAsJsonAsync("/" + SanctionRoutes.LiftOf(sanction.Id), new LiftSanctionRequest()), HttpStatusCode.Conflict, "account.sanction_already_lifted");
    }

    [Fact]
    public async Task Timed_sanction_ends_by_itself()
    {
        var (admin, _, _) = await LoginAsync("Admin");
        var (player, email, token) = await LoginAsync();

        var sanction = await ApplyAsync(admin, token.User.Id, new ApplySanctionRequest { Reason = "abusive_chat", DurationMinutes = 60 });
        Assert.NotNull(sanction.EndsAtUtc);
        var problem = await ProblemAsync(await TokenAsync(_factory.CreateClient(), email), HttpStatusCode.Forbidden, SanctionProblemFields.Code);
        Assert.Equal(sanction.EndsAtUtc, problem.GetProperty(SanctionProblemFields.EndsAtUtc).GetDateTime());

        _factory.Clock.Offset = TimeSpan.FromMinutes(61);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await TokenAsync(_factory.CreateClient(), email)).StatusCode);
        }
        finally
        {
            _factory.Clock.Offset = TimeSpan.Zero;
        }
    }

    [Fact]
    public async Task Admin_api_requires_the_admin_role_and_validates()
    {
        var (admin, _, _) = await LoginAsync("Admin");
        var (player, _, token) = await LoginAsync();

        // 관리자가 아니면 403 (제재 오류가 아니라 권한 오류)
        Assert.Equal(HttpStatusCode.Forbidden, (await player.PostAsJsonAsync("/" + SanctionRoutes.ForUser(token.User.Id), new ApplySanctionRequest { Reason = "x" })).StatusCode);

        await ProblemAsync(await admin.PostAsJsonAsync("/" + SanctionRoutes.ForUser(token.User.Id), new ApplySanctionRequest { Reason = " " }), HttpStatusCode.BadRequest, "validation");
        await ProblemAsync(await admin.PostAsJsonAsync("/" + SanctionRoutes.ForUser(token.User.Id), new ApplySanctionRequest { Reason = "x", EndsAtUtc = DateTime.UtcNow.AddMinutes(-1) }), HttpStatusCode.BadRequest, "validation");
        await ProblemAsync(await admin.PostAsJsonAsync("/" + SanctionRoutes.ForUser("no-such-user"), new ApplySanctionRequest { Reason = "x" }), HttpStatusCode.NotFound, "account.user_not_found");
        await ProblemAsync(await admin.PostAsJsonAsync("/" + SanctionRoutes.LiftOf(Guid.NewGuid()), new LiftSanctionRequest()), HttpStatusCode.NotFound, "account.sanction_not_found");

        // 아무것도 적용되지 않았다
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync(TestHostRoutes.SecureApi)).StatusCode);
    }

    [Fact]
    public async Task Cookie_login_is_refused_and_logout_still_works()
    {
        var (admin, _, _) = await LoginAsync("Admin");
        var (_, email, token) = await LoginAsync();
        await ApplyAsync(admin, token.User.Id, new ApplySanctionRequest { Reason = "cheating", DurationMinutes = 30 });

        var browser = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var login = await browser.PostAsJsonAsync("/" + AccountRoutes.Login, new LoginRequest { Email = email, Password = Password });
        await ProblemAsync(login, HttpStatusCode.Forbidden, SanctionProblemFields.Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(TestHostRoutes.SecureApi)).StatusCode);   // 쿠키가 남지 않았다
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/" + AccountRoutes.SignOut, null)).StatusCode);
    }
}
