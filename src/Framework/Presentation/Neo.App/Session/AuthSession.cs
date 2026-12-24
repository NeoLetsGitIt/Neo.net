using Neo.Core.Abstractions;
using Neo.Network.Http;

namespace Neo.App.Session;

/// <summary>로그인 · 갱신으로 받은 토큰과 사용자.</summary>
public sealed record AuthTokens(string AccessToken, DateTime ExpiresAtUtc, string? UserId = null, string? UserName = null)
{
    /// <summary>액세스 토큰을 갱신하는 데 쓴다. 한 번 쓰면 바뀐다(회전). 서버가 주지 않으면 null — 만료되면 다시 로그인해야 한다.</summary>
    public string? RefreshToken { get; init; }

    public DateTime? RefreshExpiresAtUtc { get; init; }

    // 로그에 실수로 남지 않게 토큰 값은 뺀다
    public override string ToString() => $"AuthTokens {{ UserId = {UserId}, ExpiresAtUtc = {ExpiresAtUtc:O} }}";
}

/// <summary>갱신 결과. Tokens 가 null 이고 Rejected 가 false 면 일시적인 실패(네트워크 등) — 세션을 유지한다.</summary>
public sealed record TokenRefreshResult(AuthTokens? Tokens, bool Rejected = false);

/// <summary>리프레시 토큰으로 새 토큰을 받는다. 기본 구현은 Neo.App.Account 의 AddNeoAppAccount 가 등록한다.</summary>
public interface IAccessTokenRefresher
{
    Task<TokenRefreshResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default);

    /// <summary>로그아웃한 기기의 리프레시 토큰을 서버에서 폐기한다. 실패해도 예외를 던지지 않는다.</summary>
    Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default);
}

/// <summary>
/// 앱의 로그인 세션. ITokenProvider 를 구현하므로 AddNeoApiClient(UseBearerToken=true) 와 함께 쓰면
/// API 호출에 자동으로 토큰이 붙고, 만료가 가까우면 갱신된다.
/// </summary>
public interface IAuthSession : ITokenProvider
{
    bool IsAuthenticated { get; }

    string? UserId { get; }

    string? UserName { get; }

    /// <summary>액세스 토큰의 만료 시각.</summary>
    DateTime? ExpiresAtUtc { get; }

    /// <summary>로그인 · 로그아웃 · 세션 만료. 만료는 API 호출 중(백그라운드 스레드)에 알려질 수 있다.</summary>
    event EventHandler? Changed;

    void SignIn(string accessToken, DateTime expiresAtUtc, string? userId = null, string? userName = null);

    /// <summary>리프레시 토큰까지 넣어 로그인한다 — 액세스 토큰이 만료돼도 이어서 쓴다.</summary>
    void SignIn(AuthTokens tokens) => SignIn(tokens.AccessToken, tokens.ExpiresAtUtc, tokens.UserId, tokens.UserName);

    void SignOut();
}

/// <summary>
/// 기본 세션 (메모리에만 둔다 — 앱을 다시 켜면 다시 로그인).
/// - 만료가 가까우면 요청 전에, 서버가 401 이면 요청 후에 갱신한다. 동시에 여러 요청이 와도 갱신은 한 번이다
/// - 서버가 갱신을 거부하면 로그아웃 상태가 되고 Changed 를 알린다. 네트워크 오류로 갱신하지 못하면 세션을 유지한다
/// </summary>
public sealed class AuthSession : IAuthSession
{
    private static readonly TimeSpan RefreshBeforeExpiry = TimeSpan.FromMinutes(1);

    private readonly object _sync = new();
    private readonly IAccessTokenRefresher? _refresher;
    private readonly IClock _clock;
    private AuthTokens? _tokens;
    private Task<string?>? _refreshing;

    public AuthSession(IAccessTokenRefresher? refresher = null, IClock? clock = null)
    {
        _refresher = refresher;
        _clock = clock ?? new SystemClock();
    }

    public bool IsAuthenticated => Current is { } tokens && (tokens.ExpiresAtUtc > _clock.UtcNow || CanRefresh(tokens));

    public string? UserId => Current?.UserId;

    public string? UserName => Current?.UserName;

    public DateTime? ExpiresAtUtc => Current?.ExpiresAtUtc;

    public event EventHandler? Changed;

    private AuthTokens? Current
    {
        get
        {
            lock (_sync) return _tokens;
        }
    }

    public void SignIn(string accessToken, DateTime expiresAtUtc, string? userId = null, string? userName = null)
        => SignIn(new AuthTokens(accessToken, expiresAtUtc, userId, userName));

    public void SignIn(AuthTokens tokens)
    {
        lock (_sync)
        {
            _tokens = tokens;
            _refreshing = null; // 이전 로그인의 갱신 결과는 버린다
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SignOut()
    {
        string? refreshToken;
        lock (_sync)
        {
            refreshToken = _tokens?.RefreshToken;
            _tokens = null;
            _refreshing = null;
        }

        if (refreshToken is not null && _refresher is not null) _ = _refresher.RevokeAsync(refreshToken);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        if (Current is not { } tokens) return null;

        var now = _clock.UtcNow;
        if (CanRefresh(tokens) && tokens.ExpiresAtUtc - now <= RefreshBeforeExpiry)
        {
            var renewed = await RefreshAsync(tokens, cancellationToken).ConfigureAwait(false);
            if (renewed is not null) return renewed;
            tokens = Current; // 거부됐으면 null, 네트워크 오류면 그대로
        }

        return tokens is not null && tokens.ExpiresAtUtc > now ? tokens.AccessToken : null;
    }

    public async ValueTask<string?> RenewAccessTokenAsync(string rejectedToken, CancellationToken cancellationToken = default)
    {
        if (Current is not { } tokens) return null;
        if (!string.Equals(tokens.AccessToken, rejectedToken, StringComparison.Ordinal)) return tokens.AccessToken; // 그사이 갱신됐다
        return CanRefresh(tokens) ? await RefreshAsync(tokens, cancellationToken).ConfigureAwait(false) : null;
    }

    private bool CanRefresh(AuthTokens tokens)
        => _refresher is not null && tokens.RefreshToken is not null && (tokens.RefreshExpiresAtUtc is null || tokens.RefreshExpiresAtUtc > _clock.UtcNow);

    // 갱신은 하나만 돌리고 모두가 같은 결과를 기다린다. 한 호출자의 취소로 갱신을 끊지 않는다.
    private Task<string?> RefreshAsync(AuthTokens basedOn, CancellationToken cancellationToken)
    {
        TaskCompletionSource<string?> source;
        lock (_sync)
        {
            if (!ReferenceEquals(_tokens, basedOn)) return Task.FromResult(_tokens?.AccessToken);
            if (_refreshing is not null) return _refreshing.WaitAsync(cancellationToken);
            source = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _refreshing = source.Task;
        }

        _ = RunRefreshAsync(basedOn, source);
        return source.Task.WaitAsync(cancellationToken);
    }

    private async Task RunRefreshAsync(AuthTokens basedOn, TaskCompletionSource<string?> source)
    {
        TokenRefreshResult result;
        try
        {
            result = await _refresher!.RefreshAsync(basedOn.RefreshToken!).ConfigureAwait(false);
        }
        catch (Exception)
        {
            result = new TokenRefreshResult(null); // 일시적인 실패로 보고 다음 요청에서 다시 한다
        }

        bool stillCurrent;
        lock (_sync)
        {
            stillCurrent = ReferenceEquals(_tokens, basedOn);
            if (stillCurrent)
            {
                if (result.Tokens is not null) _tokens = result.Tokens;
                else if (result.Rejected) _tokens = null;
                _refreshing = null;
            }
        }

        // 갱신하는 사이 로그아웃했으면 새로 받은 토큰도 폐기한다
        if (!stillCurrent && result.Tokens?.RefreshToken is { } orphan) _ = _refresher!.RevokeAsync(orphan);

        source.SetResult(stillCurrent ? result.Tokens?.AccessToken : null);
        if (stillCurrent && result is { Tokens: null, Rejected: true }) Changed?.Invoke(this, EventArgs.Empty);
    }
}
