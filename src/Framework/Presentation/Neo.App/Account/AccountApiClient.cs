using Microsoft.Extensions.Logging;
using Neo.Core.Results;
using Neo.Identity.Contracts;
using Neo.Network.Http;

namespace Neo.App.Account;

/// <summary>회원 API 클라이언트 (토큰 발급/가입/소셜 로그인). 서버는 Neo.Identity 의 MapNeoAccountEndpoints.</summary>
public sealed class AccountApiClient : ApiClientBase
{
    public AccountApiClient(HttpClient http, ILogger<AccountApiClient> logger) : base(http, logger)
    {
    }

    public Task<Result<TokenResponse>> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
        => PostAsync<LoginRequest, TokenResponse>(AccountRoutes.Token, request, cancellationToken);

    /// <summary>리프레시 토큰 → 새 토큰 쌍 (이전 리프레시 토큰은 못 쓰게 된다). 보통 직접 부르지 않는다 — IAuthSession 이 한다.</summary>
    public Task<Result<TokenResponse>> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
        => PostAsync<RefreshTokenRequest, TokenResponse>(AccountRoutes.TokenRefresh, request, cancellationToken);

    /// <summary>리프레시 토큰 폐기 (이 기기 로그아웃). IAuthSession.SignOut 이 부른다.</summary>
    public async Task<Result> RevokeAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        var result = await PostAsync<RefreshTokenRequest, object?>(AccountRoutes.TokenRevoke, request, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error);
    }

    public Task<Result<UserDto>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
        => PostAsync<RegisterRequest, UserDto>(AccountRoutes.Register, request, cancellationToken);

    /// <summary>서버에 설정된 소셜 로그인 제공자 (버튼 표시용).</summary>
    public Task<Result<List<ExternalProviderDto>>> GetExternalProvidersAsync(CancellationToken cancellationToken = default)
        => GetAsync<List<ExternalProviderDto>>(AccountRoutes.ExternalProviders, cancellationToken);

    /// <summary>시스템 브라우저로 열 소셜 로그인 시작 주소.</summary>
    public Uri MobileLoginUrl(string provider, string redirectUri) => new(Http.BaseAddress!, AccountRoutes.MobileLogin(provider, redirectUri));
}
