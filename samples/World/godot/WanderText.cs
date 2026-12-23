using System;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>화면에 쓰는 문구 — 채팅 한 줄 · 서버 결과 코드의 뜻 (2D · 3D 클라이언트가 함께 쓴다).</summary>
public static class WanderText
{
    public static string ChatLine(ChatMessage m) => m.Channel switch
    {
        WorldChatChannels.Zone => $"[존] {m.From}: {m.Text}",
        WorldChatChannels.Whisper => $"[귓] {m.From} → {m.To}: {m.Text}",
        WorldChatChannels.Party => $"[파티] {m.From}: {m.Text}",
        WorldChatChannels.Guild => $"[길드] {m.From}: {m.Text}",
        _ => $"{m.From}: {m.Text}",
    };

    public static string RejectReason(byte code) => code switch
    {
        WorldChatResultCodes.TooLong => "너무 김",
        WorldChatResultCodes.RateLimited => "너무 자주",
        WorldChatResultCodes.Blocked => "쓸 수 없는 말",
        WorldChatResultCodes.TargetNotFound => "그 이름은 접속해 있지 않음",
        WorldChatResultCodes.NoParty => "파티가 없음",
        WorldChatResultCodes.NoGuild => "길드가 없음",
        _ => $"코드 {code}",
    };

    public static string SkillReason(byte code) => code switch
    {
        WorldSkillResultCodes.NoTarget => "타깃 없음",
        WorldSkillResultCodes.TargetDead => "이미 쓰러짐",
        WorldSkillResultCodes.OutOfRange => "너무 멂",
        WorldSkillResultCodes.NotVisible => "보이지 않음",
        WorldSkillResultCodes.InvalidTarget => "칠 수 없는 대상",
        WorldSkillResultCodes.Dead => "쓰러져 있음",
        _ => $"코드 {code}",
    };

    public static string PartyReason(byte code) => code switch
    {
        WorldPartyResultCodes.NotFound => "그 이름은 접속해 있지 않음",
        WorldPartyResultCodes.AlreadyInParty => "이미 다른 파티",
        WorldPartyResultCodes.Full => "파티가 가득 참",
        WorldPartyResultCodes.NotLeader => "파티장만 할 수 있음",
        WorldPartyResultCodes.NoInvite => "초대가 끝남",
        WorldPartyResultCodes.NotInParty => "파티에 없음",
        WorldPartyResultCodes.Declined => "초대를 거절함",
        WorldPartyResultCodes.Self => "자기 자신",
        WorldPartyResultCodes.LeaderFirst => "파티장이 먼저 들어가야 함",
        WorldPartyResultCodes.NeedParty => "파티가 있어야 함",
        WorldPartyResultCodes.LevelTooLow => "레벨이 모자람",
        WorldPartyResultCodes.NoServer => "던전을 열 서버가 없음",
        _ => $"코드 {code}",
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
