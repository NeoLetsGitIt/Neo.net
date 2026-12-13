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

        // 유예 시간(기본 30초)이 지난 뒤 옛 토큰 재사용 → 거부 + 같은 로그인의 토큰 전부 폐기
        _factory.Clock.Offset = TimeSpan.FromSeconds(31);
        try
        {
            await AssertProblemAsync(await RefreshAsync(client, first.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        }
        finally
        {
            _factory.Clock.Offset = TimeSpan.Zero;
        }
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
    public async Task Concurrent_refresh_with_the_same_token_leaves_exactly_one_live_token()
    {
        // 같은 토큰으로 동시에 5번: 조건부 UPDATE 로 회전이 겹치지 않는다. 먼저 회전된 뒤 도착한 요청은 유예 시간 안의 재요청으로 처리될 수 있지만,
        // 어떤 순서든 family 에 살아 있는 토큰은 하나뿐이고 재사용으로 오인해 family 를 폐기하지 않는다.
        var (client, _, token) = await LoginAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RefreshAsync(client, token.RefreshToken!)));
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized, r.StatusCode.ToString()));

        var issued = new List<string>();
        foreach (var r in responses.Where(r => r.StatusCode == HttpStatusCode.OK))
            issued.Add((await r.Content.ReadFromJsonAsync<TokenResponse>())!.RefreshToken!);
        var stored = await Scoped(sp => sp.GetRequiredService<TestHostDbContext>().RefreshTokens.Where(t => t.UserId == token.User.Id).ToListAsync());
        var live = Assert.Single(stored, t => t.RevokedAtUtc is null);
        Assert.Contains(live.TokenHash, issued.Select(RefreshTokenValues.Hash));
        Assert.DoesNotContain(stored, t => t.RevokedReason == RefreshTokenValues.Reuse);
    }

    [Fact]
    public async Task Old_token_arriving_while_its_rotation_is_still_in_flight_is_not_reuse()
    {
        // 회전은 두 단계다: 옛 토큰을 폐기하며 후속 Id 를 적고(TryRevoke) → 후속 토큰을 저장한다(Issue).
        // 그 사이에 같은 옛 토큰이 오면 후속 토큰을 찾지 못한다. 이것을 재사용으로 보고 family 를 폐기하면, 그 직전에 저장된
        // 후속 토큰까지 지워 살아 있는 토큰이 하나도 남지 않는다 (동시 갱신 테스트가 CI 에서 가끔 실패한 원인).
        // 여기서는 그 순서를 그대로 만든다: 두 번째 요청이 후속 토큰을 못 찾은 바로 뒤에 첫 회전이 후속 토큰을 저장한다.
        var hook = new InFlightRotationHook();
        using var host = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton(hook);
            services.Replace(ServiceDescriptor.Scoped<IRefreshTokenStore, InFlightRotationStore>());
        }));
        var client = host.CreateClient();
        var email = $"refresh-{Guid.NewGuid():N}@neo.test";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password })).StatusCode);
        var login = await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password });
        var token = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;

        async Task<T> InHost<T>(Func<IServiceProvider, Task<T>> action)
        {
            await using var scope = host.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider);
        }

        // 첫 요청의 1단계(폐기 + 후속 Id 기록)까지만 진행된 상태
        var current = (await InHost(sp => sp.GetRequiredService<IRefreshTokenStore>().FindByHashAsync(RefreshTokenValues.Hash(token.RefreshToken!))))!;
        var successorId = Guid.NewGuid();
        Assert.True(await InHost(sp => sp.GetRequiredService<IRefreshTokenStore>().TryRevokeAsync(current.Id, _factory.Clock.UtcNow, RefreshTokenValues.Rotated, successorId)));
        hook.OnMiss = (id, sp) => id == successorId
            ? sp.GetRequiredService<IRefreshTokenStore>().AddAsync(new NeoRefreshToken
            {
                Id = successorId,
                UserId = current.UserId,
                TokenHash = RefreshTokenValues.Hash(RefreshTokenValues.Create()),
                FamilyId = current.FamilyId,
                SecurityStamp = current.SecurityStamp,
                CreatedAtUtc = _factory.Clock.UtcNow,
                ExpiresAtUtc = _factory.Clock.UtcNow.AddDays(1),
            })
            : Task.CompletedTask;

        // 두 번째 요청: 실패는 하지만(새 쌍을 줄 후속 토큰을 아직 못 봤다) family 를 폐기하지 않는다
        await AssertProblemAsync(await RefreshAsync(client, token.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);

        var stored = await InHost(sp => sp.GetRequiredService<TestHostDbContext>().RefreshTokens.Where(t => t.UserId == token.User.Id).ToListAsync());
        Assert.Equal(successorId, Assert.Single(stored, t => t.RevokedAtUtc is null).Id);
        Assert.DoesNotContain(stored, t => t.RevokedReason == RefreshTokenValues.Reuse);
    }

    [Fact]
    public async Task Retry_within_grace_after_a_lost_response_gets_a_new_pair()
    {
        var (client, _, first) = await LoginAsync();
        var lost = await RefreshOkAsync(client, first.RefreshToken!);   // 서버는 회전했지만 클라이언트가 응답을 못 받았다
        var retried = await RefreshOkAsync(client, first.RefreshToken!); // 같은 옛 토큰으로 재시도 (유예 안) → 새 쌍

        Assert.NotEqual(lost.RefreshToken, retried.RefreshToken);
        var stored = await Scoped(sp => sp.GetRequiredService<TestHostDbContext>().RefreshTokens.Where(t => t.UserId == first.User.Id).ToListAsync());
        var live = Assert.Single(stored, t => t.RevokedAtUtc is null);   // 응답을 잃은 후속 토큰은 폐기, 살아 있는 토큰은 하나
        Assert.Equal(RefreshTokenValues.Hash(retried.RefreshToken!), live.TokenHash);
        Assert.Single(stored.Select(t => t.FamilyId).Distinct());
        Assert.DoesNotContain(stored, t => t.RevokedReason == RefreshTokenValues.Reuse);

        // 새 토큰으로 계속 갱신된다
        var next = await RefreshOkAsync(client, retried.RefreshToken!);

        // 유예가 지난 뒤 옛 토큰이 오면 그때는 재사용 → family 폐기
        _factory.Clock.Offset = TimeSpan.FromSeconds(31);
        try
        {
            await AssertProblemAsync(await RefreshAsync(client, first.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
            await AssertProblemAsync(await RefreshAsync(client, next.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        }
        finally
        {
            _factory.Clock.Offset = TimeSpan.Zero;
        }
    }

    [Fact]
    public async Task Repeated_retries_of_the_same_old_token_within_grace_are_not_reuse()
    {
        // 같은 옛 토큰으로 유예 안에 세 번: 두 번째가 후속 토큰을 대신 회전(retried)한 뒤 세 번째가 오면 그 다음 후속 토큰을 따라간다.
        // 전에는 세 번째가 "후속 토큰이 이미 쓰였다"(재사용)로 보여 family 를 폐기했다 — 동시 갱신에서 살아 있는 토큰이 0 개가 된 두 번째 원인.
        var (client, _, first) = await LoginAsync();
        await RefreshOkAsync(client, first.RefreshToken!);
        await RefreshOkAsync(client, first.RefreshToken!);
        var third = await RefreshOkAsync(client, first.RefreshToken!);

        var stored = await Scoped(sp => sp.GetRequiredService<TestHostDbContext>().RefreshTokens.Where(t => t.UserId == first.User.Id).ToListAsync());
        Assert.Equal(RefreshTokenValues.Hash(third.RefreshToken!), Assert.Single(stored, t => t.RevokedAtUtc is null).TokenHash);
        Assert.DoesNotContain(stored, t => t.RevokedReason == RefreshTokenValues.Reuse);
        await RefreshOkAsync(client, third.RefreshToken!);
    }

    [Fact]
    public async Task Reuse_after_the_successor_was_used_revokes_the_family_even_within_grace()
    {
        var (client, _, first) = await LoginAsync();
        var second = await RefreshOkAsync(client, first.RefreshToken!);
        var third = await RefreshOkAsync(client, second.RefreshToken!);   // 후속 토큰이 이미 쓰였다 = 정상 클라이언트는 응답을 받았다

        await AssertProblemAsync(await RefreshAsync(client, first.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        await AssertProblemAsync(await RefreshAsync(client, third.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
    }

    [Fact]
    public async Task Grace_zero_revokes_the_family_immediately()
    {
        using var strict = _factory.WithWebHostBuilder(b => b.UseSetting("Neo:Jwt:RefreshReuseGraceSeconds", "0"));
        var client = strict.CreateClient();
        var email = $"strict-{Guid.NewGuid():N}@neo.test";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password })).StatusCode);
        var first = (await (await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password })).Content.ReadFromJsonAsync<TokenResponse>())!;
        var second = await RefreshOkAsync(client, first.RefreshToken!);

        await AssertProblemAsync(await RefreshAsync(client, first.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
        await AssertProblemAsync(await RefreshAsync(client, second.RefreshToken!), HttpStatusCode.Unauthorized, AccountErrors.RefreshInvalidCode);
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

/// <summary>후속 토큰을 찾지 못한 바로 뒤에 끼어들 작업 (다른 요청의 회전이 그 사이에 끝나는 상황).</summary>
public sealed class InFlightRotationHook
{
    public Func<Guid, IServiceProvider, Task>? OnMiss { get; set; }
}

/// <summary>FindByIdAsync 가 못 찾으면 <see cref="InFlightRotationHook"/> 을 실행하고 그래도 null 을 돌려주는 저장소.</summary>
public sealed class InFlightRotationStore(TestHostDbContext db, InFlightRotationHook hook, IServiceProvider services) : IRefreshTokenStore
{
    private readonly EfRefreshTokenStore<TestHostDbContext> _inner = new(db);

    public Task AddAsync(NeoRefreshToken token, CancellationToken cancellationToken = default) => _inner.AddAsync(token, cancellationToken);

    public Task<NeoRefreshToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default) => _inner.FindByHashAsync(tokenHash, cancellationToken);

    public async Task<NeoRefreshToken?> FindByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var found = await _inner.FindByIdAsync(id, cancellationToken);
        if (found is null && hook.OnMiss is { } onMiss)
        {
            hook.OnMiss = null;
            await using var scope = services.CreateAsyncScope();
            await onMiss(id, scope.ServiceProvider);
        }

        return found;
    }

    public Task<bool> TryRevokeAsync(Guid id, DateTime nowUtc, string reason, Guid? replacedBy = null, CancellationToken cancellationToken = default)
        => _inner.TryRevokeAsync(id, nowUtc, reason, replacedBy, cancellationToken);

    public Task<int> RevokeFamilyAsync(Guid familyId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default)
        => _inner.RevokeFamilyAsync(familyId, nowUtc, reason, cancellationToken);

    public Task<int> RevokeAllForUserAsync(string userId, DateTime nowUtc, string reason, CancellationToken cancellationToken = default)
        => _inner.RevokeAllForUserAsync(userId, nowUtc, reason, cancellationToken);
}
