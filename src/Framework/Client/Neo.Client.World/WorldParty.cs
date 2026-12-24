using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>
/// 내 파티 (<see cref="WorldConnection.Party"/>, 메인 스레드에서 채운다): 파티원 · 파티장 · 분배 규칙 · 파티원 위치/HP(다른 존 · 서버도) · 받은 초대.
/// 존 이동 · 재접속 뒤에도 서버가 PartyState 를 다시 보내 그대로 이어진다.
/// </summary>
public sealed class WorldParty
{
    private readonly List<PartyMember> _members = new();
    private readonly Dictionary<string, PartyMemberVitals> _vitals = new(StringComparer.Ordinal);
    private readonly List<PartyInvited> _invites = new();

    /// <summary>파티 ID (없으면 빈 문자열).</summary>
    public string PartyId { get; private set; } = "";

    public bool InParty => PartyId.Length > 0;

    /// <summary>파티장 캐릭터 ID.</summary>
    public string LeaderId { get; private set; } = "";

    /// <summary><see cref="WorldPartyLootRules"/>.</summary>
    public byte LootRule { get; private set; }

    /// <summary>파티원 (들어온 순서, 나 포함).</summary>
    public IReadOnlyList<PartyMember> Members => _members;

    /// <summary>받은 초대 (답하거나 수명이 지나면 서버가 버린다 — 오래된 것은 <see cref="WorldConnection.RespondPartyInvite"/> 가 NoInvite).</summary>
    public IReadOnlyList<PartyInvited> Invites => _invites;

    /// <summary>파티원(나 말고)의 마지막 위치 · HP. 같은 존이 아니면 <c>MapId</c> · <c>Instance</c> 로 어디 있는지 안다.</summary>
    public bool TryGetVitals(string characterId, out PartyMemberVitals vitals) => _vitals.TryGetValue(characterId, out vitals!);

    public bool IsLeader(string characterId) => InParty && LeaderId == characterId;

    /// <summary>파티가 바뀌었다 (들어감 · 나감 · 파티원 · 파티장 · 분배 규칙).</summary>
    public event Action? Changed;

    /// <summary>파티원 위치 · HP 가 왔다.</summary>
    public event Action? VitalsChanged;

    /// <summary>초대를 받았다.</summary>
    public event Action<PartyInvited>? Invited;

    /// <summary>요청 결과 · 알림 (<see cref="WorldPartyActions"/> · <see cref="WorldPartyResultCodes"/> — 강퇴 · 거절 · 인스턴스 입장 거절도).</summary>
    public event Action<PartyResult>? Result;

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<PartyState>(Handle);
        connection.Route<PartyVitals>(Handle);
        connection.Route<PartyInvited>(Handle);
        connection.Route<PartyResult>(Handle);
    }

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case PartyState state:
                PartyId = state.PartyId;
                LeaderId = state.LeaderId;
                LootRule = state.LootRule;
                _members.Clear();
                _members.AddRange(state.Members);
                var keep = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in state.Members)
                {
                    keep.Add(member.Id);
                }

                foreach (var gone in new List<string>(_vitals.Keys))
                {
                    if (!keep.Contains(gone))
                    {
                        _vitals.Remove(gone);
                    }
                }

                if (InParty)
                {
                    _invites.Clear(); // 들어갔다 — 남은 초대는 쓸 수 없다
                }

                Changed?.Invoke();
                break;
            case PartyVitals vitals:
                foreach (var member in vitals.Members)
                {
                    _vitals[member.Id] = member;
                }

                VitalsChanged?.Invoke();
                break;
            case PartyInvited invited:
                _invites.RemoveAll(i => i.FromId == invited.FromId);
                _invites.Add(invited);
                Invited?.Invoke(invited);
                break;
            case PartyResult result:
                Result?.Invoke(result);
                break;
        }
    }

    internal void Forget(string fromId) => _invites.RemoveAll(i => i.FromId == fromId);
}

/// <summary>파티 요청 — <c>connection.InviteToParty(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Party"/> 의 이벤트로 온다.</summary>
public static class WorldPartyRequests
{
    /// <summary>파티원 모두에게 말한다 (다른 서버의 파티원도). 파티가 없으면 <see cref="WorldConnection.ChatRejected"/> 로 NoParty.</summary>
    public static bool SayToParty(this WorldConnection connection, string text) => connection.Chat(WorldChatChannels.Party, text);

    /// <summary>캐릭터 이름으로 파티에 초대한다 (파티가 있으면 파티장만). 결과는 <see cref="WorldParty.Result"/> (Invite).</summary>
    public static bool InviteToParty(this WorldConnection connection, string characterName) => connection.Send(new PartyInvite { Target = characterName });

    /// <summary>받은 초대(<see cref="WorldParty.Invites"/> 의 <c>FromId</c>)에 답한다. 수락하면 <see cref="WorldParty.Changed"/>.</summary>
    public static bool RespondPartyInvite(this WorldConnection connection, string fromId, bool accept)
    {
        connection.Party.Forget(fromId);
        return connection.Send(new PartyRespond { From = fromId, Accept = accept });
    }

    /// <summary>파티를 떠난다 (파티장이면 다음 사람이 파티장, 둘만 남았으면 해산).</summary>
    public static bool LeaveParty(this WorldConnection connection) => connection.Send(new PartyLeave());

    /// <summary>파티원을 내보낸다 (파티장만).</summary>
    public static bool KickFromParty(this WorldConnection connection, string characterId) => connection.Send(new PartyKick { MemberId = characterId });

    /// <summary>파티장을 넘긴다 (파티장만).</summary>
    public static bool PromoteToLeader(this WorldConnection connection, string characterId) => connection.Send(new PartyPromote { MemberId = characterId });

    /// <summary>분배 규칙(<see cref="WorldPartyLootRules"/>)을 바꾼다 (파티장만).</summary>
    public static bool SetPartyLootRule(this WorldConnection connection, byte rule) => connection.Send(new PartySetLoot { Rule = rule });
}
