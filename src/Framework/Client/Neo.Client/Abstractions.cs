using System.Text.Json;
using Neo.Identity.Contracts;

namespace Neo.Client;

/// <summary>
/// 엔진의 메인(UI) 스레드로 콜백을 넘긴다. SDK 의 이벤트(세션 종료, 실시간 메시지)는 모두 이것을 거친다 —
/// Unity 의 GameObject·Godot 의 Node 는 메인 스레드에서만 만질 수 있다.
/// </summary>
public interface IMainThreadDispatcher
{
    void Post(Action action);
}

/// <summary>부른 스레드에서 바로 실행한다 (콘솔·서버·테스트, 또는 콜백이 스스로 스레드를 맞출 때).</summary>
public sealed class ImmediateDispatcher : IMainThreadDispatcher
{
    public static readonly ImmediateDispatcher Instance = new();

    public void Post(Action action) => action();
}

/// <summary>
/// 만들 때의 SynchronizationContext 로 보낸다. Unity(UnitySynchronizationContext)·Godot(GodotSynchronizationContext)·WPF 등의
/// 메인 스레드에서 만들면 그 스레드로 돌아온다. 컨텍스트가 없으면 바로 실행한다.
/// </summary>
public sealed class SynchronizationContextDispatcher : IMainThreadDispatcher
{
    private readonly SynchronizationContext? _context;

    public SynchronizationContextDispatcher(SynchronizationContext? context = null) => _context = context ?? SynchronizationContext.Current;

    public void Post(Action action)
    {
        if (_context is null || SynchronizationContext.Current == _context) action();
        else _context.Post(_ => action(), null);
    }
}

/// <summary>로그인 결과로 받은 토큰 (저장소에 그대로 저장한다).</summary>
public sealed class StoredTokens
{
    public string AccessToken { get; set; } = string.Empty;

    public DateTime AccessExpiresAtUtc { get; set; }

    public string? RefreshToken { get; set; }

    public DateTime? RefreshExpiresAtUtc { get; set; }

    public UserDto? User { get; set; }

    internal static StoredTokens From(TokenResponse response) => new()
    {
        AccessToken = response.AccessToken,
        AccessExpiresAtUtc = DateTime.SpecifyKind(response.ExpiresAtUtc, DateTimeKind.Utc),
        RefreshToken = response.RefreshToken,
        RefreshExpiresAtUtc = response.RefreshExpiresAtUtc is { } r ? DateTime.SpecifyKind(r, DateTimeKind.Utc) : null,
        User = response.User,
    };

    /// <summary>파일·PlayerPrefs 저장용 JSON (리플렉션 없이 — IL2CPP 안전).</summary>
    public string ToJson() => JsonSerializer.Serialize(this, NeoClientJsonContext.Default.StoredTokens);

    public static StoredTokens? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize(json!, NeoClientJsonContext.Default.StoredTokens);
        }
        catch (JsonException)
        {
            return null; // 깨진 저장값은 로그아웃 상태로 본다
        }
    }
}

/// <summary>
/// 토큰 저장소. 기본은 메모리(<see cref="MemoryTokenStore"/> — 앱을 끄면 사라짐).
/// 엔진 어댑터: Unity PlayerPrefsTokenStore, Godot FileTokenStore (clients/unity · clients/godot). 리프레시 토큰은 비밀번호에 준하므로
/// 가능하면 OS 보안 저장소(Android Keystore · iOS Keychain)를 쓰는 구현을 만든다.
/// </summary>
public interface ITokenStore
{
    Task<StoredTokens?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default);

    Task ClearAsync(CancellationToken cancellationToken = default);
}

public sealed class MemoryTokenStore : ITokenStore
{
    private StoredTokens? _tokens;

    public Task<StoredTokens?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_tokens);

    public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        _tokens = tokens;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        _tokens = null;
        return Task.CompletedTask;
    }
}

/// <summary>호출별 선택 사항.</summary>
public sealed class RequestOptions
{
    /// <summary>If-Match 헤더 (행 버전 — <see cref="NeoETag.IfMatch"/>). 다르면 서버가 412.</summary>
    public string? IfMatch { get; set; }

    /// <summary>Idempotency-Key 헤더 (재시도해도 한 번만 처리하게 — 서버가 지원하는 엔드포인트에서). <see cref="NewIdempotencyKey"/> 로 만든다.</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>true 면 로그인 토큰을 붙이지 않는다 (공개 API).</summary>
    public bool Anonymous { get; set; }

    /// <summary>그 밖의 헤더.</summary>
    public IDictionary<string, string>? Headers { get; set; }

    public static RequestOptions WithIfMatch(long version) => new() { IfMatch = NeoETag.IfMatch(version) };

    public static string NewIdempotencyKey() => Guid.NewGuid().ToString("N");
}

/// <summary>세션이 끝난 이유.</summary>
public enum SessionEndReason
{
    /// <summary>사용자가 로그아웃했다.</summary>
    SignedOut = 0,

    /// <summary>리프레시 토큰이 만료·폐기·재사용 감지되어 갱신하지 못했다 — 다시 로그인해야 한다.</summary>
    Expired = 1,
}
