using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary><c>PartyResult.action</c> — 서버 Neo.World.Party.PartyActions 와 같다.</summary>
public static class WorldPartyActions
{
    public const byte Invite = 1;
    public const byte Respond = 2;
    public const byte Leave = 3;
    public const byte Kick = 4;
    public const byte Promote = 5;
    public const byte LootRule = 6;

    /// <summary>파티 인스턴스(던전) 입장 — 출구에 들어갔을 때의 거절.</summary>
    public const byte Instance = 7;
}

/// <summary><c>PartyResult.code</c> — 서버 Neo.World.Party.PartyResultCodes 와 같다.</summary>
public static class WorldPartyResultCodes
{
    public const byte Ok = 0;
    public const byte NotFound = 1;
    public const byte AlreadyInParty = 2;
    public const byte Full = 3;
    public const byte NotLeader = 4;
    public const byte NoInvite = 5;
    public const byte NotInParty = 6;

    /// <summary>상대가 초대를 거절했다 (초대한 사람에게 오는 알림 — <c>name</c> 이 상대).</summary>
    public const byte Declined = 7;

    public const byte Self = 8;
    public const byte Busy = 9;
    public const byte InvalidRule = 10;

    /// <summary>인스턴스: 파티가 있어야 한다.</summary>
    public const byte NeedParty = 11;

    /// <summary>인스턴스: 파티장이 먼저 들어가야 한다.</summary>
    public const byte LeaderFirst = 12;

    /// <summary>인스턴스: 레벨이 모자란다.</summary>
    public const byte LevelTooLow = 13;

    /// <summary>인스턴스를 띄울 서버가 없다.</summary>
    public const byte NoServer = 14;
}

/// <summary>분배 규칙 (<c>PartyState.lootRule</c>).</summary>
public static class WorldPartyLootRules
{
    /// <summary>잡은 사람이 모두.</summary>
    public const byte FreeForAll = 1;

    /// <summary>골드는 나누고, 아이템은 차례대로.</summary>
    public const byte RoundRobin = 2;
}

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
