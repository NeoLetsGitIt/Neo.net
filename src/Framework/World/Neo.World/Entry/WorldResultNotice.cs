namespace Neo.World.Entry;

/// <summary>
/// 요청한 사람이 아닌 사용자에게 결과를 알린다 (초대 거절 등 — 파티 · 길드가 함께 쓴다). 이 서버에 없으면 있는 서버로 보낸다.
/// </summary>
/// <param name="context">플레이어.</param>
/// <param name="router">사용자가 있는 서버를 찾아 보낸다.</param>
/// <param name="kind">서버 간 메시지의 종류.</param>
/// <param name="send">그 사용자에게 결과 패킷을 보낸다: 동작 · 코드 · 이름.</param>
internal sealed class WorldResultNotice(WorldFeatureContext context, WorldUserRouter router, WorldBusMessageKind kind, Action<WorldPlayer, byte, byte, string> send)
{
    private readonly WorldPlayers _players = context.Players;

    public void Register(WorldFeatureRegistry registry) => registry.OnBus(kind, message =>
    {
        if (message.ReplyTo != _players.ServerId && _players.TryGet(message.UserId, out var player))
        {
            send(player, message.Action, message.Code, message.From);
        }
    });

    public async Task NotifyAsync(string userId, byte action, byte code, string name)
    {
        if (_players.TryGet(userId, out var player))
        {
            send(player, action, code, name);
            return;
        }

        await router.SendAsync(userId, [userId], new WorldBusMessage { Kind = kind, ReplyTo = _players.ServerId, UserId = userId, Action = action, Code = code, From = name }).ConfigureAwait(false);
    }
}
