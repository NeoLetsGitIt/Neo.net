using System.Net;
using Neo.World.Protocol;

namespace Neo.World;

/// <summary>
/// 클라이언트 연결 하나 (원시 TCP 또는 WebSocket — 이후 처리는 같다).
/// <see cref="Send{T}"/> 는 세션 송신 버퍼에 프레임을 붙이기만 하고, <see cref="Flush"/> 가 한 번에 보낸다.
/// 받은 패킷을 처리한 뒤에는 서버가 배치마다 한 번 Flush 한다 (존 틱이 생기면 틱 끝에 한 번).
/// </summary>
public interface IWorldSession
{
    /// <summary>프로세스 안에서 고유한 세션 번호.</summary>
    long Id { get; }

    /// <summary><c>tcp</c> 또는 <c>websocket</c>.</summary>
    string Transport { get; }

    EndPoint? RemoteEndPoint { get; }

    /// <summary>끊기 시작했으면 false.</summary>
    bool IsConnected { get; }

    /// <summary>아직 보내지 못한 바이트 (버퍼 + 전송 중).</summary>
    int PendingOutboundBytes { get; }

    /// <summary>게임 코드가 붙이는 값 (캐릭터 등).</summary>
    object? State { get; set; }

    /// <summary>
    /// 메시지를 송신 버퍼에 붙인다 (스레드 안전, 할당 없음). 송신 대기 상한을 넘으면 연결을 끊고 false.
    /// 메시지 객체는 호출이 끝나면 다시 써도 된다 (바이트로 복사된다).
    /// </summary>
    bool Send<T>(T message) where T : IWorldMessage;

    /// <summary>이미 직렬화된 본문을 보낸다 (중계 · 에코).</summary>
    bool SendRaw(ushort messageId, ReadOnlySpan<byte> body);

    /// <summary>쌓인 프레임을 한 번에 보낸다. 이미 보내는 중이면 끝난 뒤 이어서 보낸다.</summary>
    void Flush();

    /// <summary>연결을 끊는다. 사유를 보낼 수 있으면 <c>Disconnect</c> 메시지를 먼저 보낸다.</summary>
    void Close(WorldDisconnectReason reason);
}

/// <summary>끊긴 사유 (<c>Disconnect.reason</c> 에 실린다).</summary>
public enum WorldDisconnectReason : byte
{
    /// <summary>클라이언트가 닫았다 · 네트워크가 끊겼다.</summary>
    ClientClosed = DisconnectReasons.ClientClosed,

    /// <summary>잘못된 프레임 · 본문.</summary>
    ProtocolError = DisconnectReasons.ProtocolError,

    /// <summary>프레임이 <see cref="WorldOptions.MaxInboundFrameLength"/> 를 넘었다.</summary>
    FrameTooLarge = DisconnectReasons.FrameTooLarge,

    /// <summary>패킷 속도 제한을 계속 넘었다.</summary>
    RateLimited = DisconnectReasons.RateLimited,

    /// <summary>송신 대기가 <see cref="WorldOptions.MaxPendingOutboundBytes"/> 를 넘었다 (느린 클라이언트).</summary>
    SlowConsumer = DisconnectReasons.SlowConsumer,

    /// <summary>서버 종료.</summary>
    ServerShutdown = DisconnectReasons.ServerShutdown,

    /// <summary>게임 코드가 끊었다.</summary>
    Kicked = DisconnectReasons.Kicked,

    /// <summary>같은 계정이 다른 곳에서 들어왔다 (§6, M3).</summary>
    Duplicate = DisconnectReasons.Duplicate,

    /// <summary>제재 (§6, M3).</summary>
    Sanctioned = DisconnectReasons.Sanctioned,

    /// <summary>서버 내부 오류 (메시지 처리기 예외).</summary>
    ServerError = DisconnectReasons.ServerError,

    /// <summary>다른 존 서버로 옮긴다 — 바로 앞의 <c>Transfer</c> 로 다시 붙는다 (§8.4, M3).</summary>
    Transferred = DisconnectReasons.Transferred,
}

/// <summary>
/// 받은 메시지를 처리하는 게임 코드. <b>I/O 스레드에서</b> 불린다 — 파싱해서 존 입력 큐에 넣는 정도만 하고 오래 걸리는 일은 하지 않는다 (§8.1).
/// 한 세션의 메시지는 순서대로, 동시에 하나씩만 불린다. <c>Ping</c> 은 서버가 직접 답하므로 여기 오지 않는다.
/// </summary>
public interface IWorldMessageHandler
{
    void OnConnected(IWorldSession session)
    {
    }

    /// <summary>본문을 읽는다. <see cref="WorldProtocolException"/> 이 나면 <see cref="WorldDisconnectReason.ProtocolError"/> 로 끊는다.</summary>
    void OnMessage(IWorldSession session, ushort messageId, ref WorldReader body);

    void OnDisconnected(IWorldSession session, WorldDisconnectReason reason)
    {
    }
}

/// <summary>처리기를 등록하지 않았을 때: 메시지를 버린다.</summary>
internal sealed class NullWorldMessageHandler : IWorldMessageHandler
{
    public void OnMessage(IWorldSession session, ushort messageId, ref WorldReader body)
    {
    }
}
