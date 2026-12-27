using System.Collections.Concurrent;

namespace Neo.World.Entry;

/// <summary>
/// 이름으로 초대하기 (파티 · 길드가 함께 쓴다): 이 서버에 있으면 바로, 없으면 모든 서버에 묻고 그 캐릭터가 있는 서버의 답을 기다린다.
/// 초대를 걸어도 되는지 · 어디에 적는지는 기능이 준 <c>offer</c> 가 정한다.
/// </summary>
/// <param name="context">플레이어 · 시계.</param>
/// <param name="bus">서버 간 메시지.</param>
/// <param name="ask">묻는 메시지의 종류.</param>
/// <param name="ack">답하는 메시지의 종류.</param>
/// <param name="timeout">답을 기다리는 시간.</param>
/// <param name="codes">이 기능의 결과 코드: 없음 · 자기 자신.</param>
/// <param name="offer">이 서버의 그 캐릭터에게 초대를 건다. 받는 메시지는 <see cref="InviteAsync"/> 에 준 것 (보낸 사람 = UserId · From).</param>
internal sealed class WorldInviteByName(
    WorldFeatureContext context, IWorldBus bus, WorldBusMessageKind ask, WorldBusMessageKind ack, TimeSpan timeout, (byte NotFound, byte Self) codes,
    Func<WorldPlayer, WorldBusMessage, Task<(byte Code, string Name)>> offer)
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<(byte Code, string Name)>> _waiting = new();
    private readonly WorldPlayers _players = context.Players;

    public void Register(WorldFeatureRegistry registry)
    {
        registry.OnBus(ask, OnAskedAsync, background: true);
        registry.OnBus(ack, message =>
        {
            if (_waiting.TryGetValue(message.RequestId, out var reply))
            {
                reply.TrySetResult((message.Code, message.To));
            }
        });
    }

    /// <summary>이름이 비었거나 자기 이름이면 그 코드, 괜찮으면 null. 저장소를 읽기 전에 먼저 본다.</summary>
    public byte? Reject(WorldPlayer from, string target)
        => target.Length == 0 ? codes.NotFound
            : string.Equals(target, from.ChatName, StringComparison.OrdinalIgnoreCase) ? codes.Self : null;

    /// <summary><paramref name="target"/> 에게 초대를 건다. 어느 서버에도 없으면(답이 없으면) 없음.</summary>
    /// <param name="target">캐릭터 이름.</param>
    /// <param name="invite">초대 내용 — 보낸 사람(UserId · From)과 기능이 쓰는 값. 받는 사람 · 답할 곳은 여기서 채운다.</param>
    public async Task<(byte Code, string Name)> InviteAsync(string target, WorldBusMessage invite)
    {
        if (_players.FindByName(target) is { } local)
        {
            return await OfferAsync(local, invite).ConfigureAwait(false);
        }

        var requestId = Guid.NewGuid().ToString("N");
        var reply = new TaskCompletionSource<(byte, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[requestId] = reply;
        try
        {
            await bus.PublishAsync(null, invite with { RequestId = requestId, ReplyTo = _players.ServerId, To = target }).ConfigureAwait(false);
            return await reply.Task.WaitAsync(timeout, context.Time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return (codes.NotFound, target);
        }
        finally
        {
            _waiting.TryRemove(requestId, out _);
        }
    }

    private async Task<(byte Code, string Name)> OfferAsync(WorldPlayer target, WorldBusMessage invite)
        => target.UserId == invite.UserId ? (codes.Self, target.ChatName) : await offer(target, invite).ConfigureAwait(false);

    private async Task OnAskedAsync(WorldBusMessage message)
    {
        if (message.ReplyTo != _players.ServerId && !string.IsNullOrEmpty(message.ReplyTo) && _players.FindByName(message.To) is { } target)
        {
            var (code, name) = await OfferAsync(target, message).ConfigureAwait(false);
            await bus.PublishAsync(message.ReplyTo, new WorldBusMessage { Kind = ack, RequestId = message.RequestId, Code = code, To = name }).ConfigureAwait(false);
        }
    }
}
