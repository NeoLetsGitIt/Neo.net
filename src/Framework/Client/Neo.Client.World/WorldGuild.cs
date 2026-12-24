using System;
using System.Collections.Generic;
using Neo.World.Protocol;

namespace Neo.Client.World;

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

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<GuildState>(Handle);
        connection.Route<GuildPresence>(Handle);
        connection.Route<GuildBank>(Handle);
        connection.Route<GuildInvited>(Handle);
        connection.Route<GuildResult>(Handle);
    }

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

/// <summary>길드 요청 — <c>connection.CreateGuild(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Guild"/> 의 이벤트로 온다.</summary>
public static class WorldGuildRequests
{
    /// <summary>길드원 모두에게 말한다 (다른 서버의 길드원도). 길드가 없으면 <see cref="WorldConnection.ChatRejected"/> 로 NoGuild.</summary>
    public static bool SayToGuild(this WorldConnection connection, string text) => connection.Chat(WorldChatChannels.Guild, text);

    /// <summary>길드를 만든다 (이름은 월드에서 고유, 서버 설정의 비용을 원장에서 낸다). 결과는 <see cref="WorldGuild.Result"/> (Create), 성공하면 <see cref="WorldGuild.Changed"/>.</summary>
    public static bool CreateGuild(this WorldConnection connection, string name) => connection.Send(new GuildCreate { Name = name });

    /// <summary>캐릭터 이름으로 길드에 초대한다 (간부 이상, 다른 서버의 캐릭터도). 결과는 <see cref="WorldGuild.Result"/> (Invite).</summary>
    public static bool InviteToGuild(this WorldConnection connection, string characterName) => connection.Send(new GuildInvite { Target = characterName });

    /// <summary>받은 초대(<see cref="WorldGuild.Invites"/> 의 <c>GuildId</c>)에 답한다.</summary>
    public static bool RespondGuildInvite(this WorldConnection connection, string guildId, bool accept)
    {
        connection.Guild.Forget(guildId);
        return connection.Send(new GuildRespond { GuildId = guildId, Accept = accept });
    }

    /// <summary>길드를 떠난다 (길드장은 다른 길드원이 있으면 먼저 넘긴다).</summary>
    public static bool LeaveGuild(this WorldConnection connection) => connection.Send(new GuildLeave());

    /// <summary>길드원을 내보낸다 (자기보다 낮은 등급만).</summary>
    public static bool KickFromGuild(this WorldConnection connection, string characterId) => connection.Send(new GuildKick { MemberId = characterId });

    /// <summary>등급을 바꾼다 (길드장만 — <see cref="WorldGuildRanks.Officer"/> · <see cref="WorldGuildRanks.Member"/>).</summary>
    public static bool SetGuildRank(this WorldConnection connection, string characterId, byte rank) => connection.Send(new GuildSetRank { MemberId = characterId, Rank = rank });

    /// <summary>길드장을 넘긴다 (길드장만 — 나는 간부가 된다).</summary>
    public static bool TransferGuild(this WorldConnection connection, string characterId) => connection.Send(new GuildTransfer { MemberId = characterId });

    /// <summary>길드를 해산한다 (길드장만, 금고가 비어 있어야 한다).</summary>
    public static bool DisbandGuild(this WorldConnection connection) => connection.Send(new GuildDisband());

    /// <summary>길드 금고에 골드를 넣는다 (길드원 누구나). 모든 길드원에게 <see cref="WorldGuild.BankChanged"/>.</summary>
    public static bool DepositToGuild(this WorldConnection connection, uint gold) => connection.Send(new GuildDeposit { Gold = gold });

    /// <summary>길드 금고에서 골드를 꺼낸다 (간부 이상).</summary>
    public static bool WithdrawFromGuild(this WorldConnection connection, uint gold) => connection.Send(new GuildWithdraw { Gold = gold });
}
