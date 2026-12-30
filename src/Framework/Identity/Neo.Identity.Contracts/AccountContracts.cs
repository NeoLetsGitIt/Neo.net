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

/// <summary>
/// 게스트(기기) 로그인 (POST guest). 클라이언트가 처음 실행할 때 만든 기기 ID 와 기기 비밀값을 보낸다 —
/// 처음 보는 기기 ID 면 이메일 없는 게스트 계정을 만들고, 이미 있으면 비밀값을 확인해 로그인한다. 서버는 비밀값의 해시만 저장한다.
/// </summary>
public sealed class GuestLoginRequest
{
    /// <summary>기기 ID (8~100자, 영문·숫자·-·_). 앱 설치마다 한 번 만든다 (예: Guid "N" 형식).</summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>기기 비밀값 (32자 이상 난수, 예: 32바이트 Base64Url). 잃어버리면 게스트 계정에 다시 들어올 수 없다 — 그 전에 승격을 권한다.</summary>
    public string DeviceSecret { get; set; } = string.Empty;

    /// <summary>리프레시 토큰에 기록할 기기 이름 (선택).</summary>
    public string? DeviceName { get; set; }

    /// <summary>
    /// 표시 이름 (선택). 이 기기로 **처음 가입할 때만** 쓰인다 — 이미 있는 게스트면 무시한다 (바꾸려면 <c>PUT api/account/me/display-name</c>).
    /// 규칙(Neo:Identity:DisplayName)에 맞지 않으면 400.
    /// </summary>
    public string? DisplayName { get; set; }
}

/// <summary>표시 이름 바꾸기 (PUT api/account/me/display-name, 로그인 필요). 게스트도 된다.</summary>
public sealed class ChangeDisplayNameRequest
{
    /// <summary>새 표시 이름 — 앞뒤 공백은 잘라 낸다. 길이 · 글자 · 필터 · (켜면) 고유성은 Neo:Identity:DisplayName.</summary>
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>게스트 승격 (POST guest/upgrade, 로그인 필요): 같은 사용자 ID 를 유지한 채 이메일·비밀번호 계정으로 바꾼다.</summary>
public sealed class GuestUpgradeRequest
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? DisplayName { get; set; }

    /// <summary>새로 발급할 리프레시 토큰의 기기 이름 (선택).</summary>
    public string? DeviceName { get; set; }
}

/// <summary>
/// 네이티브 ID 토큰 로그인 (POST external-token) · 연결 (POST external-token/link).
/// 게임·앱이 기기의 네이티브 로그인 SDK(Sign in with Apple, Google Sign-In)로 받은 OIDC ID 토큰을 서버가 검증한다.
/// </summary>
public sealed class ExternalTokenRequest
{
    /// <summary>제공자: <see cref="ExternalTokenProviders.Apple"/> 또는 <see cref="ExternalTokenProviders.Google"/> (대소문자 무시).</summary>
    public string Provider { get; set; } = string.Empty;

    public string IdToken { get; set; } = string.Empty;

    /// <summary>
    /// 로그인 요청에 넣었던 nonce 원문 (재전송 방지, 선택). 토큰의 nonce 가 이 값이거나 이 값의 SHA-256(16진수)이면 통과한다
    /// (Sign in with Apple 은 보통 SHA-256 을 요청에 넣는다).
    /// </summary>
    public string? Nonce { get; set; }

    /// <summary>처음 가입할 때 쓸 표시 이름 (선택 — Apple 은 이름을 토큰이 아니라 첫 로그인 응답에만 준다).</summary>
    public string? DisplayName { get; set; }

    /// <summary>2단계 인증이 켜진 계정: 인증 앱 코드 또는 복구 코드 (없으면 account.two_factor_required).</summary>
    public string? TwoFactorCode { get; set; }

    public string? RecoveryCode { get; set; }

    public string? DeviceName { get; set; }
}

/// <summary>네이티브 ID 토큰 제공자 이름 (외부 로그인 연결 이름 — 웹 OAuth 로그인과 같은 이름이라 웹·앱이 같은 연결을 쓴다).</summary>
public static class ExternalTokenProviders
{
    public const string Apple = "Apple";
    public const string Google = "Google";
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

public sealed record UserDto(string Id, string Email, string? DisplayName, IReadOnlyList<string> Roles, bool EmailConfirmed = false)
{
    /// <summary>게스트(기기) 계정 — 이메일·비밀번호가 없다. 승격(guest/upgrade 또는 ID 토큰 연결)하면 false.</summary>
    public bool IsGuest { get; init; }
}

/// <summary>외부 로그인 제공자 (화면 버튼 표시용).</summary>
public sealed record ExternalProviderDto(string Name, string DisplayName);

/// <summary>로그인한 계정에 소셜 계정을 연결하기 시작한다 (POST external-login/{provider}/link).</summary>
public sealed class ExternalLinkRequest
{
    /// <summary>끝난 뒤 돌아올 주소. 쿠키 로그인이면 같은 사이트의 경로, 토큰 로그인이면 서버 설정 Neo:Identity:MobileRedirectUris 에 있는 주소.</summary>
    public string? ReturnUrl { get; set; }

    /// <summary>클라이언트가 만든 임의 값. 토큰과 함께 그대로 돌려준다 — 자기가 시작한 로그인인지 확인하는 데 쓴다.</summary>
    public string? State { get; set; }
}

/// <summary>브라우저를 보낼 제공자의 로그인 주소.</summary>
public sealed record ExternalLinkDto(string Url);

/// <summary>앱 소셜 로그인(mobile-login?link=true)이 앱 주소로 돌려준 표. 몇 분 동안만 쓸 수 있다.</summary>
public sealed record ExternalLinkTicketRequest(string Ticket, string? DeviceName = null);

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

    /// <summary>게스트(기기) 로그인 — 처음이면 게스트 계정 생성 (Neo:Identity:Guest:Enabled 일 때만).</summary>
    public const string Guest = "api/account/guest";

    /// <summary>로그인한 게스트를 이메일·비밀번호 계정으로 승격 (같은 사용자 ID).</summary>
    public const string GuestUpgrade = "api/account/guest/upgrade";

    /// <summary>네이티브 ID 토큰(Apple · Google) 로그인 — 처음이면 가입.</summary>
    public const string ExternalToken = "api/account/external-token";

    /// <summary>로그인한 계정에 네이티브 ID 토큰의 외부 로그인을 연결 (게스트면 승격).</summary>
    public const string ExternalTokenLink = "api/account/external-token/link";

    /// <summary>쿠키 로그인 (같은 출처의 SPA). 앱·외부 클라이언트는 Token 을 쓴다.</summary>
    public const string Login = "api/account/login";
    public const string LoginTwoFactor = "api/account/login/2fa";
    public const string LoginRecovery = "api/account/login/recovery";
    public const string SignOut = "api/account/logout";

    public const string Me = "api/account/me";

    /// <summary>표시 이름 바꾸기 (PUT, 로그인 필요) → 바뀐 <see cref="UserDto"/>.</summary>
    public const string DisplayName = "api/account/me/display-name";
    public const string ConfirmEmail = "api/account/confirm-email";
    public const string ResendConfirmation = "api/account/resend-confirmation";
    public const string ForgotPassword = "api/account/forgot-password";
    public const string ResetPassword = "api/account/reset-password";
    public const string ChangePassword = "api/account/change-password";
    public const string ExternalProviders = "api/account/external-providers";

    /// <summary>연결된 로그인 수단 (GET). 하나를 끊을 때는 DELETE {Logins}/{provider}.</summary>
    public const string Logins = "api/account/logins";

    /// <summary>로그인한 계정에 소셜 계정을 연결하기 시작한다 (POST) → 브라우저를 보낼 주소. 게스트면 승격된다.</summary>
    public const string ExternalLoginLink = "api/account/external-login/{provider}/link";

    /// <summary>앱에서 로그인한 계정에 소셜 계정을 연결한다 (POST) — 폰의 브라우저를 다녀와 받은 표(link_ticket)로. 게스트면 승격된다.</summary>
    public const string ExternalLinkTicket = "api/account/external-login/link-ticket";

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

    /// <summary>웹 화면(React 등)의 소셜 로그인: 브라우저를 이 주소로 보낸다 → 끝나면 쿠키 로그인된 채 returnUrl 로, 실패하면 errorUrl#error=… 로 돌아온다.</summary>
    public static string ExternalLoginStart(string provider, string returnUrl, string errorUrl, bool rememberMe = true)
        => $"{ExternalLogin}/{Uri.EscapeDataString(provider)}?returnUrl={Uri.EscapeDataString(returnUrl)}&errorUrl={Uri.EscapeDataString(errorUrl)}&rememberMe={(rememberMe ? "true" : "false")}";

    public const string ExternalCallback = "account/external-callback";
    public const string LinkExternal = "account/link-external";
    public const string LinkExternalCallback = "account/link-external-callback";
    public const string UnlinkExternal = "account/unlink-external";

    /// <summary>메일 링크가 여는 화면 경로.</summary>
    public const string ConfirmEmailPage = "account/confirm-email";
    public const string ResetPasswordPage = "account/reset-password";
}
