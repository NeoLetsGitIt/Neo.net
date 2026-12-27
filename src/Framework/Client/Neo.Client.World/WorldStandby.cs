using System;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>
/// 심리스 경계: 다른 서버의 이웃 존에 미리 붙은 연결 (한 번에 하나). 넘어가면 그 서버가 EnterResult 를 보내고, 그때 이것이 본 연결이 된다 (<see cref="TryPromote"/>).
/// 못 붙거나 버려지면 넘을 때 서버가 Transfer 로 옮긴다.
/// </summary>
internal sealed class WorldStandby
{
    private readonly object _gate = new();
    private readonly WorldConnectionOptions _options;
    private readonly Func<string, byte[]> _enterFrame;
    private readonly Func<IWorldTransport, Task> _read;
    private readonly CancellationToken _closing;
    private volatile Link? _waiting;
    private Link? _promoted; // 본 연결이 된 것 — 연결의 주 작업이 받기 작업을 이어받는다

    /// <param name="options">연결 설정.</param>
    /// <param name="enterFrame">티켓 → Enter 프레임.</param>
    /// <param name="read">받기 작업을 띄운다.</param>
    /// <param name="closing">연결을 닫는다.</param>
    public WorldStandby(WorldConnectionOptions options, Func<string, byte[]> enterFrame, Func<IWorldTransport, Task> read, CancellationToken closing)
    {
        _options = options;
        _enterFrame = enterFrame;
        _read = read;
        _closing = closing;
    }

    /// <summary>미리 붙은 연결 하나.</summary>
    public sealed class Link
    {
        public Link(ushort mapId, IWorldTransport transport, WorldEndpoint endpoint, TaskCompletionSource<bool> done)
        {
            MapId = mapId;
            Transport = transport;
            Endpoint = endpoint;
            Done = done;
        }

        public ushort MapId { get; }

        public IWorldTransport Transport { get; }

        public WorldEndpoint Endpoint { get; }

        /// <summary>true = 본 연결이 되었다, false = 닫혔다.</summary>
        public TaskCompletionSource<bool> Done { get; }

        /// <summary>받기 작업 (시작한 뒤에).</summary>
        public TaskCompletionSource<Task> Reader { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public async Task PrepareAsync(BorderPrepare prepare)
    {
        Drop();
        var endpoint = new WorldEndpoint(prepare.Host, prepare.Port, prepare.WsUrl.Length == 0 ? null : prepare.WsUrl, prepare.Tls);
        if (WorldTransportFactory.Create(_options, endpoint, out _) is not { } transport)
        {
            return;
        }

        var link = new Link(prepare.MapId, transport, endpoint, new TaskCompletionSource<bool>(_options.Continuations()));
        lock (_gate)
        {
            _waiting = link;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing);
        _options.CancelAfter(timeout, _options.ConnectTimeout);
        try
        {
            await transport.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
            await transport.SendAsync(_enterFrame(prepare.Ticket), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.IsConnectionError() || ex is OperationCanceledException or AuthenticationException)
        {
            Drop(link); // 못 붙었다 — 넘을 때 서버가 Transfer 로 옮긴다
            return;
        }

        link.Reader.TrySetResult(_read(transport));
        if (_closing.IsCancellationRequested)
        {
            transport.Dispose();
        }
    }

    /// <summary>서버가 그 맵으로 넘어갈 일이 없어졌다고 했다.</summary>
    public void Cancel(ushort mapId)
    {
        if (_waiting is { } link && link.MapId == mapId)
        {
            Drop(link);
        }
    }

    /// <summary>이 전송이 기다리던 것이면 버리고 true (넘어가기 전에 닫혔다 — 멀어졌다 · 그 서버가 죽었다).</summary>
    public bool DropIfWaiting(IWorldTransport transport)
    {
        if (_waiting is not { } link || link.Transport != transport)
        {
            return false;
        }

        Drop(link);
        return true;
    }

    public void Drop(Link? only = null)
    {
        Link? dropped;
        lock (_gate)
        {
            dropped = _waiting;
            if (dropped is null || (only is not null && dropped != only))
            {
                return;
            }

            _waiting = null;
        }

        dropped.Transport.Dispose();
        dropped.Done.TrySetResult(false);
    }

    /// <summary>
    /// 미리 붙은 연결이 본 연결이 된다 (받기 스레드 — 그 연결의 EnterResult 를 받고). 그 사이 버려졌으면 false.
    /// <paramref name="swap"/> 은 잠금 안에서 부른다 — <see cref="Take"/> 가 바뀐 연결과 본 연결을 어긋나게 보지 않도록.
    /// </summary>
    public bool TryPromote(IWorldTransport transport, Action<Link> swap)
    {
        Link link;
        lock (_gate)
        {
            if (_waiting is not { } current || current.Transport != transport)
            {
                return false;
            }

            link = current;
            _waiting = null;
            _promoted = link;
            swap(link);
        }

        link.Done.TrySetResult(true);
        return true;
    }

    /// <summary>본 연결이 된 것, 없으면 아직 기다리는 것. 본 연결이 된 기록은 지운다.</summary>
    public Link? Take()
    {
        lock (_gate)
        {
            var link = _promoted ?? _waiting;
            _promoted = null;
            return link;
        }
    }

    /// <summary>본 연결이 되기를 기다려 그 받기 작업을 넘겨준다. 시간이 다 되거나 버려졌으면 null.</summary>
    public async Task<Task?> PromotedAsync(Link link)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing);
        _options.CancelAfter(timeout, _options.ConnectTimeout);
        using (timeout.Token.Register(() => Drop(link)))
        {
            if (!await link.Done.Task.ConfigureAwait(false))
            {
                return null;
            }
        }

        lock (_gate)
        {
            _promoted = null;
        }

        return await link.Reader.Task.ConfigureAwait(false);
    }
}
