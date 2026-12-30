using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity.Contracts;

namespace Neo.Identity;

/// <summary>
/// 앱·게임 클라이언트의 로그인 방식: 게스트(기기) 로그인 · 승격, 네이티브 ID 토큰(Apple · Google) 로그인 · 연결.
/// 기본 구현은 <see cref="AccountService{TUser}"/>. 모두 액세스 + 리프레시 토큰을 돌려준다.
/// </summary>
public interface IAccountAppLoginService
{
    /// <summary>게스트 로그인 — 처음 보는 기기 ID 면 게스트 계정을 만든다 (Neo:Identity:Guest:Enabled 일 때만).</summary>
    Task<Result<TokenResponse>> GuestLoginAsync(GuestLoginRequest request, CancellationToken cancellationToken = default);

    /// <summary>게스트를 이메일·비밀번호 계정으로 승격한다. 사용자 ID 는 그대로라 게임 진행 데이터가 남는다. 이전 리프레시 토큰은 모두 폐기하고 새로 발급한다.</summary>
    Task<Result<TokenResponse>> UpgradeGuestAsync(string userId, GuestUpgradeRequest request, CancellationToken cancellationToken = default);

    /// <summary>네이티브 ID 토큰 로그인 — 연결된 계정이면 로그인, 처음이면 가입 (같은 이메일의 기존 계정에 자동 연결하지 않는다).</summary>
    Task<Result<TokenResponse>> ExternalTokenLoginAsync(ExternalTokenRequest request, CancellationToken cancellationToken = default);

    /// <summary>로그인한 계정에 ID 토큰의 외부 로그인을 연결한다. 게스트면 승격된다 (토큰의 이메일이 비어 있지 않고 다른 계정이 쓰지 않으면 그 이메일도 넣는다).</summary>
    Task<Result<TokenResponse>> LinkExternalTokenAsync(string userId, ExternalTokenRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// 앱 소셜 로그인 콜백: 아직 아무 계정에도 손대지 않고, 확인한 소셜 계정을 적은 표만 만든다.
    /// 앱의 로그인(게스트)은 폰의 브라우저가 모르므로, 연결은 앱이 이 표를 자기 토큰과 함께 보내야 이루어진다 — 남이 보낸 주소를 눌러도 연결되지 않는다.
    /// </summary>
    Task<Result<string>> CreateExternalLinkTicketAsync(CancellationToken cancellationToken = default);

    /// <summary>표의 소셜 계정을 로그인한 계정에 연결한다. 게스트면 승격되고, 그 소셜 계정을 이미 쓰고 있었으면 그 계정으로 바뀐다.</summary>
    Task<Result<TokenResponse>> LinkExternalTicketAsync(string userId, ExternalLinkTicketRequest request, CancellationToken cancellationToken = default);
}

/// <summary>게스트 로그인 설정: Neo:Identity:Guest.</summary>
public sealed class GuestLoginOptions
{
    /// <summary>게스트 로그인을 켠다 (기본 false — 켜지 않으면 guest 엔드포인트는 404).</summary>
    public bool Enabled { get; set; }

    /// <summary>기기 비밀값의 최소 길이.</summary>
    public int MinSecretLength { get; set; } = 32;
}

/// <summary>게스트 계정의 저장 방식 (스키마 변경 없이 Identity 의 기존 테이블을 쓴다).</summary>
public static class GuestAccounts
{
    /// <summary>AspNetUserLogins 의 LoginProvider — ProviderKey 가 기기 ID. 승격 뒤에도 남겨 같은 기기 ID 로 게스트를 다시 만들지 못하게 한다.</summary>
    public const string LoginProvider = "Neo.Guest";

    /// <summary>AspNetUserTokens 의 이름 — 기기 비밀값의 해시(PasswordHasher). 승격하면 지운다.</summary>
    public const string SecretTokenName = "DeviceSecret";

    /// <summary>게스트의 UserName 접두사 (이메일이 아니므로 '@' 가 없다).</summary>
    public const string UserNamePrefix = "guest-";

    /// <summary>이메일을 주지 않은 소셜 계정으로 가입한 회원의 UserName 접두사 (NeoIdentityOptions.EmailOptionalProviders).</summary>
    public const string SocialUserNamePrefix = "social-";

    /// <summary>이메일 없이 저장할 수 있는 계정: 게스트, 이메일을 주지 않은 소셜 계정.</summary>
    internal static bool CanOmitEmail(NeoUser user)
        => user.Email is null && user.UserName is { } name
           && (name.StartsWith(UserNamePrefix, StringComparison.Ordinal) || name.StartsWith(SocialUserNamePrefix, StringComparison.Ordinal));
}

/// <summary>
/// 기본 사용자 검증 + 예외: RequireUniqueEmail 이어도 게스트(UserName "guest-…")와 이메일을 주지 않은 소셜 계정("social-…")은 이메일 없이 저장할 수 있다.
/// </summary>
public sealed class NeoUserValidator<TUser> : UserValidator<TUser> where TUser : NeoUser
{
    public NeoUserValidator(IdentityErrorDescriber? errors = null) : base(errors)
    {
    }

    public override async Task<IdentityResult> ValidateAsync(UserManager<TUser> manager, TUser user)
    {
        var result = await base.ValidateAsync(manager, user).ConfigureAwait(false);
        if (result.Succeeded || !GuestAccounts.CanOmitEmail(user)) return result;

        var remaining = result.Errors.Where(e => e.Code != nameof(IdentityErrorDescriber.InvalidEmail)).ToArray();
        return remaining.Length == 0 ? IdentityResult.Success : IdentityResult.Failed(remaining);
    }
}

/// <summary>이메일 인증을 요구해도, 이메일이 없는 계정(게스트 · 이메일을 주지 않은 소셜 계정)은 인증할 것이 없으므로 로그인할 수 있다.</summary>
public sealed class NeoSignInManager<TUser>(
    UserManager<TUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<TUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<TUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<TUser> confirmation)
    : SignInManager<TUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation) where TUser : NeoUser
{
    public override Task<bool> CanSignInAsync(TUser user)
        => GuestAccounts.CanOmitEmail(user) ? Task.FromResult(true) : base.CanSignInAsync(user);
}

public sealed partial class AccountService<TUser>
{
    [GeneratedRegex("^[A-Za-z0-9_-]{8,100}$")]
    private static partial Regex DeviceIdPattern();

    // ─────────────────────────────────────────────── 게스트

    public async Task<Result<TokenResponse>> GuestLoginAsync(GuestLoginRequest request, CancellationToken cancellationToken = default)
    {
        if (!_options.Guest.Enabled) return Result.Failure<TokenResponse>(Error.NotFound("account.guest_disabled", NeoText.Get("account.guest_disabled")));

        var deviceId = request.DeviceId?.Trim() ?? string.Empty;
        var secret = request.DeviceSecret ?? string.Empty;
        var invalid = new Dictionary<string, string[]>();
        if (!DeviceIdPattern().IsMatch(deviceId)) invalid[nameof(GuestLoginRequest.DeviceId)] = new[] { NeoText.Get("account.guest_device_id_invalid") };
        if (secret.Length < _options.Guest.MinSecretLength || secret.Length > 256)
            invalid[nameof(GuestLoginRequest.DeviceSecret)] = new[] { NeoText.Get("account.guest_secret_invalid", _options.Guest.MinSecretLength) };
        if (invalid.Count > 0) return Result.Failure<TokenResponse>(Error.Validation(NeoText.Get("neo.error.validation"), invalid));

        var user = await _users.FindByLoginAsync(GuestAccounts.LoginProvider, deviceId).ConfigureAwait(false);
        if (user is null)
        {
            string? displayName = null;
            if (!string.IsNullOrWhiteSpace(request.DisplayName))
            {
                var name = await CheckDisplayNameAsync(request.DisplayName, null, nameof(GuestLoginRequest.DisplayName), cancellationToken).ConfigureAwait(false);
                if (name.IsFailure) return Result.Failure<TokenResponse>(name.Error);
                displayName = name.Value;
            }

            var created = await CreateGuestAsync(deviceId, secret, displayName, cancellationToken).ConfigureAwait(false);
            if (created.IsFailure) return Result.Failure<TokenResponse>(created.Error);
            user = created.Value;
        }
        else
        {
            var stored = await _users.GetAuthenticationTokenAsync(user, GuestAccounts.LoginProvider, GuestAccounts.SecretTokenName).ConfigureAwait(false);
            if (stored is null)   // 승격된 기기 — 같은 기기 ID 로 새 게스트를 만들지 않는다
                return Result.Failure<TokenResponse>(Error.Conflict("account.guest_upgraded", NeoText.Get("account.guest_upgraded")));

            var verified = await _hashes.RunAsync(() => _users.PasswordHasher.VerifyHashedPassword(user, stored, secret), cancellationToken).ConfigureAwait(false);
            if (verified == PasswordVerificationResult.Failed)
            {
                _logger.LogWarning("게스트 기기 비밀값 불일치: {UserId}", user.Id);
                return Result.Failure<TokenResponse>(AccountErrors.InvalidCredentials());
            }

            if (verified == PasswordVerificationResult.SuccessRehashNeeded)
                await SaveGuestSecretAsync(user, secret, cancellationToken).ConfigureAwait(false);

            if (await _users.IsLockedOutAsync(user).ConfigureAwait(false)) return Result.Failure<TokenResponse>(AccountErrors.LockedOut());
        }

        return await _tokens.IssueAsync(user, request.DeviceName, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<TUser>> CreateGuestAsync(string deviceId, string secret, string? displayName, CancellationToken cancellationToken)
    {
        var user = new TUser
        {
            UserName = GuestAccounts.UserNamePrefix + Guid.NewGuid().ToString("N"),
            DisplayName = displayName,
            CreatedAtUtc = _clock.UtcNow,
        };

        var created = await _users.CreateAsync(user).ConfigureAwait(false);
        if (!created.Succeeded) return Result.Failure<TUser>(ToError(created));

        try
        {
            // 기기 ID 는 AspNetUserLogins 의 키(LoginProvider, ProviderKey)라 같은 기기 ID 로 동시에 두 번 와도 하나만 연결된다
            var linked = await _users.AddLoginAsync(user, new UserLoginInfo(GuestAccounts.LoginProvider, deviceId, "Guest")).ConfigureAwait(false);
            if (!linked.Succeeded) return Result.Failure<TUser>(ToError(linked));
        }
        catch (DbUpdateException ex)
        {
            // 연결되지 못한 빈 게스트 행은 로그인 수단이 없어 쓰이지 않는다 (정리 작업 대상)
            _logger.LogWarning(ex, "게스트 기기 ID 동시 생성 — 나중 요청을 거부: {UserId}", user.Id);
            return Result.Failure<TUser>(Error.Conflict("account.guest_device_exists", NeoText.Get("account.guest_device_exists")));
        }

        await SaveGuestSecretAsync(user, secret, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("게스트 가입: {UserId}", user.Id);
        await _created.NotifyAsync(user, cancellationToken).ConfigureAwait(false);
        return Result.Success(user);
    }

    private async Task SaveGuestSecretAsync(TUser user, string secret, CancellationToken cancellationToken)
    {
        var hash = await _hashes.RunAsync(() => _users.PasswordHasher.HashPassword(user, secret), cancellationToken).ConfigureAwait(false);
        await _users.SetAuthenticationTokenAsync(user, GuestAccounts.LoginProvider, GuestAccounts.SecretTokenName, hash).ConfigureAwait(false);
    }

    public async Task<Result<TokenResponse>> UpgradeGuestAsync(string userId, GuestUpgradeRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<TokenResponse>(AccountErrors.NotFound());
        if (!await _members.IsGuestAsync(user).ConfigureAwait(false))
            return Result.Failure<TokenResponse>(Error.Conflict("account.not_guest", NeoText.Get("account.not_guest")));

        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            return Result.Failure<TokenResponse>(Error.Validation(NeoText.Get("neo.error.validation"), new Dictionary<string, string[]>
            {
                [string.IsNullOrWhiteSpace(request.Email) ? nameof(request.Email) : nameof(request.Password)] = new[] { NeoText.Get("account.required") },
            }));
        }

        var email = request.Email.Trim();
        if (await _users.FindByEmailAsync(email).ConfigureAwait(false) is not null)
        {
            var message = NeoText.Get("identity.error.duplicate_email", email);
            return Result.Failure<TokenResponse>(new Error("account.duplicate", message, ErrorType.Conflict)
            {
                Details = new Dictionary<string, string[]> { [nameof(GuestUpgradeRequest.Email)] = new[] { message } },
            });
        }

        // 비밀번호 정책을 먼저 확인한다 — 이메일만 바뀌고 비밀번호는 실패하는 반쪽 승격을 막는다
        var passwordErrors = new List<IdentityError>();
        foreach (var validator in _users.PasswordValidators)
        {
            var checkedPassword = await validator.ValidateAsync(_users, user, request.Password).ConfigureAwait(false);
            if (!checkedPassword.Succeeded) passwordErrors.AddRange(checkedPassword.Errors);
        }

        if (passwordErrors.Count > 0) return Result.Failure<TokenResponse>(ToError(IdentityResult.Failed(passwordErrors.ToArray())));

        user.Email = email;
        user.UserName = email;
        if (!string.IsNullOrWhiteSpace(request.DisplayName)) user.DisplayName = request.DisplayName.Trim();
        var updated = await _users.UpdateAsync(user).ConfigureAwait(false);
        if (!updated.Succeeded) return Result.Failure<TokenResponse>(ToError(updated));

        var password = await _users.AddPasswordAsync(user, request.Password).ConfigureAwait(false);
        if (!password.Succeeded) return Result.Failure<TokenResponse>(ToError(password));

        await FinishGuestUpgradeAsync(user, "password", cancellationToken).ConfigureAwait(false);
        if (_options.SendConfirmationEmail) await _mailer.SendConfirmationAsync(user, cancellationToken).ConfigureAwait(false);

        // 이메일 인증을 요구하는 서비스: 승격은 끝났지만 인증 전에는 토큰을 줄 수 없다 (일반 가입과 같은 규칙)
        if (_members.MustConfirmEmail(user)) return Result.Failure<TokenResponse>(AccountErrors.EmailNotConfirmed());
        return await _tokens.IssueAsync(user, request.DeviceName, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>게스트 자격 증명(기기 비밀값)을 지우고 이전 리프레시 토큰을 모두 폐기한다. 기기 ID 연결은 남긴다.</summary>
    private async Task FinishGuestUpgradeAsync(TUser user, string how, CancellationToken cancellationToken)
    {
        await _users.RemoveAuthenticationTokenAsync(user, GuestAccounts.LoginProvider, GuestAccounts.SecretTokenName).ConfigureAwait(false);
        await _tokens.RevokeAllTokensAsync(user.Id, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("게스트 승격 ({How}): {UserId}", how, user.Id);
    }

    // ─────────────────────────────────────────────── 네이티브 ID 토큰

    public async Task<Result<TokenResponse>> ExternalTokenLoginAsync(ExternalTokenRequest request, CancellationToken cancellationToken = default)
    {
        var identity = await ValidateIdTokenAsync(request, cancellationToken).ConfigureAwait(false);
        if (identity.IsFailure) return Result.Failure<TokenResponse>(identity.Error);

        var user = await _users.FindByLoginAsync(identity.Value.Provider, identity.Value.Subject).ConfigureAwait(false);
        if (user is null)
        {
            var created = await CreateIdTokenUserAsync(identity.Value, request.DisplayName, cancellationToken).ConfigureAwait(false);
            if (created.IsFailure) return Result.Failure<TokenResponse>(created.Error);
            user = created.Value;
        }

        if (await _users.IsLockedOutAsync(user).ConfigureAwait(false)) return Result.Failure<TokenResponse>(AccountErrors.LockedOut());
        if (_members.MustConfirmEmail(user)) return Result.Failure<TokenResponse>(AccountErrors.EmailNotConfirmed());

        // 2단계 인증 계정은 비밀번호 토큰 발급과 같은 규칙 — 코드(또는 복구 코드)가 함께 와야 한다
        if (await _users.GetTwoFactorEnabledAsync(user).ConfigureAwait(false))
        {
            var verified = await VerifySecondFactorAsync(user, request.TwoFactorCode, request.RecoveryCode).ConfigureAwait(false);
            if (verified.IsFailure) return Result.Failure<TokenResponse>(verified.Error);
        }

        return await _tokens.IssueAsync(user, request.DeviceName, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<TokenResponse>> LinkExternalTokenAsync(string userId, ExternalTokenRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<TokenResponse>(AccountErrors.NotFound());

        var identity = await ValidateIdTokenAsync(request, cancellationToken).ConfigureAwait(false);
        if (identity.IsFailure) return Result.Failure<TokenResponse>(identity.Error);
        var (provider, subject) = (identity.Value.Provider, identity.Value.Subject);

        var owner = await _users.FindByLoginAsync(provider, subject).ConfigureAwait(false);
        var linked = await LinkAsync(user, owner, new UserLoginInfo(provider, subject, provider), identity.Value.Email, IsTrustedEmail(identity.Value),
            request.DisplayName ?? identity.Value.Name, cancellationToken).ConfigureAwait(false);
        if (linked.IsFailure) return Result.Failure<TokenResponse>(linked.Error);

        if (_members.MustConfirmEmail(user)) return Result.Failure<TokenResponse>(AccountErrors.EmailNotConfirmed());
        return await _tokens.IssueAsync(user, request.DeviceName, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    // ─────────────────────────────────────────────── 앱 소셜 로그인의 연결 표

    private static readonly TimeSpan LinkTicketLifetime = TimeSpan.FromMinutes(5);

    private sealed record LinkTicket(string Provider, string ProviderKey, string? ProviderName, string? Email, string? Name);

    private ITimeLimitedDataProtector LinkTickets
        => _protection.CreateProtector("Neo.Identity.ExternalLinkTicket").ToTimeLimitedDataProtector();

    public async Task<Result<string>> CreateExternalLinkTicketAsync(CancellationToken cancellationToken = default)
    {
        var info = await _signIn.GetExternalLoginInfoAsync().ConfigureAwait(false);
        if (info is null) return Result.Failure<string>(AccountErrors.ExternalInfoMissing());

        await _signIn.Context.SignOutAsync(IdentityConstants.ExternalScheme).ConfigureAwait(false);
        var ticket = new LinkTicket(info.LoginProvider, info.ProviderKey, info.ProviderDisplayName,
            info.Principal.FindFirstValue(ClaimTypes.Email), info.Principal.FindFirstValue(ClaimTypes.Name));
        return Result.Success(LinkTickets.Protect(JsonSerializer.Serialize(ticket), LinkTicketLifetime));
    }

    public async Task<Result<TokenResponse>> LinkExternalTicketAsync(string userId, ExternalLinkTicketRequest request, CancellationToken cancellationToken = default)
    {
        LinkTicket ticket;
        try
        {
            ticket = JsonSerializer.Deserialize<LinkTicket>(LinkTickets.Unprotect(request.Ticket ?? string.Empty))!;
        }
        catch (CryptographicException)
        {
            return Result.Failure<TokenResponse>(Error.Validation(NeoText.Get("account.external_info_missing")));
        }

        var member = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (member is null) return Result.Failure<TokenResponse>(AccountErrors.NotFound());

        var owner = await _users.FindByLoginAsync(ticket.Provider, ticket.ProviderKey).ConfigureAwait(false);
        var linked = await LinkOrSwitchAsync(member, owner, new UserLoginInfo(ticket.Provider, ticket.ProviderKey, ticket.ProviderName),
            ticket.Email, ticket.Name, cancellationToken).ConfigureAwait(false);
        return linked.IsFailure
            ? Result.Failure<TokenResponse>(linked.Error)
            : await IssueAfterExternalAsync(linked.Value, request.DeviceName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>연결하고 그 계정을 돌려준다. 게스트가 이미 쓰던 소셜 계정으로 들어오면 그 계정으로 바꾼다 (다른 기기에서 하던 계정). 게스트가 아니면 거절한다.</summary>
    private async Task<Result<TUser>> LinkOrSwitchAsync(TUser member, TUser? owner, UserLoginInfo login, string? email, string? name, CancellationToken cancellationToken)
    {
        if (owner is not null && owner.Id != member.Id && await _members.IsGuestAsync(member).ConfigureAwait(false)) return Result.Success(owner);
        var linked = await LinkAsync(member, owner, login, email, IsTrustedProvider(login.LoginProvider), name, cancellationToken).ConfigureAwait(false);
        return linked.IsFailure ? Result.Failure<TUser>(linked.Error) : Result.Success(member);
    }

    /// <summary>브라우저를 다녀온 소셜 로그인에 토큰을 준다.</summary>
    private async Task<Result<TokenResponse>> IssueAfterExternalAsync(TUser user, string? deviceName, CancellationToken cancellationToken)
    {
        if (await _users.IsLockedOutAsync(user).ConfigureAwait(false)) return Result.Failure<TokenResponse>(AccountErrors.LockedOut());
        if (_members.MustConfirmEmail(user)) return Result.Failure<TokenResponse>(AccountErrors.EmailNotConfirmed());

        // 브라우저 왕복 중에는 2단계 코드를 받을 수 없으므로 앱의 이메일 + 코드 로그인으로 안내한다.
        if (await _users.GetTwoFactorEnabledAsync(user).ConfigureAwait(false))
            return Result.Failure<TokenResponse>(new Error("account.two_factor_external_unsupported", NeoText.Get("account.two_factor_external_unsupported"), ErrorType.Forbidden));

        return await _tokens.IssueAsync(user, deviceName, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>외부 로그인을 계정에 연결한다. 게스트면 승격한다. owner 는 그 외부 로그인이 이미 연결된 계정 — 본인이면 할 일이 없다.</summary>
    private async Task<Result> LinkAsync(TUser user, TUser? owner, UserLoginInfo login, string? email, bool emailTrusted, string? displayName, CancellationToken cancellationToken)
    {
        if (owner is not null && owner.Id == user.Id) return Result.Success();
        if (owner is not null || (await _users.GetLoginsAsync(user).ConfigureAwait(false)).Any(l => l.LoginProvider == login.LoginProvider))
            return Result.Failure(Error.Conflict("account.login_already_linked", NeoText.Get("account.login_already_linked", login.ProviderDisplayName ?? login.LoginProvider)));

        var wasGuest = await _members.IsGuestAsync(user).ConfigureAwait(false);
        var linked = await _users.AddLoginAsync(user, login).ConfigureAwait(false);
        if (!linked.Succeeded) return Result.Failure(ToError(linked));
        if (!wasGuest) return Result.Success();

        if (!string.IsNullOrWhiteSpace(email) && await _users.FindByEmailAsync(email).ConfigureAwait(false) is null)
        {
            user.Email = email;
            user.UserName = email;
            user.EmailConfirmed = emailTrusted;
        }

        user.DisplayName ??= displayName;
        var updated = await _users.UpdateAsync(user).ConfigureAwait(false);
        if (!updated.Succeeded) return Result.Failure(ToError(updated));
        await FinishGuestUpgradeAsync(user, login.LoginProvider, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    private async Task<Result<ExternalIdentity>> ValidateIdTokenAsync(ExternalTokenRequest request, CancellationToken cancellationToken)
    {
        if (_idTokens is null || !_idTokens.IsEnabled(request.Provider))
            return Result.Failure<ExternalIdentity>(ExternalTokenErrors.ProviderDisabled(request.Provider));
        return await _idTokens.ValidateAsync(request.Provider, request.IdToken, request.Nonce, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// ID 토큰으로 처음 들어온 사용자를 가입시킨다. 웹 외부 로그인과 같은 규칙: 이메일이 필요하고, 같은 이메일의 기존 계정에 자동 연결하지 않는다.
    /// Apple 은 이메일을 숨긴 경우 privaterelay.appleid.com 중계 주소를 주는데, 실제로 메일이 전달되는 주소라 그대로 쓴다.
    /// </summary>
    private async Task<Result<TUser>> CreateIdTokenUserAsync(ExternalIdentity identity, string? displayName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(identity.Email))
            return Result.Failure<TUser>(Error.Validation(NeoText.Get("account.external_email_required", identity.Provider)));

        if (await _users.FindByEmailAsync(identity.Email).ConfigureAwait(false) is not null)
            return Result.Failure<TUser>(Error.Conflict("account.external_email_exists", NeoText.Get("account.external_email_exists", identity.Email, identity.Provider)));

        var user = new TUser
        {
            UserName = identity.Email,
            Email = identity.Email,
            EmailConfirmed = IsTrustedEmail(identity),
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? identity.Name : displayName.Trim(),
            CreatedAtUtc = _clock.UtcNow,
        };

        var created = await _users.CreateAsync(user).ConfigureAwait(false);
        if (created.Succeeded) created = await _users.AddLoginAsync(user, new UserLoginInfo(identity.Provider, identity.Subject, identity.Provider)).ConfigureAwait(false);
        if (!created.Succeeded) return Result.Failure<TUser>(ToError(created));

        _logger.LogInformation("ID 토큰 가입: {UserId} ({Provider}{Relay})", user.Id, identity.Provider, identity.IsPrivateEmail ? ", 중계 이메일" : string.Empty);
        await _created.NotifyAsync(user, cancellationToken).ConfigureAwait(false);
        if (!user.EmailConfirmed && _options.SendConfirmationEmail)
            await _mailer.SendConfirmationAsync(user, cancellationToken).ConfigureAwait(false);
        return Result.Success(user);
    }

    /// <summary>제공자가 검증했다고 표시했고(email_verified), 그 제공자를 믿도록 설정했을 때만 인증된 이메일로 본다.</summary>
    private bool IsTrustedEmail(ExternalIdentity identity)
        => identity.EmailVerified && IsTrustedProvider(identity.Provider);
}
