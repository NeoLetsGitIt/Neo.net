using Microsoft.Extensions.DependencyInjection;
using Neo.App.Session;
using Neo.Core.Results;
using Neo.Identity.Contracts;

namespace Neo.App.Account;

/// <summary>회원 API(token/refresh · token/revoke)로 앱 세션을 갱신한다.</summary>
public sealed class AccountTokenRefresher : IAccessTokenRefresher
{
    private const string SanctionedCode = "account.sanctioned";

    private readonly Func<AccountApiClient> _accounts;

    // 세션은 싱글턴이므로 HttpClient 를 붙들지 않고 부를 때마다 새로 받는다
    public AccountTokenRefresher(IServiceProvider services) : this(services.GetRequiredService<AccountApiClient>)
    {
    }

    public AccountTokenRefresher(Func<AccountApiClient> accounts)
    {
        _accounts = accounts;
    }

    public async Task<TokenRefreshResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var result = await _accounts().RefreshAsync(new RefreshTokenRequest { RefreshToken = refreshToken }, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? new TokenRefreshResult(result.Value.ToAuthTokens()) : new TokenRefreshResult(null, IsRejected(result.Error));
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        try
        {
            await _accounts().RevokeAsync(new RefreshTokenRequest { RefreshToken = refreshToken }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 이 기기에서는 이미 로그아웃됐다. 서버의 토큰은 만료되면 없어진다.
        }
    }

    // 네트워크 · 서버 오류 · 요청 과다 · 제재는 토큰이 무효가 된 것이 아니다
    private static bool IsRejected(Error error)
        => error.Type == ErrorType.Unauthorized || (error.Type == ErrorType.Forbidden && error.Code != SanctionedCode);
}

internal static class TokenResponseExtensions
{
    public static AuthTokens ToAuthTokens(this TokenResponse token)
        => new(token.AccessToken, token.ExpiresAtUtc, token.User.Id, token.User.DisplayName ?? token.User.Email)
        {
            RefreshToken = token.RefreshToken,
            RefreshExpiresAtUtc = token.RefreshExpiresAtUtc,
        };
}
