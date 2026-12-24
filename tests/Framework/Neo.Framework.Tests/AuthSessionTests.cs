using System.Net;
using System.Net.Http.Json;
using Neo.App.Session;
using Neo.Network.Http;
using Neo.Testing;

namespace Neo.Framework.Tests;

/// <summary>앱 세션의 토큰 갱신 (서버와 함께 도는 확인은 Neo.Identity.Tests 의 소셜 로그인 테스트).</summary>
public class AuthSessionTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeRefresher _refresher = new();
    private readonly AuthSession _session;

    public AuthSessionTests()
    {
        _session = new AuthSession(_refresher, _clock);
        _refresher.Next = n => new TokenRefreshResult(Tokens("access-" + n, "refresh-" + n));
        _session.SignIn(Tokens("access-0", "refresh-0"));
    }

    private AuthTokens Tokens(string access, string? refresh)
        => new(access, _clock.UtcNow.AddHours(1), "u1", "Neo") { RefreshToken = refresh, RefreshExpiresAtUtc = _clock.UtcNow.AddDays(30) };

    private sealed class FakeRefresher : IAccessTokenRefresher
    {
        private int _calls;

        public Func<int, TokenRefreshResult> Next { get; set; } = _ => new TokenRefreshResult(null);

        public TaskCompletionSource? Gate { get; set; }

        public List<string> Used { get; } = new();

        public List<string> Revoked { get; } = new();

        public async Task<TokenRefreshResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            lock (Used) Used.Add(refreshToken);
            if (Gate is { } gate) await gate.Task;
            return Next(Interlocked.Increment(ref _calls));
        }

        public Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            lock (Revoked) Revoked.Add(refreshToken);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Token_is_reused_until_expiry_then_refreshed_once_for_concurrent_requests()
    {
        Assert.Equal("access-0", await _session.GetAccessTokenAsync());
        Assert.Empty(_refresher.Used);

        _clock.Advance(TimeSpan.FromMinutes(59.5));
        _refresher.Gate = new TaskCompletionSource();
        var requests = Enumerable.Range(0, 20).Select(_ => _session.GetAccessTokenAsync().AsTask()).ToArray();
        _refresher.Gate.SetResult();

        Assert.All(await Task.WhenAll(requests), t => Assert.Equal("access-1", t));
        Assert.Equal(["refresh-0"], _refresher.Used);

        _clock.Advance(TimeSpan.FromHours(2)); // 바뀐 리프레시 토큰으로 다시 갱신한다
        Assert.Equal("access-2", await _session.GetAccessTokenAsync());
        Assert.Equal(["refresh-0", "refresh-1"], _refresher.Used);
        Assert.Equal("u1", _session.UserId);
    }

    [Fact]
    public async Task Rejected_refresh_ends_the_session_but_a_network_failure_keeps_it()
    {
        var changed = 0;
        _session.Changed += (_, _) => changed++;
        _clock.Advance(TimeSpan.FromHours(2));

        _refresher.Next = _ => new TokenRefreshResult(null);
        Assert.Null(await _session.GetAccessTokenAsync());
        Assert.True(_session.IsAuthenticated);
        Assert.Equal(0, changed);

        _refresher.Next = _ => new TokenRefreshResult(null, Rejected: true);
        Assert.Null(await _session.GetAccessTokenAsync());
        Assert.False(_session.IsAuthenticated);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Sign_out_revokes_the_token_and_drops_a_refresh_in_progress()
    {
        _clock.Advance(TimeSpan.FromHours(2));
        _refresher.Gate = new TaskCompletionSource();
        var waiting = _session.GetAccessTokenAsync().AsTask();
        _session.SignOut();
        _refresher.Gate.SetResult();

        Assert.Null(await waiting);
        Assert.False(_session.IsAuthenticated);
        Assert.Equal(["refresh-0", "refresh-1"], _refresher.Revoked);
    }

    [Fact]
    public async Task Without_a_refresh_token_the_session_ends_at_expiry()
    {
        _session.SignIn("only-access", _clock.UtcNow.AddHours(1));
        Assert.True(_session.IsAuthenticated);
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.False(_session.IsAuthenticated);
        Assert.Null(await _session.GetAccessTokenAsync());
        Assert.Empty(_refresher.Used);
    }

    private sealed class TokenServer : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Headers.Authorization?.Parameter} {body}");
            return new HttpResponseMessage(request.Headers.Authorization?.Parameter == "access-0" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Unauthorized_request_is_sent_again_with_a_new_token()
    {
        var server = new TokenServer();
        using var http = new HttpClient(new BearerTokenHandler(_session) { InnerHandler = server }) { BaseAddress = new Uri("http://test/") };

        var response = await http.PostAsync("items", JsonContent.Create(7));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["access-0 7", "access-1 7"], server.Requests);
    }

    [Fact]
    public async Task Unauthorized_is_returned_when_the_body_cannot_be_read_again()
    {
        var server = new TokenServer();
        using var http = new HttpClient(new BearerTokenHandler(_session) { InnerHandler = server }) { BaseAddress = new Uri("http://test/") };

        var response = await http.PostAsync("items", new StreamContent(new MemoryStream([1])));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Single(server.Requests);
    }
}
