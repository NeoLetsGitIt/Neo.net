using System;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>화면에 쓰는 문구 — 채팅 한 줄 · 서버 결과 코드의 뜻 (2D · 3D 클라이언트가 함께 쓴다).</summary>
public static class WanderText
{
    public static string ChatLine(ChatMessage m) => m.Channel switch
    {
        WorldChatChannels.Zone => Texts.Get("reason.zone", m.From, m.Text),
        WorldChatChannels.Whisper => Texts.Get("reason.whisper", m.From, m.To, m.Text),
        WorldChatChannels.Party => Texts.Get("reason.party", m.From, m.Text),
        WorldChatChannels.Guild => Texts.Get("reason.guild", m.From, m.Text),
        _ => $"{m.From}: {m.Text}",
    };

    public static string RejectReason(byte code) => code switch
    {
        WorldChatResultCodes.TooLong => Texts.Get("reason.too_long"),
        WorldChatResultCodes.RateLimited => Texts.Get("reason.too_often"),
        WorldChatResultCodes.Blocked => Texts.Get("reason.blocked"),
        WorldChatResultCodes.TargetNotFound => Texts.Get("reason.not_online"),
        WorldChatResultCodes.NoParty => Texts.Get("reason.no_party"),
        WorldChatResultCodes.NoGuild => Texts.Get("common.no_guild"),
        _ => Texts.Get("common.code", code),
    };

    public static string SkillReason(byte code) => code switch
    {
        WorldSkillResultCodes.NoTarget => Texts.Get("reason.no_target"),
        WorldSkillResultCodes.TargetDead => Texts.Get("reason.target_dead"),
        WorldSkillResultCodes.OutOfRange => Texts.Get("reason.too_far"),
        WorldSkillResultCodes.NotVisible => Texts.Get("reason.not_visible"),
        WorldSkillResultCodes.InvalidTarget => Texts.Get("reason.bad_target"),
        WorldSkillResultCodes.Dead => Texts.Get("reason.you_dead"),
        _ => Texts.Get("common.code", code),
    };

    public static string PartyReason(byte code) => code switch
    {
        WorldPartyResultCodes.NotFound => Texts.Get("reason.not_online"),
        WorldPartyResultCodes.AlreadyInParty => Texts.Get("reason.already_in_party"),
        WorldPartyResultCodes.Full => Texts.Get("reason.party_full"),
        WorldPartyResultCodes.NotLeader => Texts.Get("reason.leader_only"),
        WorldPartyResultCodes.NoInvite => Texts.Get("reason.no_invite"),
        WorldPartyResultCodes.NotInParty => Texts.Get("reason.not_in_party"),
        WorldPartyResultCodes.Declined => Texts.Get("common.invite_declined"),
        WorldPartyResultCodes.Self => Texts.Get("common.self"),
        WorldPartyResultCodes.LeaderFirst => Texts.Get("reason.leader_first"),
        WorldPartyResultCodes.NeedParty => Texts.Get("reason.need_party"),
        WorldPartyResultCodes.LevelTooLow => Texts.Get("common.level_low"),
        WorldPartyResultCodes.NoServer => Texts.Get("reason.no_server"),
        _ => Texts.Get("common.code", code),
    };

    /// <summary>입력한 한 줄을 보낸다: 그냥 쓰면 주변, <c>/z</c> 존 · <c>/w 이름</c> 귓속말 · <c>/p</c> 파티 · <c>/g</c> 길드.</summary>
    public static void SendChat(WorldConnection c, string line)
    {
        line = line.Trim();
        if (line.Length == 0) return;
        if (line.StartsWith("/z ", StringComparison.Ordinal)) c.SayToZone(line[3..]);
        else if (line.StartsWith("/w ", StringComparison.Ordinal) && line[3..].Split(' ', 2) is [var name, var text]) c.Whisper(name, text);
        else if (line.StartsWith("/p ", StringComparison.Ordinal)) c.SayToParty(line[3..]);
        else if (line.StartsWith("/g ", StringComparison.Ordinal)) c.SayToGuild(line[3..]);
        else c.Say(line);
    }
}
