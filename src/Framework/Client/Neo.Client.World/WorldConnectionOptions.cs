using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Neo.Client.World;

/// <summary>연결 설정.</summary>
public sealed class WorldConnectionOptions
{
    /// <summary>입장 때 서버에 알리는 클라이언트 버전.</summary>
    public string ClientVersion { get; set; } = "neo-client-world";

    /// <summary>서버가 WebSocket 주소를 주면 TCP 대신 WebSocket (방화벽 · 프록시 뒤). WebGL 은 <see cref="TransportFactory"/> 로 브리지를 준다.</summary>
    public bool PreferWebSocket { get; set; }

    /// <summary>전송을 직접 만든다 (Unity WebGL 브리지 · 테스트). 없으면 TCP, 또는 <see cref="PreferWebSocket"/> 이면 WebSocket.</summary>
    public Func<WorldEndpoint, IWorldTransport>? TransportFactory { get; set; }

    /// <summary>
    /// 암호화된 연결만 쓴다: 서버가 평문 TCP(또는 <c>ws://</c>)를 알려 주면 붙지 않고 <see cref="WorldErrorCodes.TlsFailed"/>. 출시 빌드에서 켜 두기를 권한다.
    /// 꺼 두어도 서버가 TLS 를 받으면 TLS 로 붙는다. <see cref="TransportFactory"/> 로 만든 전송은 확인하지 않는다.
    /// </summary>
    public bool RequireTls { get; set; }

    /// <summary>
    /// 받아들일 존 서버 인증서의 SHA-256 지문 (16진수, <c>:</c> · <c>-</c> 있어도 된다). 주면 <b>이 인증서만</b> 받고 이름 · 만료 · 발급자는 보지 않는다 —
    /// 자체 서명 인증서(개발 · 사설 망)에 쓴다. 인증서를 바꿀 때는 새 지문을 넣은 클라이언트를 먼저 배포한다. TCP 에만 쓴다. 비우면 운영체제의 신뢰 목록으로 확인한다.
    /// </summary>
    public IReadOnlyList<string>? TlsPinnedCertificates { get; set; }

    /// <summary>
    /// 서버가 UDP 이동 채널을 주면(<c>Neo:World:Udp</c>) 이동 입력 · 주변 상태를 UDP 로 주고받는다. UDP 가 막혀 있으면 저절로 TCP 로 간다.
    /// WebSocket · <see cref="SingleThreaded"/>(WebGL)에서는 쓰지 않는다.
    /// </summary>
    public bool EnableUdp { get; set; } = true;

    /// <summary>존 서버 연결 · 입장 응답을 기다리는 시간.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Ping 간격 (왕복 시간 · 연결 유지). 0 이면 보내지 않는다.</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 갑자기 끊겼을 때(네트워크 · 서버 종료) 다시 들어가기를 시도하는 시간. 서버의 재접속 유예(<c>Neo:World:Entry:ReconnectGrace</c>, 기본 20초) 안이면
    /// 같은 캐릭터 · 같은 존으로 돌아간다. 0 이면 다시 들어가지 않는다.
    /// </summary>
    public TimeSpan ReconnectWindow { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>재접속 시도 사이 간격 (마지막 값을 되풀이).</summary>
    public IReadOnlyList<TimeSpan> ReconnectDelays { get; set; } = new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) };

    /// <summary>
    /// 스레드 풀 · 타이머가 없는 플랫폼(Unity WebGL): 연결 작업을 <c>Task.Run</c> · 비동기 이어짐 없이 같은(메인) 스레드에서 이어 가고,
    /// 기다림(Ping 간격 · 재접속 간격 · 연결 시간 초과)은 <see cref="Delay"/> 로 잰다. Unity 패키지의 <c>NeoWorldUnity.Options()</c> 가 켠다.
    /// </summary>
    public bool SingleThreaded { get; set; }

    /// <summary>기다리기 (없으면 <c>Task.Delay</c>). 타이머가 없는 플랫폼은 프레임으로 재는 구현을 준다 — 취소되면 <see cref="OperationCanceledException"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; set; }
}

/// <summary>연결 상태.</summary>
public enum WorldConnectionState
{
    Connecting,
    Entered,
    Transferring,
    Reconnecting,
    Closed,
}

/// <summary>연결이 끝난 까닭.</summary>
public sealed class WorldDisconnectInfo
{
    public WorldDisconnectInfo(byte reason, string? kickReason, bool willReconnect, string? error)
    {
        Reason = reason;
        KickReason = kickReason;
        WillReconnect = willReconnect;
        Error = error;
    }

    /// <summary>서버의 Disconnect 사유 (<see cref="WorldDisconnectReasons"/>) — 서버가 말없이 끊었으면 <see cref="WorldDisconnectReasons.ClientClosed"/>.</summary>
    public byte Reason { get; }

    /// <summary>Kicked 를 먼저 받았으면 그 사유 ("duplicate", "sanctioned" …).</summary>
    public string? KickReason { get; }

    /// <summary>SDK 가 다시 들어가려 하는지.</summary>
    public bool WillReconnect { get; }

    public string? Error { get; }

    public override string ToString() => $"reason {Reason}{(KickReason is null ? "" : " kicked " + KickReason)}{(Error is null ? "" : " " + Error)}";
}
