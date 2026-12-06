using Neo.Network.Http;

namespace Neo.App.Session;

/// <summary>
/// 앱의 로그인 세션. ITokenProvider 를 구현하므로 AddNeoApiClient(UseBearerToken=true) 와 함께 쓰면
/// API 호출에 자동으로 토큰이 붙는다.
/// </summary>
public interface IAuthSession : ITokenProvider
{
    bool IsAuthenticated { get; }

    string? UserId { get; }

    string? UserName { get; }

    DateTime? ExpiresAtUtc { get; }

    event EventHandler? Changed;

    void SignIn(string accessToken, DateTime expiresAtUtc, string? userId = null, string? userName = null);

    void SignOut();
}

public sealed class AuthSession : IAuthSession
{
    private readonly object _sync = new();
    private string? _accessToken;

    public bool IsAuthenticated
    {
        get
        {
            lock (_sync) return _accessToken is not null && (ExpiresAtUtc is null || ExpiresAtUtc > DateTime.UtcNow);
        }
    }

    public string? UserId { get; private set; }

    public string? UserName { get; private set; }

    public DateTime? ExpiresAtUtc { get; private set; }

    public event EventHandler? Changed;

    public void SignIn(string accessToken, DateTime expiresAtUtc, string? userId = null, string? userName = null)
    {
        lock (_sync)
        {
            _accessToken = accessToken;
            ExpiresAtUtc = expiresAtUtc;
            UserId = userId;
            UserName = userName;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SignOut()
    {
        lock (_sync)
        {
            _accessToken = null;
            ExpiresAtUtc = null;
            UserId = null;
            UserName = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult(IsAuthenticated ? _accessToken : null);
}
