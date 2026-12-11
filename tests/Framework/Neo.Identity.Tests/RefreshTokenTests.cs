using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Core.Abstractions;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Identity.Tests;

/// <summary>테스트가 움직이는 시계 (서버의 IClock). 기본은 실제 시각.</summary>
public sealed class AdjustableClock : IClock
{
    public TimeSpan Offset { get; set; }

    public DateTime UtcNow => DateTime.UtcNow + Offset;
}

/// <summary>리프레시 토큰 서버 테스트용 호스트: 시계를 바꿀 수 있다.</summary>
public sealed class RefreshTokenFactory : WebApplicationFactory<Program>
{
    public AdjustableClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:DatabaseName", "neo-refresh-" + Guid.NewGuid().ToString("N"));
        builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<IClock>(Clock)));
    }
}

/// <summary>리프레시 토큰: 발급 · 회전 · 재사용 감지(가족 폐기) · 폐기 · 보안 스탬프 · 만료 · 잠금/삭제 사용자.</summary>
public class RefreshTokenTests : IClassFixture<RefreshTokenFactory>
{
    private const string Password = "Passw0rd!";
    private readonly RefreshTokenFactory _factory;

    public RefreshTokenTests(RefreshTokenFactory factory) => _factory = factory;

    private async Task<(HttpClient Client, string Email, TokenResponse Token)> LoginAsync(string? deviceName = null)
    {
        var client = _factory.CreateClient();
        var email = $"refresh-{Guid.NewGuid():N}@neo.test";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password })).StatusCode);
        var response = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password, DeviceName = deviceName });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (client, email, (await response.Content.ReadFromJsonAsync<TokenResponse>())!);
    }

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client, string refreshToken)
        => client.PostAsJsonAsync("/" + AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = refreshToken });

    private static async Task<TokenResponse> RefreshOkAsync(HttpClient client, string refreshToken)
    {
        var response = await RefreshAsync(client, refreshToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    private async Task<T> Scoped<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private async Task Scoped(Func<IServiceProvider, Task> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider);
    }

    [Fact]
    public async Task Token_response_has_refresh_token_and_refresh_rotates_it()
    {
        var (client, _, token) = await LoginAsync("Pixel 9 · Unity");
        Assert.False(string.IsNullOrEmpty(token.RefreshToken));
        Assert.True(token.RefreshExpiresAtUtc > DateTime.UtcNow.AddDays(29));

        var next = await RefreshOkAsync(client, token.RefreshToken!);
        Assert.NotEqual(token.RefreshToken, next.RefreshToken);
        Assert.NotEqual(token.AccessToken, next.AccessToken);
        Assert.Equal(token.User.Id, next.User.Id);

        // 새 액세스 토큰으로 API 호출
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", next.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(TestHostRoutes.SecureApi)).StatusCode);

        // 저장소에는 해시만, 기기 이름은 사슬을 따라 이어진다
        var stored = await Scoped(sp => sp.GetRequiredService<TestHostDbContext>().RefreshTokens.Where(t => t.UserId == token.User.Id).ToListAsync());
        Assert.Equal(2, stored.Count);
        Assert.All(stored, t => Assert.Equal("Pixel 9 · Unity", t.DeviceName));
        Assert.DoesNotContain(stored, t => t.TokenHash == token.RefreshToken || t.TokenHash == next.RefreshToken);
        Assert.Contains(stored, t => t.TokenHash == RefreshTokenValues.Hash(next.RefreshToken!) && t.RevokedAtUtc is null);
        var old = stored.Single(t => t.TokenHash == RefreshTokenValues.Hash(token.RefreshToken!));
        Assert.Equal(RefreshTokenValues.Rotated, old.RevokedReason);
        Assert.Equal(stored.Single(t => t.RevokedAtUtc is null).Id, old.ReplacedByTokenId);
        Assert.Single(stored.Select(t => t.FamilyId).Distinct());
    }

    [Fact]
    public async Task Reusing_a_rotated_token_revokes_the_whole_family()
    {
        var (client, _, first) = await LoginAsync();
        var second = await RefreshOkAsync(client, first.RefreshToken!);

        // 옛 토큰 재사용 → 거부 + 같은 로그인의 토큰 전부 폐기
        await AssertProblemAsync(await RefreshAsync(client, first.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        await AssertProblemAsync(await RefreshAsync(client, second.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);

        // 다른 로그인(다른 기기)은 영향 없음은 아래 테스트가 본다. 여기서는 폐기 이유만 확인
        var reasons = await Scoped(sp => sp.GetRequiredService<TestHostDbContext>().RefreshTokens
            .Where(t => t.UserId == first.User.Id).Select(t => t.RevokedReason).ToListAsync());
        Assert.Equal(new[] { RefreshTokenValues.Reuse, RefreshTokenValues.Rotated }, reasons.Order().ToArray());
    }

    [Fact]
    public async Task Revoke_logs_out_only_this_device()
    {
        var (client, email, phone) = await LoginAsync("phone");
        var tablet = (await (await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password, DeviceName = "tablet" }))
            .Content.ReadFromJsonAsync<TokenResponse>())!;

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/" + AccountRoutes.TokenRevoke, new RefreshTokenRequest { RefreshToken = phone.RefreshToken! })).StatusCode);
        await AssertProblemAsync(await RefreshAsync(client, phone.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        await RefreshOkAsync(client, tablet.RefreshToken!);

        // 없는 토큰·빈 값도 204 (토큰 존재 여부를 알리지 않는다)
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/" + AccountRoutes.TokenRevoke, new RefreshTokenRequest { RefreshToken = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/" + AccountRoutes.TokenRevoke, new RefreshTokenRequest())).StatusCode);
    }

    [Fact]
    public async Task Unknown_or_empty_refresh_token_is_401()
    {
        var client = _factory.CreateClient();
        await AssertProblemAsync(await RefreshAsync(client, "not-a-token"), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        await AssertProblemAsync(await RefreshAsync(client, ""), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
    }

    [Fact]
    public async Task Password_change_invalidates_refresh_tokens()
    {
        var (client, _, token) = await LoginAsync();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        var changed = await client.PostAsJsonAsync("/" + AccountRoutes.ChangePassword, new ChangePasswordRequest { CurrentPassword = Password, NewPassword = "N3wPassword!" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        await AssertProblemAsync(await RefreshAsync(client, token.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        Assert.Equal(RefreshTokenValues.StampChanged, await Scoped(sp => sp.GetRequiredService<TestHostDbContext>().RefreshTokens
            .Where(t => t.UserId == token.User.Id).Select(t => t.RevokedReason).SingleAsync()));
    }

    [Fact]
    public async Task Expired_refresh_token_is_rejected()
    {
        var (client, _, token) = await LoginAsync();
        _factory.Clock.Offset = TimeSpan.FromDays(31);
        try
        {
            await AssertProblemAsync(await RefreshAsync(client, token.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        }
        finally
        {
            _factory.Clock.Offset = TimeSpan.Zero;
        }
    }

    [Fact]
    public async Task Locked_out_or_deleted_user_cannot_refresh()
    {
        var (client, _, locked) = await LoginAsync();
        await Scoped(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<NeoUser>>();
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(locked.User.Id))!, DateTimeOffset.UtcNow.AddHours(1));
        });
        await AssertProblemAsync(await RefreshAsync(client, locked.RefreshToken!), HttpStatusCode.Forbidden, "account.locked_out");

        var (_, _, deleted) = await LoginAsync();
        await Scoped(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<NeoUser>>();
            await users.DeleteAsync((await users.FindByIdAsync(deleted.User.Id))!);
        });
        await AssertProblemAsync(await RefreshAsync(client, deleted.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
    }

    [Fact]
    public async Task Concurrent_refresh_with_the_same_token_succeeds_once()
    {
        var (client, _, token) = await LoginAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RefreshAsync(client, token.RefreshToken!)));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
    }

    [Fact]
    public void Token_values_are_random_and_hashed_as_sha256_hex()
    {
        var a = RefreshTokenValues.Create();
        var b = RefreshTokenValues.Create();
        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);
        Assert.Matches("^[0-9a-f]{64}$", RefreshTokenValues.Hash(a));
        Assert.Equal(RefreshTokenValues.Hash(a), RefreshTokenValues.Hash(a));
    }
}
