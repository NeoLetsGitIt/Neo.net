using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Core.Abstractions;
using Neo.Core.Results;
using Neo.Identity.Contracts;

namespace Neo.Identity;

/// <summary>로그인과 토큰 발급이 함께 쓰는 회원 상태: DTO · 게스트 · 이메일 인증 · 제재 · 마지막 로그인.</summary>
public sealed class AccountMembers<TUser> where TUser : NeoUser
{
    private readonly UserManager<TUser> _users;
    private readonly IClock _clock;
    private readonly NeoIdentityOptions _options;
    private readonly ILogger<AccountMembers<TUser>> _logger;
    private readonly ISanctionService? _sanctions;

    /// <param name="sanctions">제재를 켰을 때만 (Neo:Identity:Sanctions).</param>
    public AccountMembers(UserManager<TUser> users, IClock clock, NeoIdentityOptions options, ILogger<AccountMembers<TUser>> logger, ISanctionService? sanctions = null)
    {
        _users = users;
        _clock = clock;
        _options = options;
        _logger = logger;
        _sanctions = sanctions;
    }

    public async Task<UserDto> ToDtoAsync(TUser user)
    {
        var roles = await _users.GetRolesAsync(user).ConfigureAwait(false);
        return new UserDto(user.Id, user.Email ?? string.Empty, user.DisplayName, roles.ToList(), user.EmailConfirmed) { IsGuest = await IsGuestAsync(user).ConfigureAwait(false) };
    }

    /// <summary>게스트 = 이메일·비밀번호가 없고 기기 비밀값이 있는 계정.</summary>
    public async Task<bool> IsGuestAsync(TUser user)
        => user.Email is null && user.PasswordHash is null
           && await _users.GetAuthenticationTokenAsync(user, GuestAccounts.LoginProvider, GuestAccounts.SecretTokenName).ConfigureAwait(false) is not null;

    /// <summary>이메일 인증을 요구하는 서비스에서 아직 인증하지 않은 이메일이 있는지. 이메일이 없는 계정(게스트 등)은 인증할 것이 없어 예외.</summary>
    public bool MustConfirmEmail(TUser user) => _options.RequireConfirmedEmail && !user.EmailConfirmed && user.Email is not null;

    /// <summary>제재 중이면 그 오류. 제재를 켜지 않았으면 항상 null.</summary>
    public async Task<Error?> SanctionedAsync(TUser user, CancellationToken cancellationToken)
    {
        if (_sanctions is null || await _sanctions.GetActiveAsync(user.Id, cancellationToken).ConfigureAwait(false) is not { } active) return null;

        _logger.LogInformation("제재 중인 회원의 로그인 거절: {UserId}", user.Id);
        return SanctionErrors.Sanctioned(active);
    }

    public async Task TouchLastLoginAsync(TUser user)
    {
        user.LastLoginAtUtc = _clock.UtcNow;
        await _users.UpdateAsync(user).ConfigureAwait(false);
    }
}

/// <summary>
/// 가입 훅(<see cref="INeoUserCreatedHandler"/>)을 부른다.
/// 훅은 가입할 때만 만든다 — 훅이 <see cref="IAccountService"/> 를 받을 수 있어, 생성자로 받으면 서로를 기다린다.
/// </summary>
public sealed class UserCreatedNotifier(IServiceProvider services, ILogger<UserCreatedNotifier> logger)
{
    /// <summary>
    /// 새 회원의 소유자 범위(<see cref="IOwnerScope.As"/>) 안에서 부른다.
    /// 훅이 실패해도 가입은 그대로 성공하고 오류는 로그에 남긴다 (회원 행은 이미 만들어졌다).
    /// </summary>
    public async Task NotifyAsync(NeoUser user, CancellationToken cancellationToken)
    {
        var handlers = services.GetServices<INeoUserCreatedHandler>().ToList();
        if (handlers.Count == 0) return;

        using var scope = services.GetService<IOwnerScope>()?.As(user.Id);
        var created = new NeoUserCreated(user.Id, user.Email, user.DisplayName);
        foreach (var handler in handlers)
        {
            try
            {
                await handler.OnUserCreatedAsync(created, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "가입 훅 {Handler} 실패: {UserId}", handler.GetType().Name, user.Id);
            }
        }
    }
}
