using System.Net.Http;
using Neo.Identity.Contracts;

namespace Neo.Client;

/// <summary>
/// 회원 세션 (JWT 액세스 토큰 + 리프레시 토큰). <see cref="NeoClient.Auth"/> 로 쓴다.
/// <list type="bullet">
/// <item>로그인하면 토큰을 <see cref="ITokenStore"/> 에 저장하고, 다음 실행에서 <see cref="RestoreAsync"/> 로 이어간다</item>
/// <item>액세스 토큰이 만료에 가까우면 요청 전에, 서버가 401 이면 요청 후에 리프레시한다 — 동시에 여러 요청이 와도 갱신은 한 번(single-flight)</item>
/// <item>리프레시가 거부되면(만료·폐기·재사용 감지) 토큰을 지우고 <see cref="SessionEnded"/> 를 메인 스레드로 알린다 — 로그인 화면으로 보낸다.
/// 네트워크 오류로 갱신하지 못하면 세션은 유지한다 (오프라인)</item>
/// </list>
/// </summary>
public sealed class NeoAuthSession
{
    private readonly NeoClient _client;
    private readonly ITokenStore _store;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly object _refreshGate = new();
    private StoredTokens? _tokens;
    private bool _loaded;
    private Task<RefreshOutcome>? _refreshing;
    private int _refreshCount;

    private readonly IDeviceCredentialStore _devices;

    internal NeoAuthSession(NeoClient client, ITokenStore store, IDeviceCredentialStore devices)
    {
        _client = client;
        _store = store;
        _devices = devices;
    }

    /// <summary>로그인했거나 복원한 사용자 (토큰 발급 시점의 정보 — 최신은 <see cref="MeAsync"/>).</summary>
    public UserDto? User => _tokens?.User;

    public bool IsSignedIn => _tokens is not null;

    /// <summary>로그인 성공 (메인 스레드).</summary>
    public event Action<UserDto>? SignedIn;

    /// <summary>세션이 끝났다 — 로그아웃 또는 갱신 거부 (메인 스레드).</summary>
    public event Action<SessionEndReason>? SessionEnded;

    /// <summary>지금까지 서버에 리프레시를 요청한 횟수 (진단·테스트용).</summary>
    public int RefreshCount => Volatile.Read(ref _refreshCount);

    /// <summary>저장소의 토큰으로 세션을 이어간다. 액세스 토큰이 만료됐으면 갱신을 시도한다. 로그인 상태면 true.</summary>
    public async Task<bool> RestoreAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_tokens is null) return false;
        await GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        return IsSignedIn;
    }

    /// <summary>
    /// 이메일 · 비밀번호 로그인 (토큰 발급). 2단계 인증 계정은 실패 코드 <see cref="ApiErrorCodes.TwoFactorRequired"/> 가 오면
    /// 코드 입력란을 보여 주고 twoFactorCode(또는 recoveryCode) 를 넣어 다시 부른다.
    /// </summary>
    public async Task<ApiResult<TokenResponse>> LoginAsync(
        string email, string password, string? twoFactorCode = null, string? recoveryCode = null, CancellationToken cancellationToken = default)
    {
        var request = new LoginRequest
        {
            Email = email,
            Password = password,
            TwoFactorCode = twoFactorCode,
            RecoveryCode = recoveryCode,
            DeviceName = _client.Options.DeviceName,
        };
        var result = await _client.SendAsync(HttpMethod.Post, AccountRoutes.Token, request, typeof(LoginRequest), Anonymous, cancellationToken, NeoClientJsonContext.Default.TokenResponse)
            .ConfigureAwait(false);
        if (result.IsSuccess) await SignInAsync(result.Value, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 게스트(기기) 로그인. 기기 자격 증명이 없으면 만들어 <b>먼저 저장한 뒤</b> 보낸다 (응답을 잃어도 같은 계정으로 다시 들어온다).
    /// 서버가 게스트를 끄면 404(account.guest_disabled), 이 기기가 이미 승격됐으면 409(account.guest_upgraded — 자격 증명을 지운다).
    /// </summary>
    public Task<ApiResult<TokenResponse>> LoginAsGuestAsync(CancellationToken cancellationToken = default) => LoginAsGuestAsync(null, cancellationToken);

    /// <summary>
    /// 게스트 로그인 — <paramref name="displayName"/> 은 이 기기로 <b>처음 가입할 때만</b> 쓰인다 (이미 있는 게스트면 무시 — 바꾸려면 <see cref="ChangeDisplayNameAsync"/>).
    /// 이름이 규칙(서버 Neo:Identity:DisplayName)에 맞지 않으면 400 (<see cref="ApiError.FieldErrors"/> 의 DisplayName).
    /// </summary>
    public async Task<ApiResult<TokenResponse>> LoginAsGuestAsync(string? displayName, CancellationToken cancellationToken = default)
    {
        var credential = await _devices.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (credential is null)
        {
            credential = DeviceCredential.Create();
            await _devices.SaveAsync(credential, cancellationToken).ConfigureAwait(false);
        }

        var request = new GuestLoginRequest { DeviceId = credential.DeviceId, DeviceSecret = credential.DeviceSecret, DeviceName = _client.Options.DeviceName, DisplayName = displayName };
        var result = await _client.SendAsync(HttpMethod.Post, AccountRoutes.Guest, request, typeof(GuestLoginRequest), Anonymous, cancellationToken, NeoClientJsonContext.Default.TokenResponse)
            .ConfigureAwait(false);
        if (result.IsSuccess) await SignInAsync(result.Value, cancellationToken).ConfigureAwait(false);
        else if (result.Error!.Code == ApiErrorCodes.GuestUpgraded) await _devices.ClearAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 로그인한 게스트를 이메일·비밀번호 계정으로 승격한다 (같은 사용자 ID — 진행 데이터 유지). 새 토큰으로 바꾸고 기기 자격 증명을 지운다.
    /// 서버가 이메일 인증을 요구하면 403(account.email_not_confirmed) — 승격은 됐고, 인증 후 이메일로 로그인한다.
    /// </summary>
    public async Task<ApiResult<TokenResponse>> UpgradeGuestAsync(string email, string password, string? displayName = null, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_tokens is null) return ApiResult<TokenResponse>.Failure(NotSignedIn());

        var request = new GuestUpgradeRequest { Email = email, Password = password, DisplayName = displayName, DeviceName = _client.Options.DeviceName };
        var result = await _client.SendAsync(HttpMethod.Post, AccountRoutes.GuestUpgrade, request, typeof(GuestUpgradeRequest), null, cancellationToken, NeoClientJsonContext.Default.TokenResponse)
            .ConfigureAwait(false);
        if (result.IsSuccess)
        {
            await _devices.ClearAsync(cancellationToken).ConfigureAwait(false);
            await SignInAsync(result.Value, cancellationToken).ConfigureAwait(false);
        }
        else if (result.Error!.Code == ApiErrorCodes.EmailNotConfirmed)
        {
            // 승격은 끝났고 게스트 토큰은 서버에서 폐기됐다
            await _devices.ClearAsync(cancellationToken).ConfigureAwait(false);
            await EndAsync(SessionEndReason.SignedOut).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 네이티브 로그인 SDK(Sign in with Apple · Google Sign-In)가 준 ID 토큰으로 로그인 (처음이면 가입).
    /// provider: <see cref="ExternalTokenProviders.Apple"/> · <see cref="ExternalTokenProviders.Google"/>. nonce 는 로그인 요청에 넣은 원문.
    /// 2단계 인증 계정이면 <see cref="ApiErrorCodes.TwoFactorRequired"/> — 코드를 받아 다시 부른다.
    /// </summary>
    public async Task<ApiResult<TokenResponse>> LoginWithIdTokenAsync(
        string provider, string idToken, string? nonce = null, string? displayName = null, string? twoFactorCode = null, string? recoveryCode = null,
        CancellationToken cancellationToken = default)
    {
        var request = new ExternalTokenRequest
        {
            Provider = provider, IdToken = idToken, Nonce = nonce, DisplayName = displayName,
            TwoFactorCode = twoFactorCode, RecoveryCode = recoveryCode, DeviceName = _client.Options.DeviceName,
        };
        var result = await _client.SendAsync(HttpMethod.Post, AccountRoutes.ExternalToken, request, typeof(ExternalTokenRequest), Anonymous, cancellationToken, NeoClientJsonContext.Default.TokenResponse)
            .ConfigureAwait(false);
        if (result.IsSuccess) await SignInAsync(result.Value, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>로그인한 계정에 ID 토큰의 Apple · Google 로그인을 연결한다. 게스트면 승격된다 (새 토큰으로 바꾸고 기기 자격 증명을 지운다).</summary>
    public async Task<ApiResult<TokenResponse>> LinkIdTokenAsync(string provider, string idToken, string? nonce = null, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_tokens is null) return ApiResult<TokenResponse>.Failure(NotSignedIn());

        var request = new ExternalTokenRequest { Provider = provider, IdToken = idToken, Nonce = nonce, DeviceName = _client.Options.DeviceName };
        var result = await _client.SendAsync(HttpMethod.Post, AccountRoutes.ExternalTokenLink, request, typeof(ExternalTokenRequest), null, cancellationToken, NeoClientJsonContext.Default.TokenResponse)
            .ConfigureAwait(false);
        if (result.IsSuccess)
        {
            if (!result.Value.User.IsGuest) await _devices.ClearAsync(cancellationToken).ConfigureAwait(false);
            await SignInAsync(result.Value, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>가입 (로그인하지 않는다 — 이어서 <see cref="LoginAsync"/>). 서버가 이메일 인증을 요구하면 인증 후 로그인할 수 있다.</summary>
    public Task<ApiResult<UserDto>> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
        => _client.SendAsync(HttpMethod.Post, AccountRoutes.Register, request, typeof(RegisterRequest), Anonymous, cancellationToken, NeoClientJsonContext.Default.UserDto);

    /// <summary>내 정보 (서버의 최신 값). 저장된 사용자 정보도 바꾼다.</summary>
    public async Task<ApiResult<UserDto>> MeAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_tokens is null) return ApiResult<UserDto>.Failure(NotSignedIn());

        var result = await _client.SendAsync(HttpMethod.Get, AccountRoutes.Me, null, null, null, cancellationToken, NeoClientJsonContext.Default.UserDto).ConfigureAwait(false);
        if (result.IsSuccess && _tokens is { } tokens)
        {
            tokens.User = result.Value;
            await _store.SaveAsync(tokens, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 표시 이름 바꾸기 (게스트도 된다). 성공하면 저장된 사용자 정보도 바꾼다.
    /// 400 규칙 · 필터 위반, 409 <c>account.display_name_taken</c>(고유성을 켠 서버) · <c>account.display_name_cooldown</c>.
    /// </summary>
    public async Task<ApiResult<UserDto>> ChangeDisplayNameAsync(string displayName, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        if (_tokens is null) return ApiResult<UserDto>.Failure(NotSignedIn());

        var request = new ChangeDisplayNameRequest { DisplayName = displayName };
        var result = await _client.SendAsync(HttpMethod.Put, AccountRoutes.DisplayName, request, typeof(ChangeDisplayNameRequest), null, cancellationToken, NeoClientJsonContext.Default.UserDto)
            .ConfigureAwait(false);
        if (result.IsSuccess && _tokens is { } tokens)
        {
            tokens.User = result.Value;
            await _store.SaveAsync(tokens, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>로그아웃: 서버의 리프레시 토큰을 폐기(이 기기)하고 저장소를 비운다. 서버에 닿지 못해도 이 기기에서는 로그아웃된다.</summary>
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        var refreshToken = _tokens?.RefreshToken;
        if (refreshToken is not null)
        {
            await _client.SendAsync(HttpMethod.Post, AccountRoutes.TokenRevoke, new RefreshTokenRequest { RefreshToken = refreshToken }, typeof(RefreshTokenRequest), Anonymous, cancellationToken)
                .ConfigureAwait(false);
        }

        await EndAsync(SessionEndReason.SignedOut).ConfigureAwait(false);
    }

    /// <summary>
    /// 요청에 붙일 액세스 토큰. 만료가 가까우면 먼저 갱신한다. 로그인하지 않았거나 세션이 끝났으면 null.
    /// 실시간 연결(Neo.Client.Realtime) 도 이것을 쓴다.
    /// </summary>
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        var tokens = _tokens;
        if (tokens is null) return null;
        if (tokens.AccessExpiresAtUtc - _client.Options.UtcNow() > _client.Options.RefreshBeforeExpiry || tokens.RefreshToken is null)
            return tokens.AccessToken;

        var outcome = await RefreshAsync(tokens.AccessToken).ConfigureAwait(false);
        return outcome.AccessToken ?? (outcome.Kind == RefreshKind.NetworkError ? tokens.AccessToken : null);
    }

    /// <summary>
    /// 401 을 받은 뒤: 그사이 다른 요청이 이미 갱신했으면 새 토큰, 아니면 한 번 갱신해서 돌려준다. 갱신할 수 없으면 null.
    /// </summary>
    internal async Task<string?> RenewAfterUnauthorizedAsync(string rejectedToken)
    {
        var tokens = _tokens;
        if (tokens is null) return null;
        if (!string.Equals(tokens.AccessToken, rejectedToken, StringComparison.Ordinal)) return tokens.AccessToken;
        if (tokens.RefreshToken is null)
        {
            await EndAsync(SessionEndReason.Expired).ConfigureAwait(false);
            return null;
        }

        return (await RefreshAsync(rejectedToken).ConfigureAwait(false)).AccessToken;
    }

    /// <summary>
    /// 같은 토큰을 바탕으로 한 갱신은 하나만 돌린다 — 동시에 부른 쪽은 같은 Task 를 기다린다.
    /// 이미 다른 토큰으로 바뀌었으면 갱신하지 않고 그 토큰을 준다.
    /// </summary>
    private Task<RefreshOutcome> RefreshAsync(string basedOnAccessToken)
    {
        TaskCompletionSource<RefreshOutcome> source;
        lock (_refreshGate)
        {
            if (_refreshing is not null) return _refreshing;
            if (_tokens is null) return Task.FromResult(RefreshOutcome.Ended);
            if (!string.Equals(_tokens.AccessToken, basedOnAccessToken, StringComparison.Ordinal))
                return Task.FromResult(RefreshOutcome.Renewed(_tokens.AccessToken));

            // 먼저 _refreshing 에 걸어 두고 lock 밖에서 시작한다 → 갱신이 동기로 끝나도 순서가 맞는다.
            // Task.Run 을 쓰지 않는다: 스레드 풀이 없는 곳(Unity WebGL)에서는 시작조차 하지 않는다.
            source = new TaskCompletionSource<RefreshOutcome>();
            _refreshing = source.Task;
        }

        _ = RunRefreshAsync(source);
        return source.Task;
    }

    private async Task RunRefreshAsync(TaskCompletionSource<RefreshOutcome> source)
    {
        RefreshOutcome outcome;
        try
        {
            outcome = await RefreshCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_refreshGate) _refreshing = null;
            source.TrySetException(ex);
            return;
        }

        // 기다리던 쪽이 이어서 돌 때는 이미 다음 갱신을 시작할 수 있어야 한다
        lock (_refreshGate) _refreshing = null;
        source.TrySetResult(outcome);
    }

    private async Task<RefreshOutcome> RefreshCoreAsync()
    {
        var refreshToken = _tokens?.RefreshToken;
        if (refreshToken is null) return RefreshOutcome.Ended;

        Interlocked.Increment(ref _refreshCount);
        // 한 호출자의 취소로 모두가 기다리는 갱신을 끊지 않는다 (시간 제한은 Options.Timeout)
        var result = await _client.SendAsync(
            HttpMethod.Post, AccountRoutes.TokenRefresh, new RefreshTokenRequest { RefreshToken = refreshToken }, typeof(RefreshTokenRequest), Anonymous,
            CancellationToken.None, NeoClientJsonContext.Default.TokenResponse).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            var tokens = StoredTokens.From(result.Value);
            _tokens = tokens;
            await _store.SaveAsync(tokens).ConfigureAwait(false);
            return RefreshOutcome.Renewed(tokens.AccessToken);
        }

        // 서버가 잠깐 아프거나 다시 켜지는 중(5xx)이면 연결이 안 된 것과 같다 — 거절당한 것이 아니다
        if (result.Error!.IsNetworkError || result.Error.Status >= 500) return RefreshOutcome.NetworkError;

        // 제재 · 업데이트 필요 · 요청 과다: 토큰이 무효가 된 것은 아니다 — 세션을 지우지 않는다 (제재가 끝나면 그대로 이어 쓴다)
        if (result.Error.IsSanctioned || result.Error.IsUpdateRequired || result.Error.IsRateLimited) return RefreshOutcome.NetworkError;

        await EndAsync(SessionEndReason.Expired).ConfigureAwait(false);
        return RefreshOutcome.Ended;
    }

    private async Task SignInAsync(TokenResponse response, CancellationToken cancellationToken)
    {
        var tokens = StoredTokens.From(response);
        _tokens = tokens;
        _loaded = true;
        await _store.SaveAsync(tokens, cancellationToken).ConfigureAwait(false);
        var user = response.User;
        _client.Dispatcher.Post(() => SignedIn?.Invoke(user));
    }

    private async Task EndAsync(SessionEndReason reason)
    {
        var hadSession = _tokens is not null;
        _tokens = null;
        _loaded = true;
        await _store.ClearAsync().ConfigureAwait(false);
        if (hadSession || reason == SessionEndReason.SignedOut)
            _client.Dispatcher.Post(() => SessionEnded?.Invoke(reason));
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded) return;
        await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            _tokens = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (_tokens is not null && string.IsNullOrEmpty(_tokens.AccessToken)) _tokens = null;
            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private ApiError NotSignedIn() => new(ApiErrorCodes.NotSignedIn, ClientText.NotSignedIn(_client.Language), 0);

    private static readonly RequestOptions Anonymous = new() { Anonymous = true };

    private enum RefreshKind
    {
        Renewed,
        NetworkError,
        Ended,
    }

    private readonly struct RefreshOutcome
    {
        private RefreshOutcome(RefreshKind kind, string? accessToken)
        {
            Kind = kind;
            AccessToken = accessToken;
        }

        public RefreshKind Kind { get; }

        public string? AccessToken { get; }

        public static RefreshOutcome Renewed(string accessToken) => new(RefreshKind.Renewed, accessToken);

        public static readonly RefreshOutcome NetworkError = new(RefreshKind.NetworkError, null);

        public static readonly RefreshOutcome Ended = new(RefreshKind.Ended, null);
    }
}
