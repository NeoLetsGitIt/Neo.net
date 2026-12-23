using Neo.World.Characters;
using Neo.World.Chat;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World;

/// <summary>존 서버 설정 — 설정 섹션 <c>Neo:World</c>.</summary>
public sealed class WorldOptions
{
    public const string SectionName = "Neo:World";

    /// <summary>
    /// 원시 TCP 를 받을 포트. 0 이면 열지 않는다 (WebSocket 만, 또는 코드에서 <c>ListenNeoWorldTcp</c>).
    /// 주의: Kestrel 은 코드로 Listen 한 주소가 하나라도 있으면 ASPNETCORE_URLS · --urls 를 무시한다 —
    /// HTTP(WebSocket) 주소는 <c>Kestrel:Endpoints</c> 설정이나 코드로 함께 연다.
    /// </summary>
    public int TcpPort { get; set; }

    /// <summary>TCP 를 받을 주소 (기본: 모든 주소).</summary>
    public string TcpAddress { get; set; } = "0.0.0.0";

    /// <summary>
    /// 원시 TCP 에 TLS 를 씌울 인증서 (PFX). 비우면 평문 — §11-D 는 TLS 를 권한다. 클라이언트에는 입장권 · Transfer 로 알린다
    /// (C# SDK 가 저절로 TLS 로 붙는다). 인증서 이름은 <c>Neo:World:Entry:PublicHost</c> 와 맞아야 한다.
    /// </summary>
    public string? TlsCertificatePath { get; set; }

    /// <summary>인증서 암호 (비밀 저장소에서).</summary>
    public string? TlsCertificatePassword { get; set; }

    /// <summary>WebSocket 경로 (브라우저 · Unity WebGL · Cocos 웹). 비우면 열지 않는다.</summary>
    public string WebSocketPath { get; set; } = "/world";

    /// <summary>받는 프레임 길이 상한 (메시지 ID + 본문). 넘으면 본문을 받기 전에 끊는다. 클라이언트 → 서버 메시지는 작으므로 기본 4KB.</summary>
    public int MaxInboundFrameLength { get; set; } = 4096;

    /// <summary>세션당 보내지 못하고 쌓인 바이트 상한. 넘으면 느린 클라이언트로 보고 끊는다.</summary>
    public int MaxPendingOutboundBytes { get; set; } = 256 * 1024;

    /// <summary>UDP 이동 채널 (<c>Neo:World:Udp</c>, 기본 꺼짐).</summary>
    public Neo.World.Udp.WorldUdpOptions Udp { get; set; } = new();

    /// <summary>패킷 속도 제한 (세션당 토큰 버킷).</summary>
    public WorldRateLimitOptions RateLimit { get; set; } = new();

    /// <summary>틱 워커 스레드 수 (0 = 코어 수). 워커 하나가 존 여러 개를 돌린다 (§8.1).</summary>
    public int Workers { get; set; }

    /// <summary>맵 정의 (<c>Neo:World:Zones:0:MapId</c> …). 채널 · 인스턴스는 같은 정의로 만든다.</summary>
    public List<ZoneDefinition> Zones { get; set; } = [];

    /// <summary>이 서버가 띄울 맵 (비우면 <see cref="Zones"/> 전부). 심리스 대륙을 여러 서버로 나눌 때도 정의는 이웃 맵까지 모두 갖는다.</summary>
    public List<ushort> Maps { get; set; } = [];

    /// <summary>심리스 대륙 — 맵을 이어 붙여 경계를 걸어서 넘는다 (§13).</summary>
    public List<WorldContinentDefinition> Continents { get; set; } = [];

    /// <summary>이 서버가 이 맵을 띄우는가.</summary>
    internal bool Hosts(ushort mapId) => (Maps.Count == 0 || Maps.Contains(mapId)) && Zones.Exists(z => z.MapId == mapId);

    /// <summary>대륙 안의 자리 (대륙에 없는 맵이면 null).</summary>
    internal ContinentPlace? PlaceOf(ushort mapId) => Continents.Count == 0 ? null : ContinentPlace.Build(this).GetValueOrDefault(mapId);

    /// <summary>AOI 전송 (송신 예산 · 거리별 주기).</summary>
    public WorldAoiOptions Aoi { get; set; } = new();

    /// <summary>존 입력 큐 크기. 가득 차면 입력을 버린다 (존 틱이 밀릴 때 I/O 를 막지 않으려고).</summary>
    public int ZoneInputCapacity { get; set; } = 8192;

    /// <summary>
    /// <b>개발 · 테스트 전용</b>: <c>Enter.ticket = "dev:{맵}:{채널}"</c> 로 티켓 검증 없이 입장한다 (봇 · 테스트).
    /// Production 환경에서 켜면 시작하지 않는다. 운영 입장은 게이트웨이 티켓 (<c>AddEntry</c>).
    /// </summary>
    public bool AllowDevTickets { get; set; }

    /// <summary>입장 · 디렉터리 · 세션 잠금 · 재접속 유예 (M3, <c>Neo:World:Entry</c>).</summary>
    public WorldEntryOptions Entry { get; set; } = new();

    /// <summary>캐릭터 · 지연 저장 · 골드 반영 (M4, <c>Neo:World:Persistence</c>).</summary>
    public WorldPersistenceOptions Persistence { get; set; } = new();

    /// <summary>채팅 길이 · 속도 제한 · 귓속말 대기 (<c>Neo:World:Chat</c>).</summary>
    public WorldChatOptions Chat { get; set; } = new();

    /// <summary>전투 · 스킬 · 몬스터 (M6, <c>Neo:World:Combat</c>).</summary>
    public WorldCombatOptions Combat { get; set; } = new();

    /// <summary>파티 (M7, <c>Neo:World:Party</c>).</summary>
    public Neo.World.Party.WorldPartyOptions Party { get; set; } = new();

    /// <summary>인스턴스 존 (M7 던전, <c>Neo:World:Instances</c>).</summary>
    public Neo.World.Entry.WorldInstanceOptions Instances { get; set; } = new();

    /// <summary>플레이어 간 거래 (M8).</summary>
    public Neo.World.Trade.WorldTradeOptions Trade { get; set; } = new();

    /// <summary>퀘스트 (M8, <c>Neo:World:Quests</c>) — NPC · 퀘스트 정의.</summary>
    public Neo.World.Quest.WorldQuestOptions Quests { get; set; } = new();

    /// <summary>길드 (M9, <c>Neo:World:Guild</c>) — 만들기 비용 · 정원 · 등급별 권한.</summary>
    public Neo.World.Guild.WorldGuildOptions Guild { get; set; } = new();

    /// <summary>계정 창고 (M9, <c>Neo:World:Storage</c>) — 창고 NPC · 칸.</summary>
    public Neo.World.Storage.WorldStorageOptions Storage { get; set; } = new();

    /// <summary>우편 (M10, <c>Neo:World:Mail</c>) — 우편함 · 우편값 · 수명.</summary>
    public Neo.World.Mail.WorldMailOptions Mail { get; set; } = new();

    /// <summary>경매장 (M10, <c>Neo:World:Auction</c>) — 경매인 · 기간 · 수수료.</summary>
    public Neo.World.Auction.WorldAuctionOptions Auction { get; set; } = new();

    /// <summary>클라이언트가 원시 TCP 에 TLS 로 붙는다 (<c>Entry:PublicTcpTls</c>, 없으면 인증서가 있는지로).</summary>
    internal bool TcpUsesTls => Entry.PublicTcpTls ?? !string.IsNullOrEmpty(TlsCertificatePath);

    internal void Validate()
    {
        if (MaxInboundFrameLength is < 2 or > WorldFrame.MaxLength)
        {
            throw new InvalidOperationException($"Neo:World:MaxInboundFrameLength 는 2~{WorldFrame.MaxLength} 이어야 합니다.");
        }

        if (MaxPendingOutboundBytes < WorldFrame.HeaderSize + WorldFrame.MaxBodySize)
        {
            throw new InvalidOperationException($"Neo:World:MaxPendingOutboundBytes 는 최대 프레임({WorldFrame.HeaderSize + WorldFrame.MaxBodySize}) 이상이어야 합니다.");
        }

        if (Chat.MaxLength < 1 || Chat.Burst < 1 || Chat.MessagesPerSecond <= 0)
        {
            throw new InvalidOperationException("Neo:World:Chat 의 MaxLength · Burst 는 1 이상, MessagesPerSecond 는 0 보다 커야 합니다.");
        }

        Udp.Validate();
        Combat.Validate();
        Party.Validate();
        Instances.Validate();
        Trade.Validate();
        Quests.Validate(Combat);
        Guild.Validate();
        Storage.Validate();
        Mail.Validate();
        Auction.Validate();
        foreach (var zone in Zones)
        {
            foreach (var spawn in zone.Monsters)
            {
                if (!Combat.Monsters.Exists(m => m.Id == spawn.Type) || spawn.Count < 0 || spawn.Radius < 0)
                {
                    throw new InvalidOperationException($"존 {zone.MapId}: Monsters 의 Type {spawn.Type} 이 Neo:World:Combat:Monsters 에 없거나 Count · Radius 가 음수입니다.");
                }
            }
        }

        ContinentPlace.Build(this);
        if (Maps.Find(m => !Zones.Exists(z => z.MapId == m)) is var unknown and not 0)
        {
            throw new InvalidOperationException($"Neo:World:Maps 의 맵 {unknown} 이 Neo:World:Zones 에 없습니다.");
        }

        if (TcpPort is < 0 or > 65535)
        {
            throw new InvalidOperationException("Neo:World:TcpPort 는 0~65535 이어야 합니다.");
        }
    }
}

/// <summary>
/// 패킷 속도 제한. 메시지 수 · 바이트 두 버킷 중 하나라도 비면 그 메시지를 버리고 위반 점수를 1 올린다.
/// 점수는 초당 1씩 줄고, <see cref="MaxViolations"/> 를 넘으면 끊는다 ("넘으면 버리고, 계속 넘으면 끊는다").
/// </summary>
public sealed class WorldRateLimitOptions
{
    /// <summary>끄기 (부하 테스트 · 내부 도구).</summary>
    public bool Enabled { get; set; } = true;

    public double MessagesPerSecond { get; set; } = 60;

    public double MessageBurst { get; set; } = 120;

    public double BytesPerSecond { get; set; } = 32 * 1024;

    public double ByteBurst { get; set; } = 64 * 1024;

    public double MaxViolations { get; set; } = 20;
}
