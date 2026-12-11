using System.Net;
using System.Net.Http.Json;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Client.Tests;

/// <summary>NeoClient · 회원 세션을 실제 서버(TestHost)에 붙여 확인한다: 가입·로그인·Me, 오류 매핑, 자동 리프레시, 로그아웃.</summary>
public class NeoClientTests : IClassFixture<ClientHostFactory>
{
    private const string Password = "Passw0rd!";
    private readonly ClientHostFactory _factory;

    public NeoClientTests(ClientHostFactory factory) => _factory = factory;

    private static string NewEmail() => $"client-{Guid.NewGuid():N}@neo.test";

    private static async Task<string> RegisterAsync(NeoClient client, string? email = null)
    {
        email ??= NewEmail();
        var registered = await client.Auth.RegisterAsync(new RegisterRequest { Email = email, Password = Password, DisplayName = "게이머" });
        Assert.True(registered.IsSuccess, registered.ToString());
        return email;
    }

    private async Task<string> RegisterAndLoginAsync(NeoClient client)
    {
        var email = await RegisterAsync(client);
        var login = await client.Auth.LoginAsync(email, Password);
        Assert.True(login.IsSuccess, login.ToString());
        return email;
    }

    [Fact]
    public async Task Register_login_and_me()
    {
        var store = new InspectableTokenStore();
        var (client, handler) = _factory.NewClient(store);
        UserDto? signedIn = null;
        client.Auth.SignedIn += u => signedIn = u;

        var email = await RegisterAsync(client);
        Assert.False(client.Auth.IsSignedIn);

        var login = await client.Auth.LoginAsync(email, Password);
        Assert.True(login.IsSuccess);
        Assert.True(client.Auth.IsSignedIn);
        Assert.Equal(email, signedIn?.Email);
        Assert.NotNull(store.Tokens?.RefreshToken);

        var me = await client.Auth.MeAsync();
        Assert.True(me.IsSuccess, me.ToString());
        Assert.Equal(email, me.Value.Email);
        Assert.Equal("게이머", me.Value.DisplayName);

        // 공통 헤더: Accept-Language · 클라이언트 버전 · Bearer
        var meRequest = handler.Requests.Last(r => r.RequestUri!.AbsolutePath.EndsWith(AccountRoutes.Me, StringComparison.Ordinal));
        Assert.Equal("ko", meRequest.Headers.AcceptLanguage.ToString());
        Assert.Equal("neo-client-tests/1.0", meRequest.Headers.GetValues(NeoClient.ClientVersionHeader).Single());
        Assert.Equal("Bearer", meRequest.Headers.Authorization?.Scheme);

        // 서버의 리프레시 토큰에 기기 이름이 남는다
        var secure = await client.GetAsync<Dictionary<string, string>>(TestHostRoutes.SecureApi);
        Assert.True(secure.IsSuccess, secure.ToString());
        Assert.Equal(email, secure.Value["name"]);
    }

    [Fact]
    public async Task Restore_continues_a_saved_session()
    {
        var store = new InspectableTokenStore();
        var (first, _) = _factory.NewClient(store);
        var email = await RegisterAndLoginAsync(first);

        var (second, _) = _factory.NewClient(store);   // 앱을 다시 켰다
        Assert.True(await second.Auth.RestoreAsync());
        Assert.Equal(email, second.Auth.User?.Email);
        Assert.True((await second.Auth.MeAsync()).IsSuccess);

        var (empty, _) = _factory.NewClient(new InspectableTokenStore());
        Assert.False(await empty.Auth.RestoreAsync());
        var me = await empty.Auth.MeAsync();
        Assert.Equal(ApiErrorCodes.NotSignedIn, me.Error?.Code);
    }

    [Fact]
    public async Task Server_problem_details_map_to_api_error_in_request_language()
    {
        var (client, _) = _factory.NewClient();
        var email = await RegisterAsync(client);

        var wrong = await client.Auth.LoginAsync(email, "wrong-password1");
        Assert.True(wrong.IsFailure);
        Assert.Equal(401, wrong.Error!.Status);
        Assert.Equal("unauthorized", wrong.Error.Code);   // 서버는 계정 존재 여부를 숨기려 일반 401 코드를 쓴다
        Assert.True(wrong.Error.IsUnauthorized);
        Assert.Contains("비밀번호", wrong.Error.Message);
        Assert.False(client.Auth.IsSignedIn);

        client.Language = "en";
        var english = await client.Auth.LoginAsync(email, "wrong-password1");
        Assert.Contains("password", english.Error!.Message, StringComparison.OrdinalIgnoreCase);

        // 검증 400: 필드 오류가 그대로 온다
        var invalid = await client.Auth.RegisterAsync(new RegisterRequest { Email = "", Password = Password });
        Assert.Equal(400, invalid.Error!.Status);
        Assert.Equal("validation", invalid.Error.Code);
        Assert.NotNull(invalid.Error.Field("email"));

        // 중복 409
        var duplicate = await client.Auth.RegisterAsync(new RegisterRequest { Email = email, Password = Password });
        Assert.Equal(409, duplicate.Error!.Status);
        Assert.Equal("account.duplicate", duplicate.Error.Code);
        Assert.NotNull(duplicate.Error.Field("Email"));
    }

    [Fact]
    public async Task If_match_etag_and_412_version_mismatch()
    {
        var (client, handler) = _factory.NewClient();
        await RegisterAndLoginAsync(client);

        var ok = await client.PutAsync<TestPush, TestPush>(TestHostRoutes.Versioned, new TestPush("a", 1), RequestOptions.WithIfMatch(3));
        Assert.True(ok.IsSuccess, ok.ToString());
        Assert.Equal(2, ok.Value.Score);
        Assert.Equal("\"4\"", ok.ETag);
        Assert.Equal(4, ok.Version);
        Assert.Equal("\"3\"", handler.Requests.Last().Headers.IfMatch.ToString());

        var stale = await client.PutAsync<TestPush, TestPush>(TestHostRoutes.Versioned, new TestPush("a", 1), RequestOptions.WithIfMatch(2));
        Assert.True(stale.Error!.IsVersionMismatch);
        Assert.Equal("version_mismatch", stale.Error.Code);

        var malformed = await client.PutAsync<TestPush, TestPush>(TestHostRoutes.Versioned, new TestPush("a", 1), new RequestOptions { IfMatch = "abc" });
        Assert.Equal(400, malformed.Error!.Status);
        Assert.NotNull(malformed.Error.Field("If-Match"));

        // Idempotency-Key 헤더
        var key = RequestOptions.NewIdempotencyKey();
        await client.PutAsync<TestPush, TestPush>(TestHostRoutes.Versioned, new TestPush("a", 1), new RequestOptions { IdempotencyKey = key });
        Assert.Equal(key, handler.Requests.Last().Headers.GetValues(NeoClient.IdempotencyKeyHeader).Single());
    }

    [Fact]
    public async Task Expired_access_token_is_refreshed_before_the_request()
    {
        var store = new InspectableTokenStore();
        var (client, handler) = _factory.NewClient(store);
        var email = await RegisterAsync(client);

        // 서버 시계를 2시간 앞으로 돌려 받은 토큰은 이미 만료 (액세스 60분)
        _factory.Clock.Offset = TimeSpan.FromHours(-2);
        try
        {
            Assert.True((await client.Auth.LoginAsync(email, Password)).IsSuccess);
        }
        finally
        {
            _factory.Clock.Offset = TimeSpan.Zero;
        }

        var before = store.Tokens!.RefreshToken;
        var secure = await client.GetAsync<Dictionary<string, string>>(TestHostRoutes.SecureApi);
        Assert.True(secure.IsSuccess, secure.ToString());
        Assert.Equal(1, client.Auth.RefreshCount);
        Assert.Equal(1, handler.Count(AccountRoutes.TokenRefresh));
        Assert.NotEqual(before, store.Tokens!.RefreshToken);   // 회전된 새 토큰을 저장했다
    }

    [Fact]
    public async Task Concurrent_401s_trigger_a_single_refresh()
    {
        var (client, handler) = _factory.NewClient(clock: () => DateTime.UtcNow.AddHours(-2));   // 기기 시계가 늦어 만료를 모른다
        var email = await RegisterAsync(client);
        _factory.Clock.Offset = TimeSpan.FromHours(-2);
        try
        {
            Assert.True((await client.Auth.LoginAsync(email, Password)).IsSuccess);
        }
        finally
        {
            _factory.Clock.Offset = TimeSpan.Zero;
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.GetAsync<Dictionary<string, string>>(TestHostRoutes.SecureApi)));

        Assert.All(results, r => Assert.True(r.IsSuccess, r.ToString()));
        Assert.Equal(1, handler.Count(AccountRoutes.TokenRefresh));
        Assert.Equal(1, client.Auth.RefreshCount);
        Assert.Equal(16, handler.Count(TestHostRoutes.SecureApi));   // 8개 모두 401 → 갱신 1번 → 8개 재시도
    }

    [Fact]
    public async Task Reused_refresh_token_ends_the_session()
    {
        var store = new InspectableTokenStore();
        var (client, _) = _factory.NewClient(store, clock: () => DateTime.UtcNow.AddHours(2));   // 시계를 앞당겨 매번 미리 갱신하게
        await RegisterAndLoginAsync(client);
        var ended = new List<SessionEndReason>();
        client.Auth.SessionEnded += ended.Add;

        var stolen = store.Tokens!.RefreshToken!;
        Assert.True((await client.Auth.MeAsync()).IsSuccess);   // 갱신(회전) 1회
        Assert.Equal(1, client.Auth.RefreshCount);

        // 공격자가 유예 시간(30초)이 지난 뒤 옛 토큰을 쓴다 → 서버가 같은 로그인의 토큰을 모두 폐기
        var raw = _factory.CreateClient();
        _factory.Clock.Offset = TimeSpan.FromSeconds(31);
        try
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await raw.PostAsJsonAsync("/" + AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = stolen })).StatusCode);
        }
        finally
        {
            _factory.Clock.Offset = TimeSpan.Zero;
        }

        // 정상 클라이언트도 다음 갱신이 거부되어 세션 종료
        var me = await client.Auth.MeAsync();
        Assert.True(me.IsFailure);
        Assert.False(client.Auth.IsSignedIn);
        Assert.Null(store.Tokens);
        Assert.Equal([SessionEndReason.Expired], ended);
    }

    [Fact]
    public async Task Logout_revokes_the_refresh_token()
    {
        var store = new InspectableTokenStore();
        var (client, _) = _factory.NewClient(store);
        await RegisterAndLoginAsync(client);
        var refreshToken = store.Tokens!.RefreshToken!;
        var ended = new List<SessionEndReason>();
        client.Auth.SessionEnded += ended.Add;

        await client.Auth.LogoutAsync();

        Assert.False(client.Auth.IsSignedIn);
        Assert.Null(store.Tokens);
        Assert.Equal([SessionEndReason.SignedOut], ended);
        var raw = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await raw.PostAsJsonAsync("/" + AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = refreshToken })).StatusCode);

        // 로그아웃 뒤 보호된 API 는 401 (토큰 없음)
        var secure = await client.GetAsync<Dictionary<string, string>>(TestHostRoutes.SecureApi);
        Assert.Equal(401, secure.Error!.Status);
    }

    [Fact]
    public async Task Network_error_and_timeout_become_api_errors()
    {
        using var offline = new NeoClient(new NeoClientOptions { BaseUrl = new Uri("http://127.0.0.1:1/"), Language = "en", Timeout = TimeSpan.FromSeconds(10) });
        var unreachable = await offline.GetAsync<string>("api/anything");
        Assert.Equal(ApiErrorCodes.NetworkError, unreachable.Error!.Code);
        Assert.Equal(0, unreachable.Error.Status);
        Assert.True(unreachable.Error.IsNetworkError);
        Assert.Contains("network", unreachable.Error.Message);

        var (slow, handler) = _factory.NewClient();
        slow.Options.Timeout = TimeSpan.FromMilliseconds(200);
        handler.Delay = TimeSpan.FromSeconds(2);
        var timedOut = await slow.GetAsync<string>(TestHostRoutes.SecureApi);
        Assert.Equal(ApiErrorCodes.Timeout, timedOut.Error!.Code);

        // 호출자가 취소하면 예외 (시간 초과와 구분)
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.GetAsync<string>(TestHostRoutes.SecureApi, cancellationToken: cts.Token));
    }
}

/// <summary>서버 없이 확인하는 작은 규칙들.</summary>
public class ClientUnitTests
{
    [Theory]
    [InlineData("\"42\"", 42L)]
    [InlineData("W/\"7\"", 7L)]
    [InlineData("42", null)]
    [InlineData("\"x\"", null)]
    [InlineData(null, null)]
    public void ETag_parse(string? etag, long? expected) => Assert.Equal(expected, NeoETag.Parse(etag));

    [Fact]
    public void IfMatch_format() => Assert.Equal("\"12\"", NeoETag.IfMatch(12));

    [Fact]
    public void Stored_tokens_round_trip_as_json()
    {
        var tokens = new StoredTokens
        {
            AccessToken = "a",
            AccessExpiresAtUtc = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            RefreshToken = "r",
            User = new UserDto("id", "e@neo.test", "이름", ["Admin"]),
        };
        var back = StoredTokens.FromJson(tokens.ToJson())!;
        Assert.Equal("a", back.AccessToken);
        Assert.Equal("r", back.RefreshToken);
        Assert.Equal("이름", back.User!.DisplayName);
        Assert.Equal(["Admin"], back.User.Roles);
        Assert.Null(StoredTokens.FromJson("{broken"));
    }

    [Fact]
    public async Task Synchronization_context_dispatcher_posts_to_the_captured_context()
    {
        var context = new RecordingContext();
        var dispatcher = new SynchronizationContextDispatcher(context);
        var ran = false;
        await Task.Run(() => dispatcher.Post(() => ran = true));
        Assert.Equal(1, context.Posts);
        Assert.True(ran);
    }

    private sealed class RecordingContext : SynchronizationContext
    {
        public int Posts { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            Posts++;
            d(state);
        }
    }
}
