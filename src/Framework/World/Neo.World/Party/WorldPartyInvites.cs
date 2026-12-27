using Neo.World.Entry;
using Neo.World.Protocol;

namespace Neo.World.Party;

/// <summary>파티 초대: 걸기 · 응답. 초대는 저장소에 <see cref="WorldPartyOptions.InviteLifetime"/> 동안 · 한 번만.</summary>
/// <param name="context">플레이어 · 설정.</param>
/// <param name="bus">서버 간 메시지.</param>
/// <param name="router">사용자가 있는 서버로 보내기.</param>
/// <param name="store">파티 저장소.</param>
/// <param name="roster">이 서버의 파티들.</param>
/// <param name="join">수락한 사람을 초대한 사람의 파티에 넣는다.</param>
internal sealed class WorldPartyInvites(
    WorldFeatureContext context, IWorldBus bus, WorldUserRouter router, IWorldPartyStore store, WorldPartyRoster roster, Func<WorldPlayer, WorldPartyInvite, Task<byte>> join)
{
    private readonly WorldResultNotice _notice = new(context, router, WorldBusMessageKind.PartyNotice, roster.SendResult);
    private WorldInviteByName? _byName;

    private WorldPartyOptions Party { get; } = context.Options.Party;

    private WorldInviteByName ByName => _byName ??= new WorldInviteByName(context, bus, WorldBusMessageKind.PartyInvite, WorldBusMessageKind.PartyInviteAck,
        Party.RequestTimeout, (PartyResultCodes.NotFound, PartyResultCodes.Self), OfferAsync);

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
            roster.SendResult(player, PartyActions.Invite, rejected, target);
            return;
        }

        if (player.PartyId is { } partyId && await store.GetPartyAsync(partyId).ConfigureAwait(false) is { } party)
        {
            if (party.LeaderId != player.UserId)
            {
                roster.SendResult(player, PartyActions.Invite, PartyResultCodes.NotLeader, target);
                return;
            }

            if (party.Members.Count >= Party.MaxMembers)
            {
                roster.SendResult(player, PartyActions.Invite, PartyResultCodes.Full, target);
                return;
            }
        }

        var (code, name) = await ByName.InviteAsync(target, new WorldBusMessage
        {
            Kind = WorldBusMessageKind.PartyInvite, UserId = player.UserId, Payload = player.CharacterId, From = player.ChatName,
        }).ConfigureAwait(false);
        roster.SendResult(player, PartyActions.Invite, code, name);
    }

    /// <summary>이 서버의 그 캐릭터에게 초대를 건다.</summary>
    private async Task<(byte Code, string Name)> OfferAsync(WorldPlayer target, WorldBusMessage invite)
    {
        if (target.PartyId is not null)
        {
            return (PartyResultCodes.AlreadyInParty, target.ChatName);
        }

        await store.StoreInviteAsync(target.UserId, new WorldPartyInvite(invite.UserId, invite.Payload, invite.From), Party.InviteLifetime).ConfigureAwait(false);
        context.Players.Send(target, new PartyInvited { FromId = invite.Payload, FromName = invite.From });
        return (PartyResultCodes.Ok, target.ChatName);
    }

    public async Task RespondAsync(WorldPlayer player, string fromCharacterId, bool accept)
    {
        var invite = await store.TakeInviteAsync(player.UserId, fromCharacterId).ConfigureAwait(false);
        if (invite is null)
        {
            roster.SendResult(player, PartyActions.Respond, PartyResultCodes.NoInvite, "");
            return;
        }

        if (!accept)
        {
            await _notice.NotifyAsync(invite.FromUserId, PartyActions.Invite, PartyResultCodes.Declined, player.ChatName).ConfigureAwait(false);
            roster.SendResult(player, PartyActions.Respond, PartyResultCodes.Ok, invite.FromName);
            return;
        }

        roster.SendResult(player, PartyActions.Respond, await join(player, invite).ConfigureAwait(false), invite.FromName);
    }
}
