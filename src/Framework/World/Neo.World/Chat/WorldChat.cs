using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Chat;

/// <summary>채팅 채널 (<c>ChatSend.channel</c> · <c>ChatMessage.channel</c>).</summary>
public static class ChatChannels
{
    /// <summary>주변 — 말한 사람의 시야 반경 안 (AOI 격자로 찾는다).</summary>
    public const byte Say = 1;

    /// <summary>존(맵 · 채널 · 인스턴스) 전체.</summary>
    public const byte Zone = 2;

    /// <summary>귓속말 — 캐릭터 이름으로, 다른 존 서버에 있어도 (백플레인 메시지).</summary>
    public const byte Whisper = 3;

    /// <summary>파티 — 자리만 잡아 두었다 (파티 기능이 생기면). 지금은 <see cref="ChatResultCodes.Unsupported"/>.</summary>
    public const byte Party = 4;

    /// <summary>길드 — 서버 여러 대에 걸친 길드원 모두 (M9).</summary>
    public const byte Guild = 5;

    /// <summary>우편 — 채팅으로는 쓸 수 없다. 우편 제목 · 본문을 <see cref="IChatFilter"/> 에 넘길 때의 채널 (M10).</summary>
    public const byte Mail = 6;
}

/// <summary>채팅 거절 사유 (<c>ChatResult.code</c>).</summary>
public static class ChatResultCodes
{
    public const byte Empty = 1;
    public const byte TooLong = 2;
    public const byte RateLimited = 3;
    public const byte Blocked = 4;
    public const byte TargetNotFound = 5;
    public const byte Unsupported = 6;
    public const byte NotInZone = 7;

    /// <summary>파티 채팅인데 파티가 없다.</summary>
    public const byte NoParty = 8;

    /// <summary>길드 채팅인데 길드가 없다.</summary>
    public const byte NoGuild = 9;
}

/// <summary>채팅 설정 (<c>Neo:World:Chat</c>).</summary>
public sealed class WorldChatOptions
{
    /// <summary>본문 최대 길이 (UTF-16 글자 수, 앞뒤 공백을 뺀 뒤).</summary>
    public int MaxLength { get; set; } = 200;

    /// <summary>세션당 초당 채팅 수 (토큰 버킷 채움 속도).</summary>
    public double MessagesPerSecond { get; set; } = 1;

    /// <summary>한 번에 몰아 보낼 수 있는 채팅 수 (토큰 버킷 크기).</summary>
    public double Burst { get; set; } = 5;

    /// <summary>다른 존 서버의 귓속말 응답을 기다리는 시간. 넘으면 받는 사람 없음.</summary>
    public TimeSpan WhisperTimeout { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>필터에 넘기는 채팅 하나.</summary>
public readonly record struct ChatFilterContext(IWorldSession Session, byte Channel, string Speaker, string Target, string Text);

/// <summary>
/// 채팅 필터 (금칙어 · 스팸 · 제재된 사용자). <b>I/O 스레드에서</b> 불리므로 빨리 끝나야 한다 (외부 호출은 미리 받아 둔 목록으로).
/// <c>AddNeoWorld(...).AddZones().UseChatFilter&lt;T&gt;()</c> 로 바꾼다. 기본은 그대로 통과.
/// </summary>
public interface IChatFilter
{
    /// <summary>보낼 본문을 돌려준다 (가린 본문도 된다). null 이면 막는다 (<see cref="ChatResultCodes.Blocked"/>).</summary>
    string? Filter(in ChatFilterContext context);
}

/// <summary>기본 필터 — 그대로 통과.</summary>
public sealed class PassThroughChatFilter : IChatFilter
{
    public string? Filter(in ChatFilterContext context) => context.Text;
}

/// <summary>
/// 월드 채팅: 길이 · 속도 제한 · 필터를 I/O 스레드에서 거친 뒤 —
/// 주변 · 존은 존 입력 큐로 넘겨 존 틱이 받을 사람을 정하고(주변은 AOI 격자 3×3 셀 + 시야 반경),
/// 귓속말은 이 서버에서 이름으로 찾고, 없으면 백플레인으로 모든 존 서버에 물어 본다 (<see cref="WorldEntryHost"/>).
/// </summary>
public sealed class WorldChat
{
    private readonly WorldZones _zones;
    private readonly IChatFilter _filter;
    private readonly WorldChatOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<WorldChat> _logger;
    private readonly Lazy<WorldEntryHost?> _entry;
    private readonly ConcurrentDictionary<long, Bucket> _buckets = new();

    public WorldChat(WorldZones zones, IChatFilter filter, IOptions<WorldOptions> options, IServiceProvider services, ILogger<WorldChat> logger, TimeProvider? time = null)
    {
        _zones = zones;
        _filter = filter;
        _options = options.Value.Chat;
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _entry = new(() => (WorldEntryHost?)services.GetService(typeof(WorldEntryHost)));
    }

    /// <summary><c>ChatSend</c> 하나 (I/O 스레드).</summary>
    public void OnSend(IWorldSession session, ChatSend send)
    {
        var text = send.Text.Trim();
        if (text.Length == 0)
        {
            Reject(session, send.Channel, ChatResultCodes.Empty);
            return;
        }

        if (text.Length > _options.MaxLength)
        {
            Reject(session, send.Channel, ChatResultCodes.TooLong);
            return;
        }

        if (!TryTake(session.Id))
        {
            Reject(session, send.Channel, ChatResultCodes.RateLimited);
            return;
        }

        if (send.Channel is not (ChatChannels.Say or ChatChannels.Zone or ChatChannels.Whisper or ChatChannels.Party or ChatChannels.Guild))
        {
            Reject(session, send.Channel, ChatResultCodes.Unsupported);
            return;
        }

        var zone = _zones.ZoneOf(session.Id);
        if (zone is null)
        {
            Reject(session, send.Channel, ChatResultCodes.NotInZone);
            return;
        }

        var entry = _entry.Value;
        var speaker = entry?.ChatNameOf(session.Id) ?? $"Player{session.Id}";
        var target = send.Channel == ChatChannels.Whisper ? send.Target.Trim() : "";
        var filtered = _filter.Filter(new ChatFilterContext(session, send.Channel, speaker, target, text));
        if (filtered is null)
        {
            Reject(session, send.Channel, ChatResultCodes.Blocked);
            return;
        }

        if (send.Channel == ChatChannels.Party)
        {
            if (entry is null || !entry.SendPartyChat(session.Id, speaker, filtered))
            {
                Reject(session, send.Channel, ChatResultCodes.NoParty);
            }

            return;
        }

        if (send.Channel == ChatChannels.Guild)
        {
            if (entry is null || !entry.SendGuildChat(session.Id, speaker, filtered))
            {
                Reject(session, send.Channel, ChatResultCodes.NoGuild);
            }

            return;
        }

        if (send.Channel != ChatChannels.Whisper)
        {
            zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Chat, Session = session, Payload = new ZoneChat(send.Channel, speaker, filtered) });
            return;
        }

        if (target.Length == 0 || entry is null)
        {
            Reject(session, send.Channel, ChatResultCodes.TargetNotFound);
            return;
        }

        _ = WhisperAsync(entry, session, speaker, target, filtered); // 다른 서버에 묻는 동안 I/O 스레드를 막지 않는다
    }

    /// <summary>세션이 끊겼다 — 속도 제한 상태를 지운다.</summary>
    public void Forget(IWorldSession session) => _buckets.TryRemove(session.Id, out _);

    internal static void Deliver(IWorldSession session, byte channel, uint speakerId, string from, string to, string text)
    {
        session.Send(new ChatMessage { Channel = channel, SpeakerId = speakerId, From = from, To = to, Text = text });
        session.Flush();
    }

    private async Task WhisperAsync(WorldEntryHost entry, IWorldSession session, string speaker, string target, string text)
    {
        try
        {
            var to = await entry.WhisperAsync(speaker, target, text, _options.WhisperTimeout).ConfigureAwait(false);
            if (to is null)
            {
                Reject(session, ChatChannels.Whisper, ChatResultCodes.TargetNotFound);
                return;
            }

            Deliver(session, ChatChannels.Whisper, 0, speaker, to, text); // 보낸 사람에게도 ("→ 받는 사람")
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "귓속말을 보내지 못했습니다: {From} → {To}", speaker, target);
            Reject(session, ChatChannels.Whisper, ChatResultCodes.TargetNotFound);
        }
    }

    private bool TryTake(long sessionId)
    {
        var bucket = _buckets.GetOrAdd(sessionId, static (_, burst) => new Bucket { Tokens = burst, Last = 0 }, _options.Burst);
        var now = _time.GetTimestamp();
        lock (bucket)
        {
            if (bucket.Last != 0)
            {
                var elapsed = _time.GetElapsedTime(bucket.Last, now).TotalSeconds;
                bucket.Tokens = Math.Min(_options.Burst, bucket.Tokens + elapsed * _options.MessagesPerSecond);
            }

            bucket.Last = now;
            if (bucket.Tokens < 1)
            {
                return false;
            }

            bucket.Tokens--;
            return true;
        }
    }

    private static void Reject(IWorldSession session, byte channel, byte code)
    {
        session.Send(new ChatResult { Channel = channel, Code = code });
        session.Flush();
    }

    private sealed class Bucket
    {
        public double Tokens;
        public long Last;
    }
}
