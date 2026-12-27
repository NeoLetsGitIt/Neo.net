using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>
/// 연결 하나가 쓰는 UDP 이동 채널: 존에 들어갈 때마다 새 <see cref="WorldUdpLink"/> 로 바꾸고, 앞 채널의 늦은 데이터그램은 버린다.
/// 열기 · 닫기는 메인 스레드에서 한다.
/// </summary>
internal sealed class WorldUdpChannel : IDisposable
{
    private readonly WorldConnectionOptions _options;
    private readonly Action<Action> _post;
    private readonly Action<int, int> _count;
    private readonly Action<IWorldMessage> _handle;
    private readonly Action<MoveInput> _sendReliable;
    private readonly CancellationToken _closing;
    private volatile WorldUdpLink? _link;
    private uint _reliableTick;  // TCP 로 받아 적용한 마지막 AoiUpdate 의 틱 (메인 스레드에서 쓴다)
    private long _sentBefore;    // 닫은 채널들의 합
    private long _receivedBefore;
    private long _bytesSentBefore;

    /// <param name="options">연결 설정.</param>
    /// <param name="post">메인 스레드로 넘긴다.</param>
    /// <param name="count">받은 바이트 · 메시지 수 (받기 작업에서).</param>
    /// <param name="handle">메시지를 적용한다 (메인 스레드).</param>
    /// <param name="sendReliable">UDP 가 통하지 않을 때 이동 입력을 TCP 로.</param>
    /// <param name="closing">연결을 닫는다.</param>
    public WorldUdpChannel(WorldConnectionOptions options, Action<Action> post, Action<int, int> count, Action<IWorldMessage> handle, Action<MoveInput> sendReliable, CancellationToken closing)
    {
        _options = options;
        _post = post;
        _count = count;
        _handle = handle;
        _sendReliable = sendReliable;
        _closing = closing;
    }

    public bool IsActive => _link?.IsActive ?? false;

    public long Sent => _sentBefore + (_link?.Sent ?? 0);

    public long Received => _receivedBefore + (_link?.Received ?? 0);

    public long BytesSent => Interlocked.Read(ref _bytesSentBefore) + (_link?.BytesSent ?? 0);

    /// <summary>통하고 있으면 UDP 로 보내고 true. 아니면 부른 쪽이 TCP 로 보낸다.</summary>
    public bool TrySendMove(MoveInput input) => _link is { } link && link.TrySendMove(input);

    /// <summary>서버가 이 순번의 이동까지 확인했다.</summary>
    public void Acknowledge(ushort seq) => _link?.Acknowledge(seq);

    /// <summary>TCP 로 온 주변 상태를 이 틱까지 적용했다.</summary>
    public void Applied(uint tick) => Volatile.Write(ref _reliableTick, tick);

    public void Open(UdpOffer offer, string host)
    {
        Close();
        if (!_options.EnableUdp || _options.SingleThreaded || _closing.IsCancellationRequested)
        {
            return;
        }

        var link = new WorldUdpLink(offer, () => Volatile.Read(ref _reliableTick), OnReceived, _sendReliable);
        _link = link;
        if (_closing.IsCancellationRequested)
        {
            link.Dispose(); // 그 사이 닫혔다
            return;
        }

        _ = Task.Run(() => link.RunAsync(host, offer.Port));
    }

    public void Close()
    {
        Volatile.Write(ref _reliableTick, 0);
        if (_link is not { } link)
        {
            return;
        }

        _link = null;
        link.Dispose();
        _sentBefore += link.Sent;
        _receivedBefore += link.Received;
        Interlocked.Add(ref _bytesSentBefore, link.BytesSent);
    }

    /// <summary>지금 채널을 멈춘다 (어느 스레드에서나). 센 값은 남는다.</summary>
    public void Dispose() => _link?.Dispose();

    /// <summary>UDP 받기 작업에서.</summary>
    private void OnReceived(WorldUdpLink link, IReadOnlyList<IWorldMessage> messages, int bytes)
    {
        _count(bytes, messages.Count);
        if (messages.Count == 0)
        {
            return;
        }

        _post(() =>
        {
            if (_link != link)
            {
                return; // 그 사이 존이 바뀌었다
            }

            foreach (var message in messages)
            {
                _handle(message);
            }
        });
    }
}
