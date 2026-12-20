using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Core.Abstractions;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity.Contracts;
using Neo.Infrastructure.Notifications;
using Neo.Web.Security;

namespace Neo.Identity;

/// <summary>회원 유스케이스. 화면(Blazor/MVC)과 API 가 함께 사용한다. 메시지는 요청 언어로 만들어진다.</summary>
public interface IAccountService
{
    // ── 가입 / 로그인 ─────────────────────────────
    Task<Result<UserDto>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// 쿠키 로그인 (응답이 시작되기 전에 호출해야 한다: MVC/정적 SSR/엔드포인트).
    /// 2단계 인증 계정이면 실패(코드 <see cref="AccountErrors.TwoFactorRequiredCode"/>)를 돌려주고, 화면은 2단계 코드 입력으로 넘어간다.
    /// </summary>
    Task<Result> SignInAsync(LoginRequest request, CancellationToken cancellationToken = default);

    /// <summary>쿠키 로그인 2단계: 인증 앱 코드.</summary>
    Task<Result> TwoFactorSignInAsync(TwoFactorCodeRequest request, CancellationToken cancellationToken = default);

    /// <summary>쿠키 로그인 2단계: 복구 코드 (인증 앱을 잃어버렸을 때).</summary>
    Task<Result> RecoveryCodeSignInAsync(string recoveryCode, CancellationToken cancellationToken = default);

    Task SignOutAsync();

    /// <summary>API/앱용 JWT 액세스 토큰 발급. 2단계 인증 계정은 TwoFactorCode 또는 RecoveryCode 가 필요하다.</summary>
    Task<Result<TokenResponse>> IssueTokenAsync(LoginRequest request, CancellationToken cancellationToken = default);

    Task<Result<UserDto>> GetUserAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>표시 이름을 바꾼다 (Neo:Identity:DisplayName 규칙 · <see cref="IDisplayNameFilter"/>). 400 검증 · 409 <c>account.display_name_taken</c> · <c>account.display_name_cooldown</c>.</summary>
    Task<Result<UserDto>> ChangeDisplayNameAsync(string userId, ChangeDisplayNameRequest request, CancellationToken cancellationToken = default);

    // ── 이메일 인증 / 비밀번호 ─────────────────────
    Task<Result> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default);

    /// <summary>인증 메일 재발송. 계정 존재 여부를 알리지 않기 위해 항상 성공을 반환한다.</summary>
    Task<Result> ResendConfirmationAsync(EmailRequest request, CancellationToken cancellationToken = default);

    /// <summary>비밀번호 재설정 메일 발송. 계정 존재 여부를 알리지 않기 위해 항상 성공을 반환한다.</summary>
    Task<Result> ForgotPasswordAsync(EmailRequest request, CancellationToken cancellationToken = default);

    Task<Result> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default);

    /// <param name="refreshCookie">쿠키 로그인 중이면 true — 보안 스탬프가 바뀌므로 쿠키를 다시 발급한다.</param>
    Task<Result> ChangePasswordAsync(string userId, ChangePasswordRequest request, bool refreshCookie, CancellationToken cancellationToken = default);

    // ── 2단계 인증 (TOTP 인증 앱) ─────────────────
    Task<Result<TwoFactorStatusDto>> GetTwoFactorStatusAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>인증 앱 등록 정보(키, otpauth 주소). 아직 켜지 않은 상태에서 호출한다.</summary>
    Task<Result<TwoFactorSetupDto>> GetAuthenticatorSetupAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>인증 앱 코드를 확인하고 2단계 인증을 켠다. 복구 코드 10개를 돌려준다 (이때만 볼 수 있음).</summary>
    Task<Result<RecoveryCodesDto>> EnableTwoFactorAsync(string userId, string code, bool refreshCookie, CancellationToken cancellationToken = default);

    /// <summary>2단계 인증을 끄고 인증 앱 키를 폐기한다.</summary>
    Task<Result> DisableTwoFactorAsync(string userId, bool refreshCookie, CancellationToken cancellationToken = default);

    Task<Result<RecoveryCodesDto>> RegenerateRecoveryCodesAsync(string userId, CancellationToken cancellationToken = default);

    // ── 소셜 로그인 ───────────────────────────────
    Task<IReadOnlyList<ExternalProviderDto>> GetExternalProvidersAsync();

    /// <summary>외부 로그인 요청(Challenge) 속성. userId 를 주면 "계정 연결" 용도.</summary>
    AuthenticationProperties CreateExternalLoginProperties(string provider, string redirectUrl, string? userId = null);

    /// <summary>외부 로그인 콜백(화면): 연결된 계정이면 쿠키 로그인, 처음이면 가입 후 로그인.</summary>
    Task<Result> SignInWithExternalLoginAsync(CancellationToken cancellationToken = default);

    /// <summary>외부 로그인 콜백(앱): 쿠키 대신 JWT 를 발급한다.</summary>
    Task<Result<TokenResponse>> IssueTokenForExternalLoginAsync(CancellationToken cancellationToken = default);

    /// <summary>로그인한 계정에 외부 로그인을 연결한다 (연결 콜백에서 호출).</summary>
    Task<Result> LinkExternalLoginAsync(string userId, CancellationToken cancellationToken = default);

    Task<Result> UnlinkExternalLoginAsync(string userId, string provider, CancellationToken cancellationToken = default);

    Task<Result<AccountLoginsDto>> GetLoginsAsync(string userId, CancellationToken cancellationToken = default);
}

/// <summary>회원 오류. 요청마다 현재 언어로 만든다 (정적 필드에 캐시하면 첫 요청의 언어로 고정되므로).</summary>
public static class AccountErrors
{
    public const string TwoFactorRequiredCode = "account.two_factor_required";
    public const string EmailNotConfirmedCode = "account.email_not_confirmed";

    public static Error InvalidCredentials() => Error.Unauthorized(NeoText.Get("account.invalid_credentials"));
    public static Error EmailNotConfirmed() => new(EmailNotConfirmedCode, NeoText.Get("account.email_not_confirmed"), ErrorType.Forbidden);
    public static Error LockedOut() => new("account.locked_out", NeoText.Get("account.locked_out"), ErrorType.Forbidden);
    public static Error InvalidLink() => Error.Validation(NeoText.Get("account.invalid_link"));
    public static Error NotFound() => Error.NotFound("account.not_found", NeoText.Get("account.not_found"));
    public static Error TwoFactorRequired() => new(TwoFactorRequiredCode, NeoText.Get("account.two_factor_required"), ErrorType.Unauthorized);
    public static Error TwoFactorInvalid() => Error.Validation(NeoText.Get("account.two_factor_invalid"), new Dictionary<string, string[]> { ["Code"] = new[] { NeoText.Get("account.two_factor_invalid") } });
    public static Error ExternalInfoMissing() => Error.Unauthorized(NeoText.Get("account.external_info_missing"));

    public const string RefreshInvalidCode = "account.refresh_invalid";

    /// <summary>리프레시 토큰이 없거나 만료·폐기·재사용됨 (401 — 클라이언트는 다시 로그인한다).</summary>
    public static Error RefreshInvalid() => new(RefreshInvalidCode, NeoText.Get("account.refresh_invalid"), ErrorType.Unauthorized);
}

/// <summary>
/// 앱·게임 클라이언트의 리프레시 토큰 (api/account/token/refresh · revoke).
/// <see cref="IAccountService"/> 와 나눈 이유: 기존 인터페이스를 구현한 쪽을 깨지 않으려고. 기본 구현은 같은 <see cref="AccountService{TUser}"/>.
/// </summary>
public interface IAccountTokenService
{
    /// <summary>리프레시 토큰 → 새 액세스 토큰 + 새 리프레시 토큰 (회전). 회전된 토큰을 다시 쓰면 같은 로그인의 토큰을 모두 폐기한다.</summary>
    Task<Result<TokenResponse>> RefreshTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default);

    /// <summary>이 기기 로그아웃 — 토큰이 속한 로그인 사슬을 폐기한다. 토큰이 없어도 성공.</summary>
    Task<Result> RevokeTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default);

    /// <summary>모든 기기 로그아웃 — 사용자의 리프레시 토큰을 모두 폐기하고 개수를 돌려준다 (이미 발급된 액세스 토큰은 만료까지 유효).</summary>
    Task<int> RevokeAllTokensAsync(string userId, CancellationToken cancellationToken = default);
}

public sealed partial class AccountService<TUser> : IAccountService, IAccountTokenService, IAccountAppLoginService where TUser : NeoUser, new()
{
    private const int RecoveryCodeCount = 10;

    private readonly UserManager<TUser> _users;
    private readonly SignInManager<TUser> _signIn;
    private readonly IClock _clock;
    private readonly IServiceProvider _services;
    private readonly NeoIdentityOptions _options;
    private readonly ILogger<AccountService<TUser>> _logger;

    public AccountService(
        UserManager<TUser> users,
        SignInManager<TUser> signIn,
        IClock clock,
        IServiceProvider services,
        NeoIdentityOptions options,
        ILogger<AccountService<TUser>> logger)
    {
        _users = users;
        _signIn = signIn;
        _clock = clock;
        _services = services;
        _options = options;
        _logger = logger;
    }

    // ─────────────────────────────────────────────── 가입 / 로그인

    public async Task<Result<UserDto>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            return Result.Failure<UserDto>(Error.Validation(NeoText.Get("neo.error.validation"), new Dictionary<string, string[]>
            {
                [string.IsNullOrWhiteSpace(request.Email) ? nameof(request.Email) : nameof(request.Password)] = new[] { NeoText.Get("account.required") },
            }));
        }

        var email = request.Email.Trim();
        var user = new TUser
        {
            UserName = email,
            Email = email,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim(),
            CreatedAtUtc = _clock.UtcNow,
        };

        var created = await _users.CreateAsync(user, request.Password).ConfigureAwait(false);
        if (!created.Succeeded) return Result.Failure<UserDto>(ToError(created));

        _logger.LogInformation("회원 가입: {UserId}", user.Id);
        await NotifyCreatedAsync(user, cancellationToken).ConfigureAwait(false);
        if (_options.SendConfirmationEmail)
            await SendConfirmationAsync(user, cancellationToken).ConfigureAwait(false);

        return Result.Success(await ToDtoAsync(user).ConfigureAwait(false));
    }

    public async Task<Result> SignInAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var user = await FindByEmailAsync(request.Email).ConfigureAwait(false);
        if (user is null) return Result.Failure(AccountErrors.InvalidCredentials());

        var result = await _signIn.PasswordSignInAsync(user, request.Password, request.RememberMe, lockoutOnFailure: true).ConfigureAwait(false);
        var error = ToError(result);
        if (error is not null) return Result.Failure(error);
        if (await SanctionedAsync(user, cancellationToken, cookieSignedIn: true).ConfigureAwait(false) is { } sanctioned) return Result.Failure(sanctioned);

        await TouchLastLoginAsync(user).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result> TwoFactorSignInAsync(TwoFactorCodeRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _signIn.GetTwoFactorAuthenticationUserAsync().ConfigureAwait(false);
        if (user is null) return Result.Failure(AccountErrors.InvalidCredentials()); // 1단계(비밀번호)를 거치지 않음/만료

        var result = await _signIn.TwoFactorAuthenticatorSignInAsync(NormalizeCode(request.Code), request.RememberMe, request.RememberMachine).ConfigureAwait(false);
        if (result.IsLockedOut) return Result.Failure(AccountErrors.LockedOut());
        if (!result.Succeeded) return Result.Failure(AccountErrors.TwoFactorInvalid());
        if (await SanctionedAsync(user, cancellationToken, cookieSignedIn: true).ConfigureAwait(false) is { } sanctioned) return Result.Failure(sanctioned);

        await TouchLastLoginAsync(user).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result> RecoveryCodeSignInAsync(string recoveryCode, CancellationToken cancellationToken = default)
    {
        var user = await _signIn.GetTwoFactorAuthenticationUserAsync().ConfigureAwait(false);
        if (user is null) return Result.Failure(AccountErrors.InvalidCredentials());

        var result = await _signIn.TwoFactorRecoveryCodeSignInAsync(NormalizeRecoveryCode(recoveryCode)).ConfigureAwait(false);
        if (result.IsLockedOut) return Result.Failure(AccountErrors.LockedOut());
        if (!result.Succeeded) return Result.Failure(AccountErrors.TwoFactorInvalid());

        _logger.LogWarning("복구 코드로 로그인: {UserId}", user.Id);
        if (await SanctionedAsync(user, cancellationToken, cookieSignedIn: true).ConfigureAwait(false) is { } sanctioned) return Result.Failure(sanctioned);
        await TouchLastLoginAsync(user).ConfigureAwait(false);
        return Result.Success();
    }

    public Task SignOutAsync() => _signIn.SignOutAsync();

    /// <summary>제재 중이면 그 오류 (쿠키 로그인이었으면 쿠키도 지운다). 제재를 켜지 않았으면 항상 null.</summary>
    private async Task<Error?> SanctionedAsync(TUser user, CancellationToken cancellationToken, bool cookieSignedIn = false)
    {
        if (_services.GetService<ISanctionService>() is not { } sanctions) return null;
        if (await sanctions.GetActiveAsync(user.Id, cancellationToken).ConfigureAwait(false) is not { } active) return null;

        _logger.LogInformation("제재 중인 회원의 로그인 거절: {UserId}", user.Id);
        if (cookieSignedIn) await _signIn.SignOutAsync().ConfigureAwait(false);   // 방금 발급한 로그인 쿠키를 지운다
        return SanctionErrors.Sanctioned(active);
    }

    public async Task<Result<TokenResponse>> IssueTokenAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var user = await FindByEmailAsync(request.Email).ConfigureAwait(false);
        if (user is null) return Result.Failure<TokenResponse>(AccountErrors.InvalidCredentials());

        // CheckPasswordSignInAsync 는 2단계 인증을 검사하지 않으므로 아래에서 직접 확인한다.
        var check = await _signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true).ConfigureAwait(false);
        var error = ToError(check);
        if (error is not null) return Result.Failure<TokenResponse>(error);

        if (await _users.GetTwoFactorEnabledAsync(user).ConfigureAwait(false))
        {
            var verified = await VerifySecondFactorAsync(user, request.TwoFactorCode, request.RecoveryCode).ConfigureAwait(false);
            if (verified.IsFailure) return Result.Failure<TokenResponse>(verified.Error);
        }

        return await IssueAsync(user, request.DeviceName, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<UserDto>> GetUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        return user is null
            ? Result.Failure<UserDto>(AccountErrors.NotFound())
            : Result.Success(await ToDtoAsync(user).ConfigureAwait(false));
    }

    // ─────────────────────────────────────────────── 이메일 인증 / 비밀번호

    public async Task<Result> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default)
    {
        var user = string.IsNullOrWhiteSpace(request.UserId) ? null : await _users.FindByIdAsync(request.UserId).ConfigureAwait(false);
        var code = DecodeCode(request.Code);
        if (user is null || code is null) return Result.Failure(AccountErrors.InvalidLink());
        if (user.EmailConfirmed) return Result.Success();

        var result = await _users.ConfirmEmailAsync(user, code).ConfigureAwait(false);
        if (!result.Succeeded) return Result.Failure(AccountErrors.InvalidLink());

        _logger.LogInformation("이메일 인증 완료: {UserId}", user.Id);
        return Result.Success();
    }

    public async Task<Result> ResendConfirmationAsync(EmailRequest request, CancellationToken cancellationToken = default)
    {
        var user = await FindByEmailAsync(request.Email).ConfigureAwait(false);
        if (user is { EmailConfirmed: false })
            await SendConfirmationAsync(user, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result> ForgotPasswordAsync(EmailRequest request, CancellationToken cancellationToken = default)
    {
        var user = await FindByEmailAsync(request.Email).ConfigureAwait(false);
        if (user is null || (_options.RequireConfirmedEmail && !user.EmailConfirmed))
            return Result.Success(); // 존재 여부를 노출하지 않는다

        var code = EncodeCode(await _users.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false));
        var link = _services.GetRequiredService<AccountLinkBuilder>().ResetPassword(user.Email!, code);
        await SendAsync(_services.GetRequiredService<IAccountEmailTemplates>().ResetPassword(user.Email!, user.DisplayName, link), cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        var user = await FindByEmailAsync(request.Email).ConfigureAwait(false);
        var code = DecodeCode(request.Code);
        if (user is null || code is null) return Result.Failure(AccountErrors.InvalidLink());

        var result = await _users.ResetPasswordAsync(user, code, request.NewPassword).ConfigureAwait(false);
        if (result.Succeeded)
        {
            // 메일을 받았다는 것은 주소의 주인이라는 뜻이므로 잠금도 함께 푼다.
            await _users.SetLockoutEndDateAsync(user, null).ConfigureAwait(false);
            return Result.Success();
        }

        return result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken))
            ? Result.Failure(AccountErrors.InvalidLink())
            : Result.Failure(ToError(result, passwordField: nameof(ResetPasswordRequest.NewPassword)));
    }

    public async Task<Result> ChangePasswordAsync(string userId, ChangePasswordRequest request, bool refreshCookie, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure(AccountErrors.NotFound());

        var hasPassword = await _users.HasPasswordAsync(user).ConfigureAwait(false);
        var result = hasPassword
            ? await _users.ChangePasswordAsync(user, request.CurrentPassword ?? string.Empty, request.NewPassword).ConfigureAwait(false)
            : await _users.AddPasswordAsync(user, request.NewPassword).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            var wrong = NeoText.Get("account.current_password_wrong");
            return result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch))
                ? Result.Failure(Error.Validation(wrong, new Dictionary<string, string[]> { [nameof(ChangePasswordRequest.CurrentPassword)] = new[] { wrong } }))
                : Result.Failure(ToError(result, passwordField: nameof(ChangePasswordRequest.NewPassword)));
        }

        if (refreshCookie) await _signIn.RefreshSignInAsync(user).ConfigureAwait(false);
        return Result.Success();
    }

    // ─────────────────────────────────────────────── 2단계 인증

    public async Task<Result<TwoFactorStatusDto>> GetTwoFactorStatusAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<TwoFactorStatusDto>(AccountErrors.NotFound());

        return Result.Success(new TwoFactorStatusDto(
            await _users.GetTwoFactorEnabledAsync(user).ConfigureAwait(false),
            await _users.GetAuthenticatorKeyAsync(user).ConfigureAwait(false) is not null,
            await _users.CountRecoveryCodesAsync(user).ConfigureAwait(false)));
    }

    public async Task<Result<TwoFactorSetupDto>> GetAuthenticatorSetupAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<TwoFactorSetupDto>(AccountErrors.NotFound());

        var key = await _users.GetAuthenticatorKeyAsync(user).ConfigureAwait(false);
        if (string.IsNullOrEmpty(key))
        {
            await _users.ResetAuthenticatorKeyAsync(user).ConfigureAwait(false);
            key = await _users.GetAuthenticatorKeyAsync(user).ConfigureAwait(false);
        }

        var issuer = Uri.EscapeDataString(_options.ServiceName);
        var account = Uri.EscapeDataString(user.Email ?? user.UserName ?? user.Id);
        var uri = $"otpauth://totp/{issuer}:{account}?secret={key}&issuer={issuer}&digits=6";
        return Result.Success(new TwoFactorSetupDto(FormatKey(key!), uri));
    }

    public async Task<Result<RecoveryCodesDto>> EnableTwoFactorAsync(string userId, string code, bool refreshCookie, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<RecoveryCodesDto>(AccountErrors.NotFound());

        var valid = await _users.VerifyTwoFactorTokenAsync(user, _users.Options.Tokens.AuthenticatorTokenProvider, NormalizeCode(code)).ConfigureAwait(false);
        if (!valid) return Result.Failure<RecoveryCodesDto>(AccountErrors.TwoFactorInvalid());

        await _users.SetTwoFactorEnabledAsync(user, true).ConfigureAwait(false);
        var codes = await _users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount).ConfigureAwait(false);
        if (refreshCookie) await _signIn.RefreshSignInAsync(user).ConfigureAwait(false);

        _logger.LogInformation("2단계 인증 활성화: {UserId}", user.Id);
        return Result.Success(new RecoveryCodesDto(codes?.ToList() ?? new List<string>()));
    }

    public async Task<Result> DisableTwoFactorAsync(string userId, bool refreshCookie, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure(AccountErrors.NotFound());

        await _users.SetTwoFactorEnabledAsync(user, false).ConfigureAwait(false);
        await _users.ResetAuthenticatorKeyAsync(user).ConfigureAwait(false);
        if (refreshCookie) await _signIn.RefreshSignInAsync(user).ConfigureAwait(false);

        _logger.LogWarning("2단계 인증 해제: {UserId}", user.Id);
        return Result.Success();
    }

    public async Task<Result<RecoveryCodesDto>> RegenerateRecoveryCodesAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<RecoveryCodesDto>(AccountErrors.NotFound());
        if (!await _users.GetTwoFactorEnabledAsync(user).ConfigureAwait(false))
            return Result.Failure<RecoveryCodesDto>(Error.Validation(NeoText.Get("account.two_factor_not_enabled")));

        var codes = await _users.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount).ConfigureAwait(false);
        return Result.Success(new RecoveryCodesDto(codes?.ToList() ?? new List<string>()));
    }

    // ─────────────────────────────────────────────── 소셜 로그인

    public async Task<IReadOnlyList<ExternalProviderDto>> GetExternalProvidersAsync()
        => (await _signIn.GetExternalAuthenticationSchemesAsync().ConfigureAwait(false))
            .Select(s => new ExternalProviderDto(s.Name, s.DisplayName ?? s.Name))
            .ToList();

    public AuthenticationProperties CreateExternalLoginProperties(string provider, string redirectUrl, string? userId = null)
        => _signIn.ConfigureExternalAuthenticationProperties(provider, redirectUrl, userId);

    public async Task<Result> SignInWithExternalLoginAsync(CancellationToken cancellationToken = default)
    {
        var info = await _signIn.GetExternalLoginInfoAsync().ConfigureAwait(false);
        if (info is null) return Result.Failure(AccountErrors.ExternalInfoMissing());

        try
        {
            // bypassTwoFactor: false — 2단계 인증 계정은 외부 로그인 후에도 코드를 입력해야 한다.
            var signedIn = await _signIn.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false).ConfigureAwait(false);
            if (signedIn.Succeeded)
            {
                var existing = await _users.FindByLoginAsync(info.LoginProvider, info.ProviderKey).ConfigureAwait(false);
                if (existing is not null) await TouchLastLoginAsync(existing).ConfigureAwait(false);
                return Result.Success();
            }

            var error = ToError(signedIn, ignoreFailure: true);
            if (error is not null) return Result.Failure(error);

            var created = await CreateExternalUserAsync(info, cancellationToken).ConfigureAwait(false);
            if (created.IsFailure) return Result.Failure(created.Error);

            if (_options.RequireConfirmedEmail && !created.Value.EmailConfirmed)
                return Result.Failure(AccountErrors.EmailNotConfirmed());

            await _signIn.SignInAsync(created.Value, isPersistent: false, info.LoginProvider).ConfigureAwait(false);
            return Result.Success();
        }
        finally
        {
            await _signIn.Context.SignOutAsync(IdentityConstants.ExternalScheme).ConfigureAwait(false);
        }
    }

    public async Task<Result<TokenResponse>> IssueTokenForExternalLoginAsync(CancellationToken cancellationToken = default)
    {
        var info = await _signIn.GetExternalLoginInfoAsync().ConfigureAwait(false);
        if (info is null) return Result.Failure<TokenResponse>(AccountErrors.ExternalInfoMissing());

        try
        {
            var user = await _users.FindByLoginAsync(info.LoginProvider, info.ProviderKey).ConfigureAwait(false);
            if (user is null)
            {
                var created = await CreateExternalUserAsync(info, cancellationToken).ConfigureAwait(false);
                if (created.IsFailure) return Result.Failure<TokenResponse>(created.Error);
                user = created.Value;
            }

            if (await _users.IsLockedOutAsync(user).ConfigureAwait(false)) return Result.Failure<TokenResponse>(AccountErrors.LockedOut());
            if (_options.RequireConfirmedEmail && !user.EmailConfirmed) return Result.Failure<TokenResponse>(AccountErrors.EmailNotConfirmed());

            // 브라우저 왕복 중에는 2단계 코드를 받을 수 없으므로 앱의 이메일 + 코드 로그인으로 안내한다.
            if (await _users.GetTwoFactorEnabledAsync(user).ConfigureAwait(false))
                return Result.Failure<TokenResponse>(new Error("account.two_factor_external_unsupported", NeoText.Get("account.two_factor_external_unsupported"), ErrorType.Forbidden));

            return await IssueAsync(user, deviceName: null, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await _signIn.Context.SignOutAsync(IdentityConstants.ExternalScheme).ConfigureAwait(false);
        }
    }

    public async Task<Result> LinkExternalLoginAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure(AccountErrors.NotFound());

        try
        {
            var info = await _signIn.GetExternalLoginInfoAsync(user.Id).ConfigureAwait(false);
            if (info is null) return Result.Failure(AccountErrors.ExternalInfoMissing());

            var result = await _users.AddLoginAsync(user, info).ConfigureAwait(false);
            if (!result.Succeeded)
                return Result.Failure(Error.Conflict("account.login_already_linked", NeoText.Get("account.login_already_linked", info.ProviderDisplayName ?? info.LoginProvider)));

            return Result.Success();
        }
        finally
        {
            await _signIn.Context.SignOutAsync(IdentityConstants.ExternalScheme).ConfigureAwait(false);
        }
    }

    public async Task<Result> UnlinkExternalLoginAsync(string userId, string provider, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure(AccountErrors.NotFound());

        var logins = await _users.GetLoginsAsync(user).ConfigureAwait(false);
        var login = logins.FirstOrDefault(l => l.LoginProvider == provider);
        if (login is null) return Result.Success();

        // 마지막 로그인 수단은 끊지 않는다 (비밀번호도 없으면 다시 들어올 방법이 없음).
        if (logins.Count == 1 && !await _users.HasPasswordAsync(user).ConfigureAwait(false))
            return Result.Failure(Error.Validation(NeoText.Get("account.last_login_method")));

        var result = await _users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey).ConfigureAwait(false);
        if (!result.Succeeded) return Result.Failure(ToError(result));

        await _signIn.RefreshSignInAsync(user).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<AccountLoginsDto>> GetLoginsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await _users.FindByIdAsync(userId).ConfigureAwait(false);
        if (user is null) return Result.Failure<AccountLoginsDto>(AccountErrors.NotFound());

        var providers = await GetExternalProvidersAsync().ConfigureAwait(false);
        var linked = (await _users.GetLoginsAsync(user).ConfigureAwait(false)).Select(l => l.LoginProvider).ToHashSet();

        return Result.Success(new AccountLoginsDto(
            await _users.HasPasswordAsync(user).ConfigureAwait(false),
            providers.Where(p => linked.Contains(p.Name)).ToList(),
            providers.Where(p => !linked.Contains(p.Name)).ToList()));
    }

    // ─────────────────────────────────────────────── 내부

    /// <summary>
    /// 처음 들어온 외부 계정으로 가입한다. 같은 이메일의 기존 계정에는 자동으로 연결하지 않는다
    /// (외부 계정의 이메일이 검증되지 않았을 수 있어 계정 탈취 위험).
    /// </summary>
    private async Task<Result<TUser>> CreateExternalUserAsync(ExternalLoginInfo info, CancellationToken cancellationToken)
    {
        var providerName = info.ProviderDisplayName ?? info.LoginProvider;
        var email = info.Principal.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrWhiteSpace(email))
            return Result.Failure<TUser>(Error.Validation(NeoText.Get("account.external_email_required", providerName)));

        if (await _users.FindByEmailAsync(email).ConfigureAwait(false) is not null)
            return Result.Failure<TUser>(Error.Conflict("account.external_email_exists", NeoText.Get("account.external_email_exists", email, providerName)));

        var user = new TUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = _options.TrustedExternalEmailProviders.Contains(info.LoginProvider, StringComparer.OrdinalIgnoreCase),
            DisplayName = info.Principal.FindFirstValue(ClaimTypes.Name),
            CreatedAtUtc = _clock.UtcNow,
            LastLoginAtUtc = _clock.UtcNow,
        };

        var created = await _users.CreateAsync(user).ConfigureAwait(false);
        if (created.Succeeded) created = await _users.AddLoginAsync(user, info).ConfigureAwait(false);
        if (!created.Succeeded) return Result.Failure<TUser>(ToError(created));

        _logger.LogInformation("외부 로그인 가입: {UserId} ({Provider})", user.Id, info.LoginProvider);
        await NotifyCreatedAsync(user, cancellationToken).ConfigureAwait(false);
        if (!user.EmailConfirmed && _options.SendConfirmationEmail)
            await SendConfirmationAsync(user, cancellationToken).ConfigureAwait(false);

        return Result.Success(user);
    }

    private async Task<Result> VerifySecondFactorAsync(TUser user, string? code, string? recoveryCode)
    {
        if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(recoveryCode))
            return Result.Failure(AccountErrors.TwoFactorRequired());

        var ok = !string.IsNullOrWhiteSpace(code)
            ? await _users.VerifyTwoFactorTokenAsync(user, _users.Options.Tokens.AuthenticatorTokenProvider, NormalizeCode(code)).ConfigureAwait(false)
            : (await _users.RedeemTwoFactorRecoveryCodeAsync(user, NormalizeRecoveryCode(recoveryCode!)).ConfigureAwait(false)).Succeeded;

        if (ok)
        {
            await _users.ResetAccessFailedCountAsync(user).ConfigureAwait(false);
            return Result.Success();
        }

        // 틀린 코드도 실패 횟수에 넣어 무차별 대입을 잠금으로 막는다.
        await _users.AccessFailedAsync(user).ConfigureAwait(false);
        return Result.Failure(await _users.IsLockedOutAsync(user).ConfigureAwait(false) ? AccountErrors.LockedOut() : AccountErrors.TwoFactorInvalid());
    }

    /// <summary>
    /// 액세스 토큰(JWT) + 리프레시 토큰을 발급한다.
    /// familyId · refreshTokenId 는 회전(token/refresh)에서만 준다 — 같은 로그인 사슬을 잇고, 이전 토큰이 가리킬 새 토큰 ID 를 맞춘다.
    /// </summary>
    private async Task<Result<TokenResponse>> IssueAsync(
        TUser user, string? deviceName, Guid? familyId = null, Guid? refreshTokenId = null, bool touchLastLogin = true, CancellationToken cancellationToken = default)
    {
        var tokens = _services.GetService<IJwtTokenService>();
        if (tokens is null)
            return Result.Failure<TokenResponse>(Error.Failure("account.jwt_disabled", NeoText.Get("account.jwt_disabled")));

        // 제재 중이면 어떤 로그인(비밀번호 · 게스트 · 외부 토큰 · 갱신)으로도 토큰을 주지 않는다
        if (await SanctionedAsync(user, cancellationToken).ConfigureAwait(false) is { } sanctioned) return Result.Failure<TokenResponse>(sanctioned);

        if (touchLastLogin) await TouchLastLoginAsync(user).ConfigureAwait(false);
        var dto = await ToDtoAsync(user).ConfigureAwait(false);
        var claims = dto.DisplayName is null ? null : new[] { new Claim("display_name", dto.DisplayName) };
        var token = tokens.CreateToken(user.Id, user.Email, dto.Roles, claims);
        var response = new TokenResponse(token.Token, token.ExpiresAtUtc, dto);

        // 리프레시 토큰: 저장소가 있고 Neo:Jwt:RefreshTokenDays > 0 일 때만
        var store = _services.GetService<IRefreshTokenStore>();
        var days = _services.GetService<JwtOptions>()?.RefreshTokenDays ?? 0;
        if (store is null || days <= 0) return Result.Success(response);

        var raw = RefreshTokenValues.Create();
        var now = _clock.UtcNow;
        var refresh = new NeoRefreshToken
        {
            Id = refreshTokenId ?? Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = RefreshTokenValues.Hash(raw),
            FamilyId = familyId ?? Guid.NewGuid(),
            SecurityStamp = await _users.GetSecurityStampAsync(user).ConfigureAwait(false),
            DeviceName = DeviceNameOf(deviceName),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddDays(days),
        };
        await store.AddAsync(refresh, cancellationToken).ConfigureAwait(false);
        return Result.Success(response with { RefreshToken = raw, RefreshExpiresAtUtc = refresh.ExpiresAtUtc });
    }

    // ─────────────────────────────────────────────── 리프레시 토큰

    public async Task<Result<TokenResponse>> RefreshTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        var store = _services.GetService<IRefreshTokenStore>();
        if (store is null || string.IsNullOrWhiteSpace(request.RefreshToken))
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        var now = _clock.UtcNow;
        var current = await store.FindByHashAsync(RefreshTokenValues.Hash(request.RefreshToken.Trim()), cancellationToken).ConfigureAwait(false);
        if (current is null) return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        var viaGrace = false;
        if (current.RevokedAtUtc is not null)
        {
            // 회전된 토큰이 짧은 유예 시간 안에 다시 왔고 후속 토큰이 아직 쓰이지 않았다 = 응답을 못 받은 클라이언트의 재시도.
            // 후속 토큰을 대신 회전한다 (후속 토큰 원문은 저장하지 않으므로 돌려줄 수 없다 — 새 쌍을 발급하고 후속 토큰은 폐기).
            var (successor, inFlight) = await GraceSuccessorAsync(store, current, now, cancellationToken).ConfigureAwait(false);
            if (successor is null)
            {
                // 이미 회전된 토큰이 다시 왔다 = 누군가 옛 토큰을 갖고 있다 (탈취 의심). 정상 사용자도 다시 로그인해야 하지만 공격자를 끊는다.
                // 단, 회전이 아직 끝나지 않았으면(후속 토큰이 저장되기 전) 재사용이 아니라 동시 요청이다 — 폐기하면 곧 저장될 후속 토큰까지 지운다.
                if (!inFlight && current.ReplacedByTokenId is not null && current.RevokedReason is (RefreshTokenValues.Rotated or RefreshTokenValues.Retried))
                {
                    var revoked = await store.RevokeFamilyAsync(current.FamilyId, now, RefreshTokenValues.Reuse, cancellationToken).ConfigureAwait(false);
                    _logger.LogWarning("리프레시 토큰 재사용 감지 — 같은 로그인의 토큰 {Count}개 폐기: {UserId} (family {FamilyId})", revoked, current.UserId, current.FamilyId);
                }

                return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());
            }

            _logger.LogInformation("리프레시 토큰 유예 시간 안의 재요청 — 후속 토큰을 회전: {UserId} (family {FamilyId})", current.UserId, current.FamilyId);
            current = successor;
            viaGrace = true;
        }

        if (current.ExpiresAtUtc <= now) return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        var user = await _users.FindByIdAsync(current.UserId).ConfigureAwait(false);
        if (user is null)
        {
            await store.RevokeFamilyAsync(current.FamilyId, now, RefreshTokenValues.UserRejected, cancellationToken).ConfigureAwait(false);
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());
        }

        if (await _users.IsLockedOutAsync(user).ConfigureAwait(false)) return Result.Failure<TokenResponse>(AccountErrors.LockedOut());
        if (MustConfirmEmail(user)) return Result.Failure<TokenResponse>(AccountErrors.EmailNotConfirmed());

        // 제재 중: 회전하지 않고 거절한다 — 리프레시 토큰은 그대로 두어 기간이 끝나면 다시 쓸 수 있다
        if (await SanctionedAsync(user, cancellationToken).ConfigureAwait(false) is { } sanctioned) return Result.Failure<TokenResponse>(sanctioned);

        // 비밀번호 변경·재설정, 2단계 인증 변경, 소셜 연결 해제 등으로 보안 스탬프가 바뀌면 그 전에 받은 리프레시 토큰은 모두 무효
        if (!string.Equals(current.SecurityStamp, await _users.GetSecurityStampAsync(user).ConfigureAwait(false), StringComparison.Ordinal))
        {
            await store.RevokeFamilyAsync(current.FamilyId, now, RefreshTokenValues.StampChanged, cancellationToken).ConfigureAwait(false);
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());
        }

        // 회전: 이전 토큰을 먼저 폐기(조건부) — 같은 토큰으로 동시에 갱신하면 한쪽만 성공한다.
        // 유예 재요청이 후속 토큰을 대신 회전했으면 retried 로 적는다 — 후속 토큰의 주인이 쓴 것(rotated, 재사용 판단 근거)과 구분한다.
        var nextId = Guid.NewGuid();
        var reason = viaGrace ? RefreshTokenValues.Retried : RefreshTokenValues.Rotated;
        if (!await store.TryRevokeAsync(current.Id, now, reason, nextId, cancellationToken).ConfigureAwait(false))
            return Result.Failure<TokenResponse>(AccountErrors.RefreshInvalid());

        return await IssueAsync(user, current.DeviceName, current.FamilyId, nextId, touchLastLogin: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 유예 시간 안에 다시 온 회전된 토큰이면 지금 살아 있는 후속 토큰을, 아니면 null.
    /// <para>
    /// 왜 후속 토큰을 회전하나: 서버는 토큰 원문을 저장하지 않아 잃어버린 응답(후속 토큰)을 다시 줄 수 없다. 대신 후속 토큰을 조건부로 폐기하고
    /// 새 쌍을 발급한다 — family 안에 살아 있는 토큰은 언제나 하나뿐이고, 동시에 두 요청이 와도 조건부 UPDATE 로 한쪽만 성공한다.
    /// 후속 토큰을 그 주인이 썼다면(rotated) 정상 클라이언트가 응답을 받았다는 뜻이므로 옛 토큰은 재사용으로 본다.
    /// 같은 옛 토큰의 다른 유예 재요청이 후속 토큰을 대신 회전했다면(retried) 그 다음 후속 토큰으로 따라간다 — 같은 토큰으로 여러 요청이
    /// 동시에 오는 경우(앱이 여러 곳에서 동시에 갱신)다.
    /// 유예 시간 안에 옛 토큰을 훔친 공격자도 이 길로 새 쌍을 받을 수 있지만, 그러면 정상 클라이언트의 후속 토큰이 폐기되어
    /// 다음 갱신이 재사용으로 감지되고(유예 밖) family 가 통째로 폐기된다 — 창은 RefreshReuseGraceSeconds 로 좁게 둔다.
    /// </para>
    /// <para>
    /// InFlight: 따라간 후속 토큰이 아직 저장되지 않았다. 회전은 옛 토큰 폐기(후속 Id 기록) 뒤에 후속 토큰을 저장하므로
    /// 그 사이에 온 동시 요청이다 — 재사용으로 보면 곧 저장될 후속 토큰까지 폐기되어 살아 있는 토큰이 하나도 남지 않는다.
    /// </para>
    /// </summary>
    private async Task<(NeoRefreshToken? Successor, bool InFlight)> GraceSuccessorAsync(IRefreshTokenStore store, NeoRefreshToken rotated, DateTime now, CancellationToken cancellationToken)
    {
        var grace = _services.GetService<JwtOptions>()?.RefreshReuseGraceSeconds ?? 0;
        if (grace <= 0) return (null, false);

        var node = rotated;
        for (var hop = 0; hop < MaxGraceHops; hop++)
        {
            if (node.RevokedReason is not (RefreshTokenValues.Rotated or RefreshTokenValues.Retried)
                || node.ReplacedByTokenId is not { } successorId
                || node.RevokedAtUtc is not { } rotatedAt
                || now - rotatedAt > TimeSpan.FromSeconds(grace))
                return (null, false);

            var successor = await store.FindByIdAsync(successorId, cancellationToken).ConfigureAwait(false);
            if (successor is null) return (null, true);
            if (successor.RevokedAtUtc is null) return (successor, false);
            if (successor.RevokedReason != RefreshTokenValues.Retried) return (null, false); // 주인이 썼다 → 재사용
            node = successor;
        }

        return (null, false);
    }

    /// <summary>유예 재요청이 따라갈 회전 사슬의 최대 길이 (유예 시간 안에 같은 토큰으로 이만큼 넘게 재요청하면 재사용으로 본다).</summary>
    private const int MaxGraceHops = 8;

    public async Task<Result> RevokeTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        var store = _services.GetService<IRefreshTokenStore>();
        if (store is null || string.IsNullOrWhiteSpace(request.RefreshToken)) return Result.Success();

        // 이 기기의 로그인 사슬 전체를 끊는다. 토큰이 없거나 이미 폐기됐어도 성공 (토큰 존재 여부를 알리지 않는다)
        var current = await store.FindByHashAsync(RefreshTokenValues.Hash(request.RefreshToken.Trim()), cancellationToken).ConfigureAwait(false);
        if (current is not null)
            await store.RevokeFamilyAsync(current.FamilyId, _clock.UtcNow, RefreshTokenValues.Logout, cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<int> RevokeAllTokensAsync(string userId, CancellationToken cancellationToken = default)
    {
        var store = _services.GetService<IRefreshTokenStore>();
        return store is null ? 0 : await store.RevokeAllForUserAsync(userId, _clock.UtcNow, RefreshTokenValues.Logout, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendConfirmationAsync(TUser user, CancellationToken cancellationToken)
    {
        var code = EncodeCode(await _users.GenerateEmailConfirmationTokenAsync(user).ConfigureAwait(false));
        var link = _services.GetRequiredService<AccountLinkBuilder>().ConfirmEmail(user.Id, code);
        await SendAsync(_services.GetRequiredService<IAccountEmailTemplates>().ConfirmEmail(user.Email!, user.DisplayName, link), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>메일 발송 실패가 가입/요청 자체를 실패시키지 않게 한다 (재발송 가능).</summary>
    private async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await _services.GetRequiredService<IEmailSender>().SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "회원 메일 발송 실패: {Subject}", message.Subject);
        }
    }

    private Task<TUser?> FindByEmailAsync(string? email)
        => string.IsNullOrWhiteSpace(email) ? Task.FromResult<TUser?>(null) : _users.FindByEmailAsync(email.Trim());

    private async Task TouchLastLoginAsync(TUser user)
    {
        user.LastLoginAtUtc = _clock.UtcNow;
        await _users.UpdateAsync(user).ConfigureAwait(false);
    }

    private async Task<UserDto> ToDtoAsync(TUser user)
    {
        var roles = await _users.GetRolesAsync(user).ConfigureAwait(false);
        return new UserDto(user.Id, user.Email ?? string.Empty, user.DisplayName, roles.ToList(), user.EmailConfirmed) { IsGuest = await IsGuestAsync(user).ConfigureAwait(false) };
    }

    private static Error? ToError(SignInResult result, bool ignoreFailure = false)
    {
        if (result.Succeeded) return null;
        if (result.RequiresTwoFactor) return AccountErrors.TwoFactorRequired();
        if (result.IsLockedOut) return AccountErrors.LockedOut();
        if (result.IsNotAllowed) return AccountErrors.EmailNotConfirmed();
        return ignoreFailure ? null : AccountErrors.InvalidCredentials();
    }

    private static string? DeviceNameOf(string? deviceName)
    {
        var name = deviceName?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        return name.Length > 100 ? name[..100] : name;
    }

    /// <summary>"123 456" / "abcd-efgh" 처럼 사람이 입력한 코드에서 공백·하이픈을 없앤다.</summary>
    private static string NormalizeCode(string code) => code.Replace(" ", string.Empty).Replace("-", string.Empty);

    /// <summary>복구 코드는 Identity 가 "XXXXX-XXXXX" 형태 그대로 저장하므로 하이픈은 남기고 공백만 없앤다.</summary>
    private static string NormalizeRecoveryCode(string code) => code.Trim().Replace(" ", string.Empty);

    /// <summary>인증 앱에 손으로 입력하기 쉽게 4자씩 끊는다.</summary>
    private static string FormatKey(string key)
        => string.Join(' ', Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4)))).ToLowerInvariant();

    /// <summary>메일 링크에 넣기 위해 토큰을 Base64Url 로 감싼다.</summary>
    private static string EncodeCode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private static string? DecodeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>IdentityResult 오류를 필드별 검증 오류로 변환한다 (폼에 그대로 표시).</summary>
    /// <summary>
    /// 가입 훅 (<see cref="INeoUserCreatedHandler"/>) 을 부른다 — 새 회원의 소유자 범위(<see cref="IOwnerScope.As"/>) 안에서.
    /// 훅이 실패해도 가입은 그대로 성공하고 오류는 로그에 남긴다 (회원 행은 이미 만들어졌다).
    /// </summary>
    private async Task NotifyCreatedAsync(TUser user, CancellationToken cancellationToken)
    {
        var handlers = _services.GetServices<INeoUserCreatedHandler>().ToList();
        if (handlers.Count == 0) return;

        using var scope = _services.GetService<IOwnerScope>()?.As(user.Id);
        var created = new NeoUserCreated(user.Id, user.Email, user.DisplayName);
        foreach (var handler in handlers)
        {
            try
            {
                await handler.OnUserCreatedAsync(created, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "가입 훅 {Handler} 실패: {UserId}", handler.GetType().Name, user.Id);
            }
        }
    }

    private static Error ToError(IdentityResult result, string passwordField = nameof(RegisterRequest.Password))
    {
        var details = result.Errors
            .GroupBy(e => e.Code switch
            {
                var c when c.StartsWith("Password", StringComparison.Ordinal) => passwordField,
                var c when c.Contains("Email", StringComparison.Ordinal) || c.Contains("UserName", StringComparison.Ordinal) => nameof(RegisterRequest.Email),
                _ => string.Empty,
            })
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());

        var duplicate = result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName");
        return duplicate
            ? new Error("account.duplicate", details.Values.First()[0], ErrorType.Conflict) { Details = details }
            : Error.Validation(NeoText.Get("neo.error.validation"), details);
    }
}
