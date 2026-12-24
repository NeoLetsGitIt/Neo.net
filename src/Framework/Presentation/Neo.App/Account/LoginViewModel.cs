using System.Collections.ObjectModel;
using System.Globalization;
using Neo.App.Mvvm;
using Neo.App.Session;
using Neo.App.Settings;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Identity.Contracts;

namespace Neo.App.Account;

/// <summary>앱 로그인 설정 (AddNeoAppAccount 로 등록).</summary>
public sealed class NeoAppAccountOptions
{
    /// <summary>로그인에 성공하면 갈 화면 경로 (예: MAUI Shell "//heroes").</summary>
    public string HomeRoute { get; set; } = "//home";

    /// <summary>
    /// 소셜 로그인 후 서버가 토큰을 돌려줄 앱 주소 (예: "neoheroes://auth").
    /// 서버 Neo:Identity:MobileRedirectUris 에 같은 값이 있어야 한다. Android 는 WebAuthenticatorCallbackActivity 의 스킴과 일치.
    /// </summary>
    public string MobileRedirectUri { get; set; } = string.Empty;
}

/// <summary>
/// 로그인 화면 ViewModel: 이메일/비밀번호 로그인, 가입 후 로그인, 2단계 인증 코드, 소셜 로그인(시스템 브라우저).
/// 문구 키는 neo.login.* (Neo.Core 카탈로그) — 앱 카탈로그에 같은 키를 넣으면 바꿀 수 있다.
/// </summary>
public sealed class LoginViewModel : ViewModelBase
{
    private const string LastEmailKey = "login.last-email";
    private const string TwoFactorRequiredCode = "account.two_factor_required";

    private readonly AccountApiClient _accounts;
    private readonly IAuthSession _session;
    private readonly INavigationService _navigation;
    private readonly ISettingsStore _settings;
    private readonly IExternalAuthenticator? _externalAuthenticator;
    private readonly NeoAppAccountOptions _options;
    private string _email;
    private string _password = string.Empty;
    private string? _twoFactorCode;
    private bool _requiresTwoFactor;

    public LoginViewModel(
        AccountApiClient accounts,
        IAuthSession session,
        INavigationService navigation,
        ISettingsStore settings,
        NeoAppAccountOptions options,
        IExternalAuthenticator? externalAuthenticator = null)
    {
        _accounts = accounts;
        _session = session;
        _navigation = navigation;
        _settings = settings;
        _options = options;
        _externalAuthenticator = externalAuthenticator;
        _email = settings.Get<string>(LastEmailKey) ?? string.Empty;
        Title = NeoText.Get("neo.login.title");

        LoginCommand = new AsyncRelayCommand(LoginAsync, () => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrEmpty(Password));
        RegisterCommand = new AsyncRelayCommand(RegisterAsync, () => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrEmpty(Password));
        SocialLoginCommand = new AsyncRelayCommand(p => p is ExternalProviderDto provider ? SocialLoginAsync(provider) : Task.CompletedTask);
    }

    public string Email
    {
        get => _email;
        set => SetProperty(ref _email, value, Refresh);
    }

    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value, Refresh);
    }

    /// <summary>2단계 인증 계정일 때 서버가 요구하면 화면에 입력란을 보인다.</summary>
    public string? TwoFactorCode
    {
        get => _twoFactorCode;
        set => SetProperty(ref _twoFactorCode, value);
    }

    public bool RequiresTwoFactor
    {
        get => _requiresTwoFactor;
        private set => SetProperty(ref _requiresTwoFactor, value);
    }

    /// <summary>서버에 설정된 소셜 로그인 (이 플랫폼에서 지원할 때만 채워진다).</summary>
    public ObservableCollection<ExternalProviderDto> Providers { get; } = new();

    public AsyncRelayCommand LoginCommand { get; }

    public AsyncRelayCommand RegisterCommand { get; }

    public AsyncRelayCommand SocialLoginCommand { get; }

    public override async Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters)
    {
        if (_externalAuthenticator is not { IsSupported: true }) return;

        var providers = await _accounts.GetExternalProvidersAsync();
        Providers.Clear();
        if (providers.IsSuccess)
            foreach (var p in providers.Value) Providers.Add(p);
    }

    public Task<Result> LoginAsync() => RunBusyAsync(async () =>
    {
        var result = await _accounts.LoginAsync(new LoginRequest
        {
            Email = Email,
            Password = Password,
            TwoFactorCode = string.IsNullOrWhiteSpace(TwoFactorCode) ? null : TwoFactorCode,
        });

        if (result.IsFailure)
        {
            if (result.Error.Code == TwoFactorRequiredCode)
                RequiresTwoFactor = true; // 코드 입력란을 보이고 다시 로그인하게 한다
            return Result.Failure(result.Error);
        }

        _session.SignIn(result.Value.ToAuthTokens());
        await RememberEmailAsync(Email);

        Password = string.Empty;
        TwoFactorCode = null;
        RequiresTwoFactor = false;
        await _navigation.NavigateToAsync(_options.HomeRoute);
        return Result.Success();
    });

    /// <summary>가입 후 바로 로그인한다.</summary>
    public async Task<Result> RegisterAsync()
    {
        var registered = await RunBusyAsync(async () =>
        {
            var result = await _accounts.RegisterAsync(new RegisterRequest { Email = Email, Password = Password });
            return result.IsFailure ? Result.Failure(result.Error) : Result.Success();
        });

        return registered.IsSuccess ? await LoginAsync() : registered;
    }

    /// <summary>
    /// 소셜 로그인: 시스템 브라우저에서 제공자 로그인 → 서버가 JWT 를 발급해 앱 주소로 돌려준다.
    /// </summary>
    public Task<Result> SocialLoginAsync(ExternalProviderDto provider) => RunBusyAsync(async () =>
    {
        if (_externalAuthenticator is not { IsSupported: true })
            return Result.Failure(Error.Failure("app.social_unsupported", NeoText.Get("neo.login.social_cancelled")));

        var callback = new Uri(_options.MobileRedirectUri);
        var values = await _externalAuthenticator.AuthenticateAsync(_accounts.MobileLoginUrl(provider.Name, _options.MobileRedirectUri), callback);
        if (values is null)
            return Result.Failure(Error.Failure("app.social_cancelled", NeoText.Get("neo.login.social_cancelled")));

        if (values.TryGetValue("error", out var code))
            return Result.Failure(Error.Failure(code, values.GetValueOrDefault("error_description") ?? code));

        if (!values.TryGetValue("access_token", out var accessToken))
            return Result.Failure(Error.Failure("app.social_invalid", NeoText.Get("neo.network.invalid_response")));

        var expires = UnixTime(values.GetValueOrDefault("expires_at")) ?? DateTime.UtcNow.AddHours(1);
        _session.SignIn(new AuthTokens(accessToken, expires, values.GetValueOrDefault("user_id"), values.GetValueOrDefault("name"))
        {
            RefreshToken = values.GetValueOrDefault("refresh_token"),
            RefreshExpiresAtUtc = UnixTime(values.GetValueOrDefault("refresh_expires_at")),
        });
        if (values.GetValueOrDefault("email") is { Length: > 0 } email) await RememberEmailAsync(email);

        await _navigation.NavigateToAsync(_options.HomeRoute);
        return Result.Success();
    });

    private static DateTime? UnixTime(string? value)
        => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime : null;

    private async Task RememberEmailAsync(string email)
    {
        _settings.Set(LastEmailKey, email);
        await _settings.SaveAsync();
    }

    private void Refresh()
    {
        LoginCommand.NotifyCanExecuteChanged();
        RegisterCommand.NotifyCanExecuteChanged();
    }
}
