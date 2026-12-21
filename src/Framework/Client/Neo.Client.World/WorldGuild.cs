using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>길드 등급 (<c>GuildMemberInfo.rank</c>) — 서버 Neo.World.Guild.GuildRanks 와 같다. 숫자가 작을수록 높다.</summary>
public static class WorldGuildRanks
{
    public const byte Master = 1;
    public const byte Officer = 2;
    public const byte Member = 3;
}

/// <summary><c>GuildResult.action</c> — 서버 Neo.World.Guild.GuildActions 와 같다.</summary>
public static class WorldGuildActions
{
    public const byte Create = 1;
    public const byte Invite = 2;
    public const byte Respond = 3;
    public const byte Leave = 4;
    public const byte Kick = 5;
    public const byte SetRank = 6;
    public const byte Transfer = 7;
    public const byte Disband = 8;
    public const byte Deposit = 9;
    public const byte Withdraw = 10;
}

/// <summary><c>GuildResult.code</c> — 서버 Neo.World.Guild.GuildResultCodes 와 같다.</summary>
public static class WorldGuildResultCodes
{
    public const byte Ok = 0;
    public const byte NotFound = 1;
    public const byte AlreadyInGuild = 2;
    public const byte NotInGuild = 3;
    public const byte NoPermission = 4;
    public const byte Full = 5;
    public const byte NoInvite = 6;

    /// <summary>상대가 초대를 거절했다 (초대한 사람에게 오는 알림 — <c>name</c> 이 상대).</summary>
    public const byte Declined = 7;

    public const byte Self = 8;
    public const byte Busy = 9;
    public const byte NameTaken = 10;
    public const byte InvalidName = 11;
    public const byte NotEnoughGold = 12;
    public const byte InvalidRank = 13;

    /// <summary>길드장은 다른 길드원이 있으면 떠날 수 없다 — 먼저 넘긴다.</summary>
    public const byte MasterMustTransfer = 14;

    /// <summary>해산하려면 금고가 비어 있어야 한다.</summary>
    public const byte BankNotEmpty = 15;

    public const byte Unavailable = 16;
    public const byte Loading = 17;
    public const byte InvalidAmount = 18;
}

/// <summary>
/// 내 길드 (<see cref="WorldConnection.Guild"/>, 메인 스레드에서 채운다): 길드원 · 등급 · 접속 상태 · 금고 · 받은 초대.
/// 길드는 DB 에 남으므로 존 이동 · 재접속 · 다시 입장해도 서버가 GuildState 를 다시 보낸다.
/// </summary>
public sealed class WorldGuild
{
    private readonly List<GuildMemberInfo> _members = new();
    private readonly List<GuildInvited> _invites = new();

    /// <summary>길드 ID (없으면 빈 문자열).</summary>
    public string GuildId { get; private set; } = "";

    public bool InGuild => GuildId.Length > 0;

    public string Name { get; private set; } = "";

    /// <summary>길드 금고 골드 (원장).</summary>
    public uint Bank { get; private set; }

    /// <summary>길드원 (들어온 순서, 나 포함). <c>Online</c> 은 <see cref="PresenceChanged"/> 로 고쳐진다.</summary>
    public IReadOnlyList<GuildMemberInfo> Members => _members;

    /// <summary>받은 초대 (답하거나 수명이 지나면 서버가 버린다).</summary>
    public IReadOnlyList<GuildInvited> Invites => _invites;

    public bool TryGetMember(string characterId, out GuildMemberInfo member)
    {
        var index = _members.FindIndex(m => m.Id == characterId);
        member = index >= 0 ? _members[index] : default;
        return index >= 0;
    }

    /// <summary>그 캐릭터의 등급 (길드에 없으면 0).</summary>
    public byte RankOf(string characterId) => TryGetMember(characterId, out var member) ? member.Rank : (byte)0;

    /// <summary>길드가 바뀌었다 (들어감 · 나감 · 길드원 · 등급 · 금고 첫 값).</summary>
    public event Action? Changed;

    /// <summary>길드원이 접속 · 퇴장했다 (캐릭터 ID, 접속 여부).</summary>
    public event Action<string, bool>? PresenceChanged;

    /// <summary>금고가 바뀌었다 (넣기 · 꺼내기 — 누가 · 얼마).</summary>
    public event Action<GuildBank>? BankChanged;

    /// <summary>초대를 받았다.</summary>
    public event Action<GuildInvited>? Invited;

    /// <summary>요청 결과 · 알림 (<see cref="WorldGuildActions"/> · <see cref="WorldGuildResultCodes"/> — 거절 · 강퇴 알림도).</summary>
    public event Action<GuildResult>? Result;

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case GuildState state:
                GuildId = state.GuildId;
                Name = state.Name;
                Bank = state.Bank;
                _members.Clear();
                _members.AddRange(state.Members);
                if (InGuild)
                {
                    _invites.Clear(); // 들어갔다 — 남은 초대는 쓸 수 없다
                }

                Changed?.Invoke();
                break;
            case GuildPresence presence:
                var index = _members.FindIndex(m => m.Id == presence.Id);
                if (index >= 0)
                {
                    var member = _members[index];
                    member.Online = presence.Online;
                    _members[index] = member;
                }

                PresenceChanged?.Invoke(presence.Id, presence.Online);
                break;
            case GuildBank bank:
                Bank = bank.Gold;
                BankChanged?.Invoke(bank);
                break;
            case GuildInvited invited:
                _invites.RemoveAll(i => i.GuildId == invited.GuildId);
                _invites.Add(invited);
                Invited?.Invoke(invited);
                break;
            case GuildResult result:
                Result?.Invoke(result);
                break;
        }
    }

    internal void Forget(string guildId) => _invites.RemoveAll(i => i.GuildId == guildId);
}
