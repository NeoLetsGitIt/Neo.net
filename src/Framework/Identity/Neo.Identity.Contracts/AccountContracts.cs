namespace Neo.Identity.Contracts;

/// <summary>회원 가입 요청.</summary>
public sealed class RegisterRequest
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
}

/// <summary>로그인 요청 (쿠키 로그인 / 토큰 발급 공용).</summary>
public sealed class LoginRequest
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool RememberMe { get; set; }

    /// <summary>토큰 발급 시: 2단계 인증이 켜진 계정의 인증 앱 코드 (6자리).</summary>
    public string? TwoFactorCode { get; set; }

    /// <summary>토큰 발급 시: 인증 앱 대신 쓰는 복구 코드 (한 번만 사용 가능).</summary>
    public string? RecoveryCode { get; set; }

    /// <summary>토큰 발급 시: 리프레시 토큰에 기록할 기기 이름 (선택, 예: "Galaxy S24 · Unity"). 기기별 로그아웃·감사용.</summary>
    public string? DeviceName { get; set; }
}

/// <summary>리프레시 토큰 갱신(POST token/refresh) · 폐기(POST token/revoke) 요청.</summary>
public sealed class RefreshTokenRequest
{
    public string RefreshToken { get; set; } = string.Empty;
}

/// <summary>2단계 인증 코드 (활성화 확인, 쿠키 로그인 2단계).</summary>
public sealed class TwoFactorCodeRequest
{
    public string Code { get; set; } = string.Empty;
    public bool RememberMe { get; set; }

    /// <summary>이 브라우저에서는 다음부터 코드를 묻지 않는다.</summary>
    public bool RememberMachine { get; set; }
}

public sealed record TwoFactorStatusDto(bool Enabled, bool HasAuthenticator, int RecoveryCodesLeft);

/// <summary>인증 앱 등록 정보. AuthenticatorUri 를 QR 코드로 보여 주거나 SharedKey 를 직접 입력한다.</summary>
public sealed record TwoFactorSetupDto(string SharedKey, string AuthenticatorUri);

/// <summary>복구 코드 (발급 직후 한 번만 보여 준다).</summary>
public sealed record RecoveryCodesDto(IReadOnlyList<string> Codes);

/// <summary>이메일 하나만 받는 요청 (인증 메일 재발송, 비밀번호 찾기).</summary>
public sealed class EmailRequest
{
    public string Email { get; set; } = string.Empty;
}

/// <summary>이메일 인증 (메일 링크의 userId, code).</summary>
public sealed class ConfirmEmailRequest
{
    public string UserId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
}

/// <summary>비밀번호 재설정 (메일 링크의 code + 새 비밀번호).</summary>
public sealed class ResetPasswordRequest
{
    public string Email { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
}

/// <summary>로그인한 사용자의 비밀번호 변경. 소셜 로그인으로만 가입해 비밀번호가 없으면 CurrentPassword 는 비워 둔다.</summary>
public sealed class ChangePasswordRequest
{
    public string? CurrentPassword { get; set; }
    public string NewPassword { get; set; } = string.Empty;
}

public sealed record UserDto(string Id, string Email, string? DisplayName, IReadOnlyList<string> Roles, bool EmailConfirmed = false);

/// <summary>외부 로그인 제공자 (화면 버튼 표시용).</summary>
public sealed record ExternalProviderDto(string Name, string DisplayName);

/// <summary>계정에 연결된 로그인 수단.</summary>
public sealed record AccountLoginsDto(bool HasPassword, IReadOnlyList<ExternalProviderDto> Linked, IReadOnlyList<ExternalProviderDto> Available);

/// <summary>
/// POST /api/account/token · token/refresh 응답.
/// 리프레시 토큰은 서버에 Neo:Jwt:SigningKey 가 있고 Neo:Jwt:RefreshTokenDays &gt; 0 일 때만 들어 있다 (없으면 null — 기존 클라이언트 호환).
/// </summary>
public sealed record TokenResponse(string AccessToken, DateTime ExpiresAtUtc, UserDto User)
{
    /// <summary>액세스 토큰이 만료되면 token/refresh 로 새 토큰을 받는 데 쓴다. 한 번 쓰면 바뀐다(회전) — 응답의 새 값으로 바꿔 저장할 것.</summary>
    public string? RefreshToken { get; init; }

    public DateTime? RefreshExpiresAtUtc { get; init; }
}

/// <summary>회원 API/화면 경로 (서버 매핑과 클라이언트 호출이 같은 상수를 쓴다).</summary>
public static class AccountRoutes
{
    public const string Register = "api/account/register";
    public const string Token = "api/account/token";

    /// <summary>리프레시 토큰 → 새 액세스 토큰 + 새 리프레시 토큰 (이전 리프레시 토큰은 폐기 — 회전).</summary>
    public const string TokenRefresh = "api/account/token/refresh";

    /// <summary>리프레시 토큰 폐기 (이 기기 로그아웃). 토큰이 없거나 이미 폐기됐어도 204.</summary>
    public const string TokenRevoke = "api/account/token/revoke";

    /// <summary>쿠키 로그인 (같은 출처의 SPA). 앱·외부 클라이언트는 Token 을 쓴다.</summary>
    public const string Login = "api/account/login";
    public const string LoginTwoFactor = "api/account/login/2fa";
    public const string LoginRecovery = "api/account/login/recovery";
    public const string SignOut = "api/account/logout";

    public const string Me = "api/account/me";
    public const string ConfirmEmail = "api/account/confirm-email";
    public const string ResendConfirmation = "api/account/resend-confirmation";
    public const string ForgotPassword = "api/account/forgot-password";
    public const string ResetPassword = "api/account/reset-password";
    public const string ChangePassword = "api/account/change-password";
    public const string ExternalProviders = "api/account/external-providers";

    public const string TwoFactor = "api/account/2fa";
    public const string TwoFactorSetup = "api/account/2fa/setup";
    public const string TwoFactorEnable = "api/account/2fa/enable";
    public const string TwoFactorDisable = "api/account/2fa/disable";
    public const string TwoFactorRecoveryCodes = "api/account/2fa/recovery-codes";

    /// <summary>앱 소셜 로그인: 시스템 브라우저(WebAuthenticator)로 연다 → 끝나면 앱 주소로 토큰을 돌려준다.</summary>
    public static string MobileLogin(string provider, string redirectUri)
        => $"account/mobile-login/{Uri.EscapeDataString(provider)}?redirectUri={Uri.EscapeDataString(redirectUri)}";

    public const string MobileCallback = "account/mobile-callback";

    public const string Logout = "account/logout";
    public const string ExternalLogin = "account/external-login";
    public const string ExternalCallback = "account/external-callback";
    public const string LinkExternal = "account/link-external";
    public const string LinkExternalCallback = "account/link-external-callback";
    public const string UnlinkExternal = "account/unlink-external";

    /// <summary>메일 링크가 여는 화면 경로.</summary>
    public const string ConfirmEmailPage = "account/confirm-email";
    public const string ResetPasswordPage = "account/reset-password";
}
