using System.Collections.Concurrent;
using Neo.World.Entry;
using Neo.World.Protocol;

namespace Neo.World.Guild;

/// <summary>길드 초대: 걸기 · 응답. 초대는 받은 사람의 서버 메모리에 <see cref="WorldGuildOptions.InviteLifetime"/> 동안 · 한 번만.</summary>
/// <param name="context">플레이어 · 설정 · 시계.</param>
/// <param name="bus">서버 간 메시지.</param>
/// <param name="router">사용자가 있는 서버로 보내기.</param>
/// <param name="store">길드 저장소.</param>
/// <param name="roster">이 서버의 길드들.</param>
/// <param name="join">수락한 캐릭터를 길드에 넣는다.</param>
internal sealed class WorldGuildInvites(
    WorldFeatureContext context, IWorldBus bus, WorldUserRouter router, IWorldGuildStore store, WorldGuildRoster roster, Func<WorldPlayer, string, Task<byte>> join)
{
    private readonly ConcurrentDictionary<(string UserId, string GuildId), Invite> _invites = new();
    private readonly WorldResultNotice _notice = new(context, router, WorldBusMessageKind.GuildNotice, roster.SendResult);
    private WorldInviteByName? _byName;

    private sealed record Invite(string GuildName, string FromUserId, DateTimeOffset Expires);

    private WorldGuildOptions GuildOptions { get; } = context.Options.Guild;

    private WorldInviteByName ByName => _byName ??= new WorldInviteByName(context, bus, WorldBusMessageKind.GuildInvite, WorldBusMessageKind.GuildInviteAck,
        GuildOptions.RequestTimeout, (GuildResultCodes.NotFound, GuildResultCodes.Self), OfferAsync);

    public void Register(WorldFeatureRegistry registry)
    {
        ByName.Register(registry);
        _notice.Register(registry);
    }

    public async Task InviteAsync(WorldPlayer player, string target)
    {
        target = target.Trim();
        if (ByName.Reject(player, target) is { } rejected)
        {
            roster.SendResult(player, GuildActions.Invite, rejected, target);
            return;
        }

        if (await roster.CurrentAsync(player).ConfigureAwait(false) is not { } guild || guild.Member(player.CharacterId) is not { } me)
        {
            roster.SendResult(player, GuildActions.Invite, GuildResultCodes.NotInGuild, target);
            return;
        }

        if (me.Rank > GuildOptions.InviteRank)
        {
            roster.SendResult(player, GuildActions.Invite, GuildResultCodes.NoPermission, target);
            return;
        }

        if (guild.Members.Count >= GuildOptions.MaxMembers)
        {
            roster.SendResult(player, GuildActions.Invite, GuildResultCodes.Full, target);
            return;
        }

        var (code, name) = await ByName.InviteAsync(target, new WorldBusMessage { Kind = WorldBusMessageKind.GuildInvite, UserId = player.UserId, From = player.ChatName, GuildId = guild.GuildId, Payload = guild.Name }).ConfigureAwait(false);
        roster.SendResult(player, GuildActions.Invite, code, name);
    }

    /// <summary>이 서버의 그 캐릭터에게 초대를 건다 (이 서버 메모리에).</summary>
    private async Task<(byte Code, string Name)> OfferAsync(WorldPlayer target, WorldBusMessage invite)
    {
        if (target.GuildId is not null || await store.FindAsync(target.CharacterId).ConfigureAwait(false) is not null)
        {
            return (GuildResultCodes.AlreadyInGuild, target.ChatName);
        }

        _invites[(target.UserId, invite.GuildId)] = new Invite(invite.Payload, invite.UserId, context.Time.GetUtcNow() + GuildOptions.InviteLifetime);
        context.Players.Send(target, new GuildInvited { GuildId = invite.GuildId, GuildName = invite.Payload, FromName = invite.From });
        return (GuildResultCodes.Ok, target.ChatName);
    }

    public async Task RespondAsync(WorldPlayer player, string guildId, bool accept)
    {
        if (!_invites.TryRemove((player.UserId, guildId), out var invite) || invite.Expires <= context.Time.GetUtcNow())
        {
            roster.SendResult(player, GuildActions.Respond, GuildResultCodes.NoInvite, "");
            return;
        }

        if (!accept)
        {
            await _notice.NotifyAsync(invite.FromUserId, GuildActions.Invite, GuildResultCodes.Declined, player.ChatName).ConfigureAwait(false);
            roster.SendResult(player, GuildActions.Respond, GuildResultCodes.Ok, invite.GuildName);
            return;
        }

        roster.SendResult(player, GuildActions.Respond, await join(player, guildId).ConfigureAwait(false), invite.GuildName);
    }

    /// <summary>시간이 지난 초대를 치운다.</summary>
    public void Sweep()
    {
        var now = context.Time.GetUtcNow();
        foreach (var (key, invite) in _invites)
        {
            if (invite.Expires <= now)
            {
                _invites.TryRemove(new KeyValuePair<(string, string), Invite>(key, invite));
            }
        }
    }
}
