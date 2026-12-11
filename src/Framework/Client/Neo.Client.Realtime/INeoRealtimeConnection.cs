namespace Neo.Client.Realtime;

/// <summary>
/// 실시간 연결의 공통 모양. <see cref="NeoRealtimeConnection"/>(SignalR .NET 클라이언트)과
/// Unity WebGL 의 NeoWebGLRealtimeConnection(브라우저 SignalR JS 를 부르는 브리지)이 함께 구현한다 —
/// 게임 코드는 이 형식으로 쓰고 만들 때만 플랫폼에 맞는 구현을 고른다 (Unity: NeoRealtime.Create).
/// 콜백 · 이벤트는 모두 <see cref="NeoClient.Dispatcher"/>(메인 스레드)로 온다.
/// </summary>
public interface INeoRealtimeConnection : IAsyncDisposable
{
    /// <summary>현재 상태.</summary>
    RealtimeState State { get; }

    /// <summary>서버가 정한 연결 ID (연결 중일 때).</summary>
    string? ConnectionId { get; }

    /// <summary>중복 접속으로 끊겼는지 (다시 StartAsync 하면 지운다).</summary>
    bool WasKicked { get; }

    /// <summary>상태가 바뀌었다.</summary>
    event Action<RealtimeState>? StateChanged;

    /// <summary>연결이 완전히 끊겼다 — 재연결 포기 · 중지 · 강제 종료. 인자는 원인 예외(정상 종료면 null).</summary>
    event Action<Exception?>? Closed;

    /// <summary>같은 계정의 다른 접속 때문에 끊겼다. 인자는 이유 ("duplicate"). 자동 재연결하지 않는다.</summary>
    event Action<string>? Kicked;

    /// <summary>연결한다. 로그인하지 않았으면 not_signed_in(401), 토큰 거부는 401, 서버에 닿지 못하면 network_error.</summary>
    Task<ApiResult> StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>서버 메시지 구독 (인자 1개). Dispose 하면 구독을 끊는다.</summary>
    IDisposable On<T>(string method, Action<T> handler);

    /// <summary>서버 메시지 구독 (인자 없음).</summary>
    IDisposable On(string method, Action handler);

    /// <summary>허브 메서드 호출 (응답 기다림).</summary>
    Task<T> InvokeAsync<T>(string method, params object?[] args);

    Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken);

    /// <summary>허브 메서드 호출 (응답 없음 — 보내고 끝).</summary>
    Task SendAsync(string method, params object?[] args);
}
