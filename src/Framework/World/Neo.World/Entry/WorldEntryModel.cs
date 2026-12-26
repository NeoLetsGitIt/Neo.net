using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 입장 · 디렉터리 설정 (<c>Neo:World:Entry</c>, docs/MMORPG_SERVER_DESIGN.md §6 · §8.4).
/// 게이트웨이와 존 서버가 같은 값을 쓴다 (티켓 수명 · 채널 정원 · 임대).
/// </summary>
public sealed class WorldEntryOptions
{
    /// <summary>이 존 서버의 ID (디렉터리 · 티켓 · 세션 잠금). 비우면 <c>{머신 이름}-{프로세스 ID}</c>.</summary>
    public string? ServerId { get; set; }

    /// <summary>클라이언트가 붙을 주소 (Transfer · 게이트웨이 응답). 비우면 <c>Neo:World:TcpAddress</c> (0.0.0.0 이면 머신 이름).</summary>
    public string? PublicHost { get; set; }

    /// <summary>클라이언트가 붙을 TCP 포트. 0 이면 <c>Neo:World:TcpPort</c>.</summary>
    public int PublicTcpPort { get; set; }

    /// <summary>
    /// 클라이언트가 TCP 에 TLS 로 붙는지. 비우면 <c>Neo:World:TlsCertificatePath</c> 가 있을 때 true.
    /// 코드로 TLS 포트를 열었거나 앞단(L4 로드 밸런서)이 TLS 를 풀어 주면 true 로 준다.
    /// </summary>
    public bool? PublicTcpTls { get; set; }

    /// <summary>클라이언트가 붙을 WebSocket 주소 (예: <c>wss://zone-1.example.com/world</c>). 비우면 WebSocket 은 알리지 않는다.</summary>
    public string? PublicWebSocketUrl { get; set; }

    /// <summary>입장 티켓 수명 (일회용, 기본 30초).</summary>
    public TimeSpan TicketLifetime { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>디렉터리에 올린 서버 정보의 임대 — 서버가 죽으면 이 시간 뒤 목록에서 빠진다.</summary>
    public TimeSpan ServerLease { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>서버 정보 · 세션 잠금 갱신 간격 (임대보다 넉넉히 짧게, 3배 이상).</summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>월드 세션 잠금(<c>world:session:{userId}</c>)의 임대.</summary>
    public TimeSpan SessionLease { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>재접속 유예: 연결이 끊겨도 캐릭터를 이 시간 동안 월드에 남긴다. 0 이면 바로 나간다.</summary>
    public TimeSpan ReconnectGrace { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>중복 접속: 이전 서버에 kick 을 보내고 정리(저장 · 퇴장) 응답을 기다리는 시간. 넘으면 새 입장을 Busy 로 돌려보낸다.</summary>
    public TimeSpan KickTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>채널 정원 (배치 기준). 다 차면 가장 한가한 서버에 새 채널을 만든다. 존의 <c>MaxPlayers</c> 는 넘을 수 없는 상한.</summary>
    public int ChannelCapacity { get; set; } = 200;

    /// <summary>
    /// 존 이동을 한꺼번에 처리하는 수 (기본 32). 한 명의 저장 · 배치 응답이 늦어도 나머지는 기다리지 않는다.
    /// 크게 하면 몰릴 때 빨라지지만 DB · Redis 에 한꺼번에 가는 요청도 는다. 1 이면 한 명씩.
    /// </summary>
    public int MaxConcurrentTransfers { get; set; } = 32;

    /// <summary>기본 캐릭터 해석기가 쓰는 시작 맵.</summary>
    public ushort DefaultMapId { get; set; } = 1;

    internal void Validate()
    {
        if (TicketLifetime <= TimeSpan.Zero || ServerLease <= TimeSpan.Zero || SessionLease <= TimeSpan.Zero || RefreshInterval <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("Neo:World:Entry 의 TicketLifetime · ServerLease · SessionLease · RefreshInterval 은 0 보다 커야 합니다.");
        }

        if (RefreshInterval * 2 > ServerLease || RefreshInterval * 2 > SessionLease)
        {
            throw new InvalidOperationException("Neo:World:Entry:RefreshInterval 은 ServerLease · SessionLease 의 절반보다 짧아야 합니다 (갱신 전에 임대가 끝나지 않게).");
        }

        if (ChannelCapacity < 1)
        {
            throw new InvalidOperationException("Neo:World:Entry:ChannelCapacity 는 1 이상이어야 합니다.");
        }

        if (MaxConcurrentTransfers < 1)
        {
            throw new InvalidOperationException("Neo:World:Entry:MaxConcurrentTransfers 는 1 이상이어야 합니다.");
        }
    }
}

/// <summary>디렉터리에 올라간 존 서버 하나 (임대 안에 갱신된 것만 보인다).</summary>
public sealed record WorldServerInfo
{
    public required string ServerId { get; init; }

    public required string Host { get; init; }

    public int TcpPort { get; init; }

    /// <summary>TCP 포트가 TLS 를 받는다.</summary>
    public bool TcpTls { get; init; }

    public string? WebSocketUrl { get; init; }

    /// <summary>띄울 수 있는 맵.</summary>
    public IReadOnlyList<ushort> Maps { get; init; } = [];

    /// <summary>월드 세션 수 (끊긴 채 유예 중인 캐릭터 포함).</summary>
    public int Sessions { get; init; }

    /// <summary>틱 여유 0~1 (1 = 한가함).</summary>
    public double TickHeadroom { get; init; } = 1;

    /// <summary>존별 플레이어 수 (키: <see cref="ZoneId.ToString"/>).</summary>
    public IReadOnlyDictionary<string, int> Zones { get; init; } = new Dictionary<string, int>();

    public int PlayersIn(ZoneId zone) => Zones.TryGetValue(zone.ToString(), out var n) ? n : 0;
}

/// <summary>일회용 입장 티켓의 내용 (Redis <c>world:ticket:{토큰}</c>, §6).</summary>
public sealed record WorldTicket
{
    public required string UserId { get; init; }

    public required string CharacterId { get; init; }

    public required string ServerId { get; init; }

    public ushort MapId { get; init; }

    public ushort Channel { get; init; }

    public uint Instance { get; init; }

    /// <summary>도착 위치 (존 이동). 비우면 맵의 입장 위치.</summary>
    public float? X { get; init; }

    public float? Z { get; init; }

    public DateTimeOffset IssuedAt { get; init; }

    /// <summary>캐릭터 이름 (채팅 · 귓속말). 존 서버가 캐릭터를 읽지 않아도(저장을 끔) 이름을 안다. 없으면 캐릭터 ID.</summary>
    public string? CharacterName { get; init; }

    /// <summary>인스턴스 주인 (<see cref="IWorldInstanceStore"/>: <c>party:…</c> · <c>user:…</c>) — 띄운 서버가 기록의 임대를 늘리고 닫을 때 지운다.</summary>
    public string? InstanceOwner { get; init; }

    /// <summary>심리스 경계: 걸어서 넘어갈 준비로 미리 붙는 티켓이면 넘어가기 번호 — 들이지 않고 기다리게 한다 (§13).</summary>
    public string? CrossingId { get; init; }

    /// <summary>심리스 경계: 지금 플레이어가 있는 서버 (붙었다고 알려 줄 곳).</summary>
    public string? CrossingFrom { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ZoneId Zone => new(MapId, Channel, Instance);
}

/// <summary>게이트웨이 응답 · Transfer 내용: 어디에 무엇을 들고 붙을지. <c>Tls</c> 면 TCP 는 TLS 로 붙는다 (인증서 이름은 <c>Host</c>).</summary>
public sealed record WorldEntryGrant(string Host, int Port, string? WsUrl, string Ticket, ushort MapId, ushort Channel, uint Instance, int ExpiresInSeconds, bool Tls = false);

/// <summary>
/// 계정 단위 월드 세션 잠금 (<c>world:session:{userId}</c>, §6) — 한 계정은 월드에 한 곳에만 있다.
/// <see cref="SessionId"/> 가 빈 문자열이면 다른 서버로 옮기는 중 (그 서버의 첫 입장이 가져간다).
/// </summary>
public sealed record WorldSessionLease
{
    public required string UserId { get; init; }

    public required string ServerId { get; init; }

    public string SessionId { get; init; } = "";

    public string CharacterId { get; init; } = "";

    public ushort MapId { get; init; }

    public ushort Channel { get; init; }

    public uint Instance { get; init; }

    /// <summary>연결이 끊겨 재접속 유예 중 — 게이트웨이는 같은 서버 · 존으로 티켓을 준다.</summary>
    public bool Detached { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ZoneId Zone => new(MapId, Channel, Instance);
}

/// <summary>존 서버끼리 주고받는 메시지 (Redis pub/sub).</summary>
public sealed record WorldBusMessage
{
    public required WorldBusMessageKind Kind { get; init; }

    public string UserId { get; init; } = "";

    /// <summary>kick 사유 (<c>duplicate</c> · <c>sanctioned</c>, Neo.Realtime 의 neo.kicked 와 같다).</summary>
    public string Reason { get; init; } = "";

    public string RequestId { get; init; } = "";

    /// <summary>응답(KickAck · WhisperAck)을 받을 서버. 비우면 응답하지 않는다.</summary>
    public string? ReplyTo { get; init; }

    /// <summary>귓속말: 보낸 캐릭터 이름.</summary>
    public string From { get; init; } = "";

    /// <summary>귓속말: 받을 캐릭터 이름 (WhisperAck 에서는 받은 사람의 정확한 이름).</summary>
    public string To { get; init; } = "";

    /// <summary>귓속말: 필터를 거친 본문.</summary>
    public string Text { get; init; } = "";

    /// <summary>파티 메시지: 파티 ID.</summary>
    public string PartyId { get; init; } = "";

    /// <summary>파티 메시지: 바뀐 뒤의 버전 (해산이면 지운 버전 + 1) · 초대 응답 · 알림의 결과 코드 · 동작.</summary>
    public long Version { get; init; }

    public byte Code { get; init; }

    public byte Action { get; init; }

    /// <summary>파티 메시지: 파티 JSON (해산이면 비움) · 위치 묶음 JSON · 초대한 캐릭터 ID.</summary>
    public string Payload { get; init; } = "";

    /// <summary>파티 메시지: 파티에서 빠진 사용자 ID.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Users { get; init; }

    /// <summary><see cref="WorldBusMessageKind.Feature"/>: 어느 기능의 무슨 메시지인지.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Topic { get; init; }

    /// <summary>길드 메시지: 길드 ID.</summary>
    public string GuildId { get; init; } = "";

    /// <summary>길드 금고: 바뀐 뒤 골드 · 바뀐 양.</summary>
    public long Amount { get; init; }

    public long Delta { get; init; }
}

public enum WorldBusMessageKind
{
    /// <summary>이 사용자의 월드 세션을 정리(저장 · 퇴장)하고 끊어라.</summary>
    Kick = 1,

    /// <summary>정리했다 (세션 잠금을 풀었다).</summary>
    KickAck = 2,

    /// <summary>이 이름의 캐릭터가 이 서버에 있으면 귓속말을 전하고 WhisperAck 로 답하라 (모든 서버에 보낸다).</summary>
    Whisper = 3,

    /// <summary>귓속말을 전했다.</summary>
    WhisperAck = 4,

    /// <summary>이 이름의 캐릭터가 이 서버에 있으면 파티 초대를 전하고 PartyInviteAck 로 답하라 (모든 서버에).</summary>
    PartyInvite = 5,

    PartyInviteAck = 6,

    /// <summary>파티가 바뀌었다 (파티원이 있는 서버에) — 이 서버의 파티원에게 PartyState 를.</summary>
    PartyChanged = 7,

    /// <summary>파티 채팅 (파티원이 있는 서버에) — 이 서버의 파티원에게.</summary>
    PartyChat = 8,

    /// <summary>한 서버의 파티원 위치 · HP 묶음 (그 파티원이 있는 서버에).</summary>
    PartyVitals = 9,

    /// <summary>이 사용자에게 PartyResult 알림 (초대 거절 등).</summary>
    PartyNotice = 10,

    /// <summary>이 이름의 캐릭터가 이 서버에 있으면 길드 초대를 전하고 GuildInviteAck 로 답하라 (모든 서버에, M9).</summary>
    GuildInvite = 11,

    GuildInviteAck = 12,

    /// <summary>길드가 바뀌었다 (길드원이 있는 서버에 — 큰 길드면 모든 서버에, 아래도 같다) — 이 서버의 길드원에게 GuildState 를.</summary>
    GuildChanged = 13,

    /// <summary>길드 채팅.</summary>
    GuildChat = 14,

    /// <summary>길드원이 접속 · 퇴장했다.</summary>
    GuildPresence = 15,

    /// <summary>길드 금고가 바뀌었다.</summary>
    GuildBank = 16,

    /// <summary>이 사용자에게 GuildResult 알림 (초대 거절 등).</summary>
    GuildNotice = 17,

    /// <summary>이 캐릭터(<see cref="WorldBusMessage.Payload"/>)에게 새 우편이 왔다 (모든 서버에, M10).</summary>
    MailArrived = 18,

    /// <summary>심리스 경계 (§13): 이웃 존(<see cref="WorldBusMessage.Payload"/>)을 띄우고 이쪽과 이어라.</summary>
    BorderOpen = 19,

    /// <summary>이 사용자가 미리 붙었다 (<see cref="WorldBusMessage.RequestId"/> = 넘어가기 번호).</summary>
    BorderReady = 20,

    /// <summary>멀어졌다 — 미리 붙은 연결을 닫아라.</summary>
    BorderCancel = 21,

    /// <summary>넘어갔다 — 저장 · 잠금 넘기기를 마쳤으니 미리 붙은 연결로 맡아라 (<see cref="WorldBusMessage.Payload"/> = 상태).</summary>
    BorderHandOff = 22,

    /// <summary>맡았다 (<see cref="WorldBusMessage.Code"/> 0) · 못 맡았다.</summary>
    BorderHandOffAck = 23,

    /// <summary>게임의 기능이 주고받는 메시지 — 무엇인지는 <see cref="WorldBusMessage.Topic"/> (<see cref="WorldFeatureRegistry.OnBus(string, Func{WorldBusMessage, Task}, bool)"/>).</summary>
    Feature = 100,
}

/// <summary>kick 사유 문자열.</summary>
public static class WorldKickReasons
{
    public const string Duplicate = "duplicate";

    public const string Sanctioned = "sanctioned";
}

/// <summary>입장할 캐릭터 (어느 맵 · 어디에 있는지).</summary>
public sealed record WorldCharacter(string CharacterId, ushort MapId, float? X = null, float? Z = null, string? Name = null);

/// <summary>
/// 캐릭터 소유 확인 · 위치 (게이트웨이). 캐릭터 엔터티 · 저장은 M4 — 서비스가 자기 캐릭터 테이블로 구현한다.
/// 기본(<see cref="DefaultWorldCharacterResolver"/>)은 캐릭터 ID 가 사용자 ID 와 같을 때만 시작 맵으로 들인다.
/// </summary>
public interface IWorldCharacterResolver
{
    /// <summary>이 사용자의 캐릭터면 위치를, 아니면 null.</summary>
    Task<WorldCharacter?> ResolveAsync(string userId, string characterId, CancellationToken cancellationToken = default);
}

/// <summary>캐릭터 테이블이 생기기 전의 기본값: 계정 하나 = 캐릭터 하나 (캐릭터 ID = 사용자 ID), 시작 맵 <see cref="WorldEntryOptions.DefaultMapId"/>.</summary>
public sealed class DefaultWorldCharacterResolver(Microsoft.Extensions.Options.IOptions<WorldOptions> options) : IWorldCharacterResolver
{
    public Task<WorldCharacter?> ResolveAsync(string userId, string characterId, CancellationToken cancellationToken = default)
        => Task.FromResult(characterId == userId ? new WorldCharacter(characterId, options.Value.Entry.DefaultMapId) : null);
}
