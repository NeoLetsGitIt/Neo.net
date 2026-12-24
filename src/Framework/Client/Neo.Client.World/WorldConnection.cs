using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>연결 설정.</summary>
public sealed class WorldConnectionOptions
{
    /// <summary>입장 때 서버에 알리는 클라이언트 버전.</summary>
    public string ClientVersion { get; set; } = "neo-client-world";

    /// <summary>서버가 WebSocket 주소를 주면 TCP 대신 WebSocket (방화벽 · 프록시 뒤). WebGL 은 <see cref="TransportFactory"/> 로 브리지를 준다.</summary>
    public bool PreferWebSocket { get; set; }

    /// <summary>전송을 직접 만든다 (Unity WebGL 브리지 · 테스트). 없으면 TCP, 또는 <see cref="PreferWebSocket"/> 이면 WebSocket.</summary>
    public Func<WorldEndpoint, IWorldTransport>? TransportFactory { get; set; }

    /// <summary>
    /// 암호화된 연결만 쓴다: 서버가 평문 TCP(또는 <c>ws://</c>)를 알려 주면 붙지 않고 <see cref="WorldErrorCodes.TlsFailed"/>. 출시 빌드에서 켜 두기를 권한다.
    /// 꺼 두어도 서버가 TLS 를 받으면 TLS 로 붙는다. <see cref="TransportFactory"/> 로 만든 전송은 확인하지 않는다.
    /// </summary>
    public bool RequireTls { get; set; }

    /// <summary>
    /// 받아들일 존 서버 인증서의 SHA-256 지문 (16진수, <c>:</c> · <c>-</c> 있어도 된다). 주면 <b>이 인증서만</b> 받고 이름 · 만료 · 발급자는 보지 않는다 —
    /// 자체 서명 인증서(개발 · 사설 망)에 쓴다. 인증서를 바꿀 때는 새 지문을 넣은 클라이언트를 먼저 배포한다. TCP 에만 쓴다. 비우면 운영체제의 신뢰 목록으로 확인한다.
    /// </summary>
    public IReadOnlyList<string>? TlsPinnedCertificates { get; set; }

    /// <summary>
    /// 서버가 UDP 이동 채널을 주면(<c>Neo:World:Udp</c>) 이동 입력 · 주변 상태를 UDP 로 주고받는다. UDP 가 막혀 있으면 저절로 TCP 로 간다.
    /// WebSocket · <see cref="SingleThreaded"/>(WebGL)에서는 쓰지 않는다.
    /// </summary>
    public bool EnableUdp { get; set; } = true;

    /// <summary>존 서버 연결 · 입장 응답을 기다리는 시간.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Ping 간격 (왕복 시간 · 연결 유지). 0 이면 보내지 않는다.</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 갑자기 끊겼을 때(네트워크 · 서버 종료) 다시 들어가기를 시도하는 시간. 서버의 재접속 유예(<c>Neo:World:Entry:ReconnectGrace</c>, 기본 20초) 안이면
    /// 같은 캐릭터 · 같은 존으로 돌아간다. 0 이면 다시 들어가지 않는다.
    /// </summary>
    public TimeSpan ReconnectWindow { get; set; } = TimeSpan.FromSeconds(25);

    /// <summary>재접속 시도 사이 간격 (마지막 값을 되풀이).</summary>
    public IReadOnlyList<TimeSpan> ReconnectDelays { get; set; } = new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) };

    /// <summary>
    /// 스레드 풀 · 타이머가 없는 플랫폼(Unity WebGL): 연결 작업을 <c>Task.Run</c> · 비동기 이어짐 없이 같은(메인) 스레드에서 이어 가고,
    /// 기다림(Ping 간격 · 재접속 간격 · 연결 시간 초과)은 <see cref="Delay"/> 로 잰다. Unity 패키지의 <c>NeoWorldUnity.Options()</c> 가 켠다.
    /// </summary>
    public bool SingleThreaded { get; set; }

    /// <summary>기다리기 (없으면 <c>Task.Delay</c>). 타이머가 없는 플랫폼은 프레임으로 재는 구현을 준다 — 취소되면 <see cref="OperationCanceledException"/>.</summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; set; }
}

/// <summary>연결 상태.</summary>
public enum WorldConnectionState
{
    Connecting,
    Entered,
    Transferring,
    Reconnecting,
    Closed,
}

/// <summary>연결이 끝난 까닭.</summary>
public sealed class WorldDisconnectInfo
{
    public WorldDisconnectInfo(byte reason, string? kickReason, bool willReconnect, string? error)
    {
        Reason = reason;
        KickReason = kickReason;
        WillReconnect = willReconnect;
        Error = error;
    }

    /// <summary>서버의 Disconnect 사유 (<see cref="WorldDisconnectReasons"/>) — 서버가 말없이 끊었으면 <see cref="WorldDisconnectReasons.ClientClosed"/>.</summary>
    public byte Reason { get; }

    /// <summary>Kicked 를 먼저 받았으면 그 사유 ("duplicate", "sanctioned" …).</summary>
    public string? KickReason { get; }

    /// <summary>SDK 가 다시 들어가려 하는지.</summary>
    public bool WillReconnect { get; }

    public string? Error { get; }

    public override string ToString() => $"reason {Reason}{(KickReason is null ? "" : " kicked " + KickReason)}{(Error is null ? "" : " " + Error)}";
}

/// <summary>서버의 Disconnect 사유 (서버 WorldDisconnectReason 과 같은 값).</summary>
public static class WorldDisconnectReasons
{
    public const byte ClientClosed = 0;
    public const byte ProtocolError = 1;
    public const byte FrameTooLarge = 2;
    public const byte RateLimited = 3;
    public const byte SlowConsumer = 4;
    public const byte ServerShutdown = 5;
    public const byte Kicked = 6;
    public const byte Duplicate = 7;
    public const byte Sanctioned = 8;
    public const byte ServerError = 9;
    public const byte Transferred = 10;

    /// <summary>다시 들어가도 소용없는 사유 (다른 곳에서 들어옴 · 제재 · 게임이 내보냄 · 프로토콜).</summary>
    public static bool IsFinal(byte reason) => reason is Duplicate or Sanctioned or Kicked or ProtocolError or FrameTooLarge;
}

/// <summary>EnterResult 코드 (서버 EnterResultCodes 와 같은 값).</summary>
public static class WorldEnterCodes
{
    public const byte Ok = 0;
    public const byte InvalidTicket = 1;
    public const byte SchemaMismatch = 2;
    public const byte ZoneFull = 3;
    public const byte UnknownZone = 4;
    public const byte AlreadyInZone = 5;
    public const byte WrongServer = 6;
    public const byte Busy = 7;
    public const byte CharacterUnavailable = 8;
}

/// <summary>
/// 존 서버 연결 하나 (캐릭터 하나): 받은 메시지를 메인 스레드(<see cref="NeoClient.Dispatcher"/>)로 넘겨 <see cref="Entities"/> · <see cref="Movement"/> 를 채우고
/// <see cref="On{T}"/> 처리기를 부른다. 존 이동(Transfer)은 새 서버로 다시 붙고, 갑자기 끊기면 게이트웨이에서 새 티켓을 받아 다시 들어간다(재접속 유예).
/// 다른 곳에서 같은 계정이 들어오거나(duplicate) 제재 · kick 이면 끝난다 — <see cref="Disconnected"/>.
/// </summary>
public sealed class WorldConnection : IAsyncDisposable
{
    private const int ReceiveBufferSize = 128 * 1024;

    private readonly NeoWorld _world;
    private readonly WorldConnectionOptions _options;
    private readonly IMainThreadDispatcher _dispatcher;
    private readonly Dictionary<ushort, Func<IWorldMessage>> _factories = new();
    private readonly Dictionary<ushort, List<Action<IWorldMessage>>> _handlers = new();
    private readonly object _handlerGate = new();
    private readonly ConcurrentQueue<byte[]> _sendQueue = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TaskCompletionSource<bool> _closed;

    private IWorldTransport? _transport;
    private volatile WorldUdpLink? _udp;
    private string _host = "";
    private uint _reliableTick;    // TCP 로 받아 적용한 마지막 AoiUpdate 의 틱 (메인 스레드에서 쓴다)
    private long _udpSentBefore;   // 닫은 UDP 채널들의 합
    private long _udpReceivedBefore;
    private TaskCompletionSource<EnterResult?>? _enter;
    private EnterResult? _enterOk; // 입장 허락을 받고 ZoneInfo 를 기다리는 중
    private int _enterApplying;    // ZoneInfo 를 받았다 — 메인 스레드에서 적용한 뒤 입장을 끝낸다 (그 사이 끊겨도 입장은 성공)
    private Task? _reader;
    private Task? _runner;
    private Transfer? _pendingTransfer;
    private readonly object _standbyGate = new();
    private volatile Standby? _standby;   // 다른 서버의 이웃 존에 미리 붙은 연결 (심리스 경계)
    private Standby? _promoted;           // 본 연결이 된 것 — RunAsync 가 받기 작업을 이어받는다
    private bool _crossing;               // 넘어온 연결의 EnterResult 를 받았다 — 바로 뒤의 ZoneInfo 도 이어서 적용한다 (받기 스레드)
    private IWorldTransport? _retired;    // 넘어가기 전의 연결 — 늦게 처리되는 메시지를 버린다 (메인 스레드)
    private Disconnect? _lastDisconnect;
    private string? _lastKick;
    private int _sending;
    private EntityState _spawn;
    private double _rttMs = -1;
    private long _bytesSent;
    private long _bytesReceived;
    private long _messagesReceived;
    private ushort _skillSeq;
    private volatile WorldConnectionState _state = WorldConnectionState.Connecting;

    internal WorldConnection(NeoWorld world, string characterId)
    {
        _world = world;
        _options = world.Options;
        _closed = new TaskCompletionSource<bool>(ContinuationOptions);
        _dispatcher = world.Client.Dispatcher;
        CharacterId = characterId;
        Register<Pong>();
        Register<Disconnect>();
        Register<Kicked>();
        Register<EnterResult>();
        Register<ZoneInfo>();
        Register<UdpOffer>();
        Register<Transfer>();
        Register<ZoneCrossed>();
        Register<BorderPrepare>();
        Register<BorderCancel>();
        Register<MoveAck>();
        Register<EntitySnapshot>();
        Register<AoiUpdate>();
        Register<EntityInfos>();
        Register<ChatMessage>();
        Register<ChatResult>();
        Register<GoldPickup>();
        Register<TargetInfo>();
        Register<SkillResult>();
        Register<CombatEvent>();
        Register<Vitals>();
        Register<Died>();
        Register<Respawned>();
        Register<Progress>();
        Register<LootReceived>();
        Register<Inventory>();
        Register<EquipResult>();
        Register<Stats>();
        Register<PartyInvited>();
        Register<PartyResult>();
        Register<PartyState>();
        Register<PartyVitals>();
        Register<TradeRequested>();
        Register<TradeState>();
        Register<TradeResult>();
        Register<TradeClosed>();
        Register<QuestCatalog>();
        Register<QuestLog>();
        Register<QuestDialog>();
        Register<QuestUpdated>();
        Register<QuestResult>();
        Register<QuestCompleted>();
        Register<GuildInvited>();
        Register<GuildState>();
        Register<GuildPresence>();
        Register<GuildBank>();
        Register<GuildResult>();
        Register<StorageCatalog>();
        Register<StorageContents>();
        Register<StorageResult>();
        Register<MailCatalog>();
        Register<MailList>();
        Register<MailContent>();
        Register<MailArrived>();
        Register<MailResult>();
        Register<AuctionCatalog>();
        Register<AuctionPage>();
        Register<AuctionResult>();
    }

    public string CharacterId { get; }

    public WorldConnectionState State => _state;

    /// <summary>내 엔터티 ID (존이 바뀌면 바뀐다).</summary>
    public uint EntityId { get; private set; }

    /// <summary>
    /// 지금 존 (입장 · 존 이동 뒤의 ZoneInfo). <see cref="NeoWorld.EnterAsync"/> 가 성공하면 null 이 아니다 —
    /// 입장은 EnterResult 와 바로 뒤의 ZoneInfo 를 메인 스레드에서 적용한 뒤에 끝난다 (존 이동 · 재접속도 같다).
    /// </summary>
    public ZoneInfo? Zone { get; private set; }

    /// <summary>보이는 엔터티 (메인 스레드에서 채운다).</summary>
    public WorldEntities Entities { get; } = new();

    /// <summary>내 캐릭터 이동 예측 · 보정.</summary>
    public MovementPredictor Movement { get; } = new();

    /// <summary>내 캐릭터의 전투 · 성장 · 가방 (HP · 타깃 · 쿨다운 · 레벨 · 능력치 · 아이템 · 장비, 메인 스레드).</summary>
    public WorldCombat Combat { get; } = new();

    /// <summary>내 파티 (파티원 · 파티장 · 분배 규칙 · 파티원 위치/HP · 받은 초대, 메인 스레드).</summary>
    public WorldParty Party { get; } = new();

    /// <summary>내 거래 (받은 신청 · 열린 창, 메인 스레드). 같은 존의 캐릭터와만.</summary>
    public WorldTrade Trade { get; } = new();

    /// <summary>내 퀘스트 (정의 · NPC · 진행 중 · 끝낸 것 · 대화, 메인 스레드).</summary>
    public WorldQuests Quests { get; } = new();

    /// <summary>내 길드 (길드원 · 등급 · 접속 상태 · 금고 · 받은 초대, 메인 스레드). 서버 여러 대에 걸친다.</summary>
    public WorldGuild Guild { get; } = new();

    /// <summary>계정 창고 (창고 NPC · 열어 둔 창고의 내용, 메인 스레드). 같은 계정의 캐릭터가 함께 쓴다.</summary>
    public WorldStorage Storage { get; } = new();

    /// <summary>내 우편 (읽지 않은 수 · 목록 · 첨부, 메인 스레드). 어느 존 서버에 있든 새 우편을 알린다.</summary>
    public WorldMailbox Mail { get; } = new();

    /// <summary>경매장 (기간 · 수수료 · 찾은 쪽, 메인 스레드). 모든 존 서버가 같은 경매장을 본다.</summary>
    public WorldAuction Auction { get; } = new();

    /// <summary>왕복 시간 (부드럽게 한 값, ms). 아직 모르면 -1.</summary>
    public double RoundTripMilliseconds => Volatile.Read(ref _rttMs);

    public long BytesSent => Interlocked.Read(ref _bytesSent) + (_udp?.BytesSent ?? 0);

    /// <summary>지금 이동 입력이 UDP 로 가고 있다 (서버의 확인이 계속 온다).</summary>
    public bool IsUdpActive => _udp?.IsActive ?? false;

    /// <summary>보낸 UDP 데이터그램 수.</summary>
    public long UdpDatagramsSent => _udpSentBefore + (_udp?.Sent ?? 0);

    /// <summary>받아들인 UDP 데이터그램 수.</summary>
    public long UdpDatagramsReceived => _udpReceivedBefore + (_udp?.Received ?? 0);

    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    public long MessagesReceived => Interlocked.Read(ref _messagesReceived);

    /// <summary>존 서버를 옮긴 횟수 (Transfer).</summary>
    public int Transfers { get; private set; }

    /// <summary>걸어서 이웃 존으로 넘어간 횟수 (심리스 대륙 — 같은 서버 · 다른 서버).</summary>
    public int Crossings { get; private set; }

    /// <summary>끊긴 뒤 다시 들어간 횟수.</summary>
    public int Reconnects { get; private set; }

    /// <summary>들어갔다 (처음 · 존 이동 · 재접속 — 메인 스레드).</summary>
    public event Action<EnterResult>? Entered;

    /// <summary>존 정보 (입장 · 존 이동 — 메인 스레드). <see cref="Entities"/> 는 이미 비웠다.</summary>
    public event Action<ZoneInfo>? ZoneChanged;

    /// <summary>
    /// 걸어서 이웃 존으로 넘어갔다 (메인 스레드): <see cref="Zone"/> 만 바뀌고 엔터티 · 내 위치 · 전투 상태는 그대로 이어진다 — 로딩 화면을 띄우지 않는다.
    /// <see cref="Entered"/> · <see cref="ZoneChanged"/> 는 부르지 않는다.
    /// </summary>
    public event Action<ZoneInfo>? ZoneCrossed;

    /// <summary>다른 존 서버로 옮긴다 (메인 스레드).</summary>
    public event Action<Transfer>? Transferring;

    /// <summary>끊겨서 다시 들어가는 중 (메인 스레드).</summary>
    public event Action? Reconnecting;

    /// <summary>서버가 내보냈다: 사유 ("duplicate" · "sanctioned" …, 메인 스레드). 곧 <see cref="Disconnected"/>.</summary>
    public event Action<string>? Kicked;

    /// <summary>연결이 끝났다 — 다시 들어가지 않는다 (메인 스레드).</summary>
    public event Action<WorldDisconnectInfo>? Disconnected;

    /// <summary>골드를 주웠다 (메인 스레드). 지갑(원장)에는 서버가 묶어서 반영한 뒤에 보인다.</summary>
    public event Action<GoldPickup>? GoldPicked;

    /// <summary>채팅을 받았다 (내가 보낸 것도 서버를 거쳐 돌아온다, 메인 스레드). 채널은 <see cref="WorldChatChannels"/>.</summary>
    public event Action<ChatMessage>? ChatReceived;

    /// <summary>보낸 채팅을 서버가 거절했다 (메인 스레드). 사유는 <see cref="WorldChatResultCodes"/>.</summary>
    public event Action<ChatResult>? ChatRejected;

    /// <summary>닫히면 끝나는 작업.</summary>
    public Task Completion => _closed.Task;

    // ── 받기 ────────────────────────────────────────────

    /// <summary>메시지 처리기 (메인 스레드). 생성된 메시지 타입이면 무엇이든 — 돌려준 것을 Dispose 하면 뗀다.</summary>
    public IDisposable On<T>(Action<T> handler) where T : class, IWorldMessage, new()
    {
        var id = Register<T>();
        Action<IWorldMessage> wrapped = m => handler((T)m);
        lock (_handlerGate)
        {
            if (!_handlers.TryGetValue(id, out var list))
            {
                _handlers[id] = list = new List<Action<IWorldMessage>>();
            }

            list.Add(wrapped);
        }

        return new Subscription(() =>
        {
            lock (_handlerGate)
            {
                _handlers[id].Remove(wrapped);
            }
        });
    }

    private ushort Register<T>() where T : class, IWorldMessage, new()
    {
        var id = new T().MessageId;
        lock (_handlerGate)
        {
            _factories[id] = () => new T();
        }

        return id;
    }

    // ── 보내기 ──────────────────────────────────────────

    /// <summary>메시지 하나를 보낸다 (어느 스레드에서나 — 순서는 지킨다). 연결이 없으면(이동 · 재접속 중) false.</summary>
    public bool Send<T>(T message) where T : IWorldMessage
    {
        if (_state != WorldConnectionState.Entered || _transport is null)
        {
            return false;
        }

        var frame = new byte[WorldFrame.HeaderSize + message.GetSize()];
        WorldFrame.Write(frame, message);
        Enqueue(frame);
        return true;
    }

    /// <summary>
    /// 내 캐릭터를 (x, z) 로 — 예측에 바로 반영하고 MoveInput 을 보낸다. 서버가 MoveAck 로 확인 · 보정한다 (<see cref="Movement"/>).
    /// 보통 틱마다(20Hz) 한 번. 돌려주는 값은 순번.
    /// </summary>
    public ushort Move(float x, float z, byte yaw = 0, byte flags = 0)
    {
        x = Math.Max(0, Math.Min(Entities.Width - 0.01f, x));
        z = Math.Max(0, Math.Min(Entities.Height - 0.01f, z));
        var seq = Movement.Predict(x, z);
        var input = new MoveInput { Seq = seq, X = Q16.Encode(x, 0, Entities.Width), Z = Q16.Encode(z, 0, Entities.Height), Yaw = yaw, Flags = flags };
        if (_state != WorldConnectionState.Entered || _udp is not { } udp || !udp.TrySendMove(input))
        {
            Send(input);
        }

        return seq;
    }

    /// <summary>채팅을 보낸다. 서버가 받아들이면 <see cref="ChatReceived"/> 로, 거절하면 <see cref="ChatRejected"/> 로 돌아온다.</summary>
    public bool Chat(byte channel, string text, string target = "") => Send(new ChatSend { Channel = channel, Target = target, Text = text });

    /// <summary>타깃을 고른다 (0 = 풀기). 서버가 확인하면 <see cref="WorldCombat.TargetChanged"/>.</summary>
    public bool SelectTarget(uint entityId) => Send(new TargetSelect { TargetId = entityId });

    /// <summary>
    /// 스킬을 쓴다 (targetId 0 = 지금 타깃). 결과는 <see cref="WorldCombat.SkillResult"/> (같은 순번), 피해는 <see cref="WorldCombat.CombatEvent"/>.
    /// 돌려주는 값은 순번 — 연결이 없으면 0.
    /// </summary>
    public ushort UseSkill(ushort skillId, uint targetId = 0)
    {
        var seq = unchecked(++_skillSeq);
        if (seq == 0)
        {
            seq = ++_skillSeq;
        }

        return Send(new UseSkill { Seq = seq, SkillId = skillId, TargetId = targetId }) ? seq : (ushort)0;
    }

    /// <summary>죽은 뒤 부활한다 (<see cref="WorldCombat.RespawnIn"/> 이 0 이 된 뒤).</summary>
    public bool Respawn() => Send(new Respawn { Point = 0 });

    /// <summary>가방의 아이템을 낀다. 결과는 <see cref="WorldCombat.EquipResult"/>.</summary>
    public bool Equip(ushort itemId) => Send(new Equip { ItemId = itemId });

    /// <summary>장비 칸(<see cref="WorldEquipSlots"/>)을 비운다.</summary>
    public bool Unequip(byte slot) => Send(new Unequip { Slot = slot });

    /// <summary>주변(시야 반경 안)에 말한다.</summary>
    public bool Say(string text) => Chat(WorldChatChannels.Say, text);

    /// <summary>지금 존 전체에 말한다.</summary>
    public bool SayToZone(string text) => Chat(WorldChatChannels.Zone, text);

    /// <summary>캐릭터 이름으로 귓속말 (다른 존 서버에 있어도).</summary>
    public bool Whisper(string characterName, string text) => Chat(WorldChatChannels.Whisper, text, characterName);

    /// <summary>파티원 모두에게 말한다 (다른 서버의 파티원도). 파티가 없으면 <see cref="ChatRejected"/> 로 NoParty.</summary>
    public bool SayToParty(string text) => Chat(WorldChatChannels.Party, text);

    /// <summary>캐릭터 이름으로 파티에 초대한다 (파티가 있으면 파티장만). 결과는 <see cref="WorldParty.Result"/> (Invite).</summary>
    public bool InviteToParty(string characterName) => Send(new PartyInvite { Target = characterName });

    /// <summary>받은 초대(<see cref="WorldParty.Invites"/> 의 <c>FromId</c>)에 답한다. 수락하면 <see cref="WorldParty.Changed"/>.</summary>
    public bool RespondPartyInvite(string fromId, bool accept)
    {
        Party.Forget(fromId);
        return Send(new PartyRespond { From = fromId, Accept = accept });
    }

    /// <summary>파티를 떠난다 (파티장이면 다음 사람이 파티장, 둘만 남았으면 해산).</summary>
    public bool LeaveParty() => Send(new PartyLeave());

    /// <summary>파티원을 내보낸다 (파티장만).</summary>
    public bool KickFromParty(string characterId) => Send(new PartyKick { MemberId = characterId });

    /// <summary>파티장을 넘긴다 (파티장만).</summary>
    public bool PromoteToLeader(string characterId) => Send(new PartyPromote { MemberId = characterId });

    /// <summary>분배 규칙(<see cref="WorldPartyLootRules"/>)을 바꾼다 (파티장만).</summary>
    public bool SetPartyLootRule(byte rule) => Send(new PartySetLoot { Rule = rule });

    /// <summary>캐릭터 이름으로 거래를 신청한다 (같은 존 · 가까이). 결과는 <see cref="WorldTrade.Result"/> (Request), 상대가 받으면 <see cref="WorldTrade.Changed"/>.</summary>
    public bool RequestTrade(string characterName) => Send(new TradeRequest { Target = characterName });

    /// <summary>받은 신청(<see cref="WorldTrade.Requests"/> 의 <c>TradeId</c>)에 답한다. 수락하면 창이 열린다.</summary>
    public bool RespondTrade(string tradeId, bool accept)
    {
        Trade.Forget(tradeId);
        return Send(new TradeRespond { TradeId = tradeId, Accept = accept });
    }

    /// <summary>내 제안 전체를 바꾼다 (골드 · 아이템 ID → 수). 상대의 잠금 · 양쪽 확정이 풀린다. 잠근 뒤에는 Locked.</summary>
    public bool OfferTrade(uint gold, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var offer = new TradeOffer { Gold = gold };
        if (items is not null)
        {
            foreach (var item in items)
            {
                offer.Items.Add(new ItemStack { ItemId = item.Key, Count = item.Value });
            }
        }

        return Send(offer);
    }

    /// <summary>내 제안을 잠근다 — 둘 다 잠그면 확정할 수 있다.</summary>
    public bool LockTrade() => Send(new TradeLock());

    /// <summary>확정한다 — 둘 다 확정하면 서버가 원장 작업 하나로 주고받는다 (<see cref="WorldTrade.Closed"/> Completed).</summary>
    public bool ConfirmTrade() => Send(new TradeConfirm());

    /// <summary>신청 · 창을 닫는다 (주고받는 중이면 Settling).</summary>
    public bool CancelTrade() => Send(new TradeCancel());

    /// <summary>퀘스트 NPC 에게 말한다 (같은 맵 · 가까이): 대화 목표가 오르고 <see cref="WorldQuests.DialogOpened"/>(받을 수 있는 것 · 반납할 수 있는 것).</summary>
    public bool TalkToNpc(ushort npcId) => Send(new QuestTalk { NpcId = npcId });

    /// <summary>퀘스트를 받는다 (주는 NPC 근처). 결과는 <see cref="WorldQuests.Result"/> (Accept).</summary>
    public bool AcceptQuest(ushort questId) => Send(new QuestAccept { QuestId = questId });

    /// <summary>진행 중인 퀘스트를 버린다 (진행이 사라진다).</summary>
    public bool AbandonQuest(ushort questId) => Send(new QuestAbandon { QuestId = questId });

    /// <summary>반납한다 (반납 NPC 근처, 목표를 다 채웠을 때) — 모은 아이템을 내고 보상을 받는다 (<see cref="WorldQuests.QuestCompleted"/>).</summary>
    public bool TurnInQuest(ushort questId) => Send(new QuestTurnIn { QuestId = questId });

    /// <summary>길드원 모두에게 말한다 (다른 서버의 길드원도). 길드가 없으면 <see cref="ChatRejected"/> 로 NoGuild.</summary>
    public bool SayToGuild(string text) => Chat(WorldChatChannels.Guild, text);

    /// <summary>길드를 만든다 (이름은 월드에서 고유, 서버 설정의 비용을 원장에서 낸다). 결과는 <see cref="WorldGuild.Result"/> (Create), 성공하면 <see cref="WorldGuild.Changed"/>.</summary>
    public bool CreateGuild(string name) => Send(new GuildCreate { Name = name });

    /// <summary>캐릭터 이름으로 길드에 초대한다 (간부 이상, 다른 서버의 캐릭터도). 결과는 <see cref="WorldGuild.Result"/> (Invite).</summary>
    public bool InviteToGuild(string characterName) => Send(new GuildInvite { Target = characterName });

    /// <summary>받은 초대(<see cref="WorldGuild.Invites"/> 의 <c>GuildId</c>)에 답한다.</summary>
    public bool RespondGuildInvite(string guildId, bool accept)
    {
        Guild.Forget(guildId);
        return Send(new GuildRespond { GuildId = guildId, Accept = accept });
    }

    /// <summary>길드를 떠난다 (길드장은 다른 길드원이 있으면 먼저 넘긴다).</summary>
    public bool LeaveGuild() => Send(new GuildLeave());

    /// <summary>길드원을 내보낸다 (자기보다 낮은 등급만).</summary>
    public bool KickFromGuild(string characterId) => Send(new GuildKick { MemberId = characterId });

    /// <summary>등급을 바꾼다 (길드장만 — <see cref="WorldGuildRanks.Officer"/> · <see cref="WorldGuildRanks.Member"/>).</summary>
    public bool SetGuildRank(string characterId, byte rank) => Send(new GuildSetRank { MemberId = characterId, Rank = rank });

    /// <summary>길드장을 넘긴다 (길드장만 — 나는 간부가 된다).</summary>
    public bool TransferGuild(string characterId) => Send(new GuildTransfer { MemberId = characterId });

    /// <summary>길드를 해산한다 (길드장만, 금고가 비어 있어야 한다).</summary>
    public bool DisbandGuild() => Send(new GuildDisband());

    /// <summary>길드 금고에 골드를 넣는다 (길드원 누구나). 모든 길드원에게 <see cref="WorldGuild.BankChanged"/>.</summary>
    public bool DepositToGuild(uint gold) => Send(new GuildDeposit { Gold = gold });

    /// <summary>길드 금고에서 골드를 꺼낸다 (간부 이상).</summary>
    public bool WithdrawFromGuild(uint gold) => Send(new GuildWithdraw { Gold = gold });

    /// <summary>창고 NPC 근처에서 계정 창고를 연다 → <see cref="WorldStorage.Changed"/>.</summary>
    public bool OpenStorage(ushort npcId) => Send(new StorageOpen { NpcId = npcId });

    /// <summary>가방에서 계정 창고로 넣는다 (골드 · 아이템 여럿을 한 번에 — 모두 되거나 하나도 안 된다). 캐릭터 귀속 아이템은 안 된다.</summary>
    public bool DepositToStorage(uint gold, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var deposit = new StorageDeposit { Gold = gold };
        AddStacks(deposit.Items, items);
        return Send(deposit);
    }

    /// <summary>계정 창고에서 가방으로 꺼낸다.</summary>
    public bool WithdrawFromStorage(uint gold, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var withdraw = new StorageWithdraw { Gold = gold };
        AddStacks(withdraw.Items, items);
        return Send(withdraw);
    }

    /// <summary>받은 우편 목록을 달라 → <see cref="WorldMailbox.Changed"/>.</summary>
    public bool RequestMail() => Send(new MailListRequest());

    /// <summary>우편을 읽는다 (읽음 표시) → <see cref="WorldMailbox.Opened"/>.</summary>
    public bool OpenMail(string mailId) => Send(new MailOpen { MailId = mailId });

    /// <summary>
    /// 캐릭터 이름으로 우편을 보낸다 (접속하지 않은 캐릭터도). 첨부 · 우편값은 바로 빠진다 — 모두 되거나 하나도 안 된다.
    /// 거래할 수 없는 아이템은 안 되고, 계정 귀속은 같은 계정의 캐릭터에게만. 결과는 <see cref="WorldMailbox.Result"/> (Send).
    /// </summary>
    public bool SendMail(string characterName, string subject, string body = "", uint gold = 0, IEnumerable<KeyValuePair<ushort, uint>>? items = null)
    {
        var send = new MailSend { To = characterName, Subject = subject, Body = body, Gold = gold };
        AddStacks(send.Items, items);
        return Send(send);
    }

    /// <summary>첨부를 모두 받는다 (가방 칸이 있어야). 결과는 <see cref="WorldMailbox.Result"/> (Claim).</summary>
    public bool ClaimMail(string mailId) => Send(new MailClaim { MailId = mailId });

    /// <summary>우편을 지운다 (받지 않은 첨부가 있으면 거절된다).</summary>
    public bool DeleteMail(string mailId) => Send(new MailDelete { MailId = mailId });

    /// <summary>경매를 찾는다 (아이템 하나 또는 이름의 일부, 비우면 모두) → <see cref="WorldAuction.Changed"/>.</summary>
    public bool SearchAuctions(byte scope = WorldAuctionScopes.All, string text = "", ushort itemId = 0, byte sort = WorldAuctionSorts.EndingSoon, ushort page = 0)
        => Send(new AuctionSearch { Scope = scope, Text = text, ItemId = itemId, Sort = sort, Page = page });

    /// <summary>
    /// 가방의 아이템을 경매에 올린다 (<paramref name="buyout"/> 0 = 즉시 구매 없음, <paramref name="duration"/> 은 <see cref="WorldAuction.Durations"/> 의 순번).
    /// 결과는 <see cref="WorldAuction.Result"/> (Create). 팔리면 대금이, 안 팔리면 물건이 우편으로 온다.
    /// </summary>
    public bool CreateAuction(ushort itemId, uint count, uint startPrice, uint buyout = 0, byte duration = 0)
        => Send(new AuctionCreate { ItemId = itemId, Count = count, StartPrice = startPrice, Buyout = buyout, Duration = duration });

    /// <summary>입찰한다 — 골드가 바로 맡겨지고, 밀려나면 우편으로 돌아온다. 낮으면 BidTooLow 와 최소 금액이 온다.</summary>
    public bool BidAuction(string auctionId, uint amount) => Send(new AuctionBid { AuctionId = auctionId, Amount = amount });

    /// <summary>즉시 구매한다 — 물건은 우편으로 온다.</summary>
    public bool BuyoutAuction(string auctionId) => Send(new AuctionBuyout { AuctionId = auctionId });

    /// <summary>내가 올린 경매를 거둔다 (입찰이 없을 때만) — 물건은 우편으로 온다.</summary>
    public bool CancelAuction(string auctionId) => Send(new AuctionCancel { AuctionId = auctionId });

    private static void AddStacks(List<ItemStack> stacks, IEnumerable<KeyValuePair<ushort, uint>>? items)
    {
        if (items is null)
        {
            return;
        }

        foreach (var item in items)
        {
            stacks.Add(new ItemStack { ItemId = item.Key, Count = item.Value });
        }
    }

    private void Enqueue(byte[] frame)
    {
        _sendQueue.Enqueue(frame);
        if (Interlocked.CompareExchange(ref _sending, 1, 0) == 0)
        {
            _ = DrainAsync();
        }
    }

    /// <summary>쌓인 프레임을 한 번에 묶어 보낸다 (작업 하나 — 순서 유지).</summary>
    private async Task DrainAsync()
    {
        var batch = new MemoryStream();
        while (true)
        {
            batch.SetLength(0);
            while (batch.Length < 16 * 1024 && _sendQueue.TryDequeue(out var frame))
            {
                batch.Write(frame, 0, frame.Length);
            }

            if (batch.Length > 0 && _transport is { } transport)
            {
                try
                {
                    await transport.SendAsync(new ReadOnlyMemory<byte>(batch.GetBuffer(), 0, (int)batch.Length), _closing.Token).ConfigureAwait(false);
                    Interlocked.Add(ref _bytesSent, batch.Length);
                }
                catch (Exception ex) when (IsConnectionError(ex))
                {
                    // 연결이 끊겼다 — 받기 쪽이 알아채고 처리한다
                    while (_sendQueue.TryDequeue(out _))
                    {
                    }
                }

                continue;
            }

            Volatile.Write(ref _sending, 0);
            if (_sendQueue.IsEmpty || Interlocked.CompareExchange(ref _sending, 1, 0) != 0)
            {
                return;
            }
        }
    }

    // ── 연결 · 입장 · 이동 · 재접속 ─────────────────────────

    internal async Task<ApiError?> StartAsync(WorldEntryGrantDto grant, CancellationToken cancellationToken)
    {
        var (result, error) = await OpenAsync(EndpointOf(grant), grant.Ticket, cancellationToken).ConfigureAwait(false);
        if (result is not { Ok: true })
        {
            _state = WorldConnectionState.Closed;
            _closed.TrySetResult(true);
            return error ?? Rejected(result);
        }

        // RunAsync 는 받기 작업이 끝나기를 기다리며 시작한다 — 스레드 풀이 없으면 그대로 부른다
        _runner = _options.SingleThreaded ? RunAsync() : Task.Run(RunAsync);
        if (_options.PingInterval > TimeSpan.Zero)
        {
            _ = PingLoopAsync();
        }

        return null;
    }

    private static ApiError Rejected(EnterResult? result) => new(WorldErrorCodes.EnterRejected,
        result is null ? "존 서버가 입장 전에 연결을 닫았습니다." : $"존 서버가 입장을 거절했습니다 (EnterResult {result.Code}).", 0);

    private WorldEndpoint EndpointOf(WorldEntryGrantDto grant) => new(grant.Host, grant.Port, grant.WsUrl, grant.Tls);

    /// <summary>존 서버에 붙어 Enter 를 보내고 EnterResult 를 기다린다. 받기 작업을 띄운다 (실패면 닫고 끝낸다).</summary>
    private async Task<(EnterResult? Result, ApiError? Error)> OpenAsync(WorldEndpoint endpoint, string ticket, CancellationToken cancellationToken)
    {
        DropStandby();
        if (CreateTransport(endpoint, out var address) is not { } transport)
        {
            return (null, new ApiError(WorldErrorCodes.TlsFailed, $"존 서버({address})가 암호화되지 않은 연결만 받습니다 (RequireTls).", 0));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
        CancelAfter(timeout, _options.ConnectTimeout);
        try
        {
            await transport.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConnectionError(ex) || ex is OperationCanceledException)
        {
            transport.Dispose();
            return (null, new ApiError(WorldErrorCodes.ConnectFailed, $"존 서버({address})에 붙지 못했습니다: {ex.Message}", 0));
        }
        catch (AuthenticationException ex)
        {
            transport.Dispose();
            return (null, new ApiError(WorldErrorCodes.TlsFailed, $"존 서버({address})의 TLS 인증서를 확인하지 못했습니다: {ex.Message}", 0));
        }

        var enter = new TaskCompletionSource<EnterResult?>(ContinuationOptions);
        _enterOk = null;
        Volatile.Write(ref _enterApplying, 0);
        _enter = enter;
        _lastDisconnect = null;
        _lastKick = null;
        _transport = transport;
        _host = HostOf(transport, endpoint);
        _reader = ReadLoopAsync(transport);
        Enqueue(EnterFrame(ticket));

        EnterResult? result;
        using (timeout.Token.Register(() => enter.TrySetResult(null)))
        {
            result = await enter.Task.ConfigureAwait(false);
        }

        if (result is { Ok: true })
        {
            _state = WorldConnectionState.Entered;
            return (result, null);
        }

        transport.Dispose();
        await _reader.ConfigureAwait(false);
        return (result, result is null && !_closing.IsCancellationRequested
            ? new ApiError(WorldErrorCodes.ConnectFailed, "존 서버가 입장 응답을 주지 않았습니다.", 0)
            : null);
    }

    /// <summary>UDP 도 TCP 가 붙은 그 주소로.</summary>
    private static string HostOf(IWorldTransport transport, WorldEndpoint endpoint) => (transport as TcpWorldTransport)?.RemoteAddress?.ToString() ?? endpoint.Host;

    private byte[] EnterFrame(string ticket)
    {
        var hello = new Enter { Ticket = ticket, SchemaHash = WorldProtocolInfo.SchemaHash, ClientVersion = _options.ClientVersion };
        var frame = new byte[WorldFrame.HeaderSize + hello.GetSize()];
        WorldFrame.Write(frame, hello);
        return frame;
    }

    /// <summary>엔드포인트에 맞는 전송. <see cref="WorldConnectionOptions.RequireTls"/> 인데 암호화되지 않으면 null.</summary>
    private IWorldTransport? CreateTransport(WorldEndpoint endpoint, out string address)
    {
        address = endpoint.ToString(); // 오류 문구에 쓸, 실제로 붙는 주소
        if (_options.TransportFactory?.Invoke(endpoint) is { } custom)
        {
            return custom;
        }

        var webSocket = _options.PreferWebSocket && endpoint.WebSocketUrl is not null;
        var encrypted = webSocket ? endpoint.WebSocketUrl!.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) : endpoint.Tls;
        address = webSocket ? endpoint.WebSocketUrl! : $"{endpoint.Host}:{endpoint.Port}";
        if (_options.RequireTls && !encrypted)
        {
            return null;
        }

        return webSocket ? new WebSocketWorldTransport() : new TcpWorldTransport(_options.TlsPinnedCertificates);
    }

    // ── 심리스 경계: 다른 서버의 이웃 존에 미리 붙기 ──

    /// <summary>미리 붙은 연결. 넘어가면 그 서버가 EnterResult 를 보내고, 그때 이것이 본 연결이 된다.</summary>
    private sealed class Standby
    {
        public Standby(BorderPrepare prepare, IWorldTransport transport, WorldEndpoint endpoint, TaskCompletionSource<bool> done)
        {
            Prepare = prepare;
            Transport = transport;
            Endpoint = endpoint;
            Done = done;
        }

        public BorderPrepare Prepare { get; }

        public IWorldTransport Transport { get; }

        public WorldEndpoint Endpoint { get; }

        /// <summary>true = 본 연결이 되었다, false = 닫혔다.</summary>
        public TaskCompletionSource<bool> Done { get; }

        /// <summary>받기 작업 (시작한 뒤에).</summary>
        public TaskCompletionSource<Task> Reader { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task PrepareAsync(BorderPrepare prepare)
    {
        DropStandby();
        var endpoint = new WorldEndpoint(prepare.Host, prepare.Port, prepare.WsUrl.Length == 0 ? null : prepare.WsUrl, prepare.Tls);
        if (CreateTransport(endpoint, out _) is not { } transport)
        {
            return;
        }

        var standby = new Standby(prepare, transport, endpoint, new TaskCompletionSource<bool>(ContinuationOptions));
        lock (_standbyGate)
        {
            _standby = standby;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        CancelAfter(timeout, _options.ConnectTimeout);
        try
        {
            await transport.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
            await transport.SendAsync(EnterFrame(prepare.Ticket), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConnectionError(ex) || ex is OperationCanceledException or AuthenticationException)
        {
            DropStandby(standby); // 못 붙었다 — 넘을 때 서버가 Transfer 로 옮긴다
            return;
        }

        standby.Reader.TrySetResult(ReadLoopAsync(transport));
        if (_closing.IsCancellationRequested)
        {
            transport.Dispose();
        }
    }

    private void DropStandby(Standby? only = null)
    {
        Standby? dropped;
        lock (_standbyGate)
        {
            dropped = _standby;
            if (dropped is null || (only is not null && dropped != only))
            {
                return;
            }

            _standby = null;
        }

        dropped.Transport.Dispose();
        dropped.Done.TrySetResult(false);
    }

    /// <summary>미리 붙은 연결이 본 연결이 된다 (받기 스레드 — 그 연결의 EnterResult 를 받고). 그 사이 버려졌으면 false.</summary>
    private bool Promote(IWorldTransport transport)
    {
        Standby standby;
        IWorldTransport? old;
        lock (_standbyGate)
        {
            if (_standby is not { } current || current.Transport != transport)
            {
                return false;
            }

            standby = current;
            _standby = null;
            _promoted = standby;
            old = _transport;
            _host = HostOf(transport, standby.Endpoint);
            _lastDisconnect = null;
            _transport = transport;
        }

        old?.Dispose();
        standby.Done.TrySetResult(true);
        return true;
    }

    /// <summary>연결이 닫힐 때마다: 존 이동이면 새 서버로, 갑작스러우면 재접속, 끝이면 Disconnected.</summary>
    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                var transport = _transport;
                await _reader!.ConfigureAwait(false);
                Standby? standby;
                lock (_standbyGate)
                {
                    standby = _promoted ?? _standby;
                    _promoted = null;
                }

                if (_closing.IsCancellationRequested)
                {
                    transport?.Dispose();
                    _udp?.Dispose();
                    break;
                }

                // 걸어서 다른 서버로 넘어갔다: 미리 붙은 연결이 이어받았거나, 옛 연결이 먼저 닫혀 곧 이어받는다
                if (standby is not null && Volatile.Read(ref _pendingTransfer) is null
                    && (!ReferenceEquals(_transport, transport) || _lastDisconnect?.Reason == WorldDisconnectReasons.Transferred)
                    && await PromotedAsync(standby).ConfigureAwait(false))
                {
                    lock (_standbyGate)
                    {
                        _promoted = null;
                    }

                    _reader = await standby.Reader.Task.ConfigureAwait(false);
                    continue;
                }

                DropStandby();
                _transport?.Dispose();
                _udp?.Dispose(); // 새 연결은 새 채널을 받는다

                if (Interlocked.Exchange(ref _pendingTransfer, null) is { } transfer)
                {
                    _state = WorldConnectionState.Transferring;
                    Transfers++;
                    Post(() => Transferring?.Invoke(transfer));
                    var (moved, _) = await OpenAsync(new WorldEndpoint(transfer.Host, transfer.Port, transfer.WsUrl, transfer.Tls), transfer.Ticket, CancellationToken.None).ConfigureAwait(false);
                    if (moved is { Ok: true })
                    {
                        continue;
                    }

                    // 대상 서버에 못 붙었다 — 게이트웨이를 거쳐 다시 (잠금은 대상 서버에 있다)
                }
                else
                {
                    var disconnect = _lastDisconnect;
                    var reason = disconnect?.Reason ?? WorldDisconnectReasons.ClientClosed;
                    if (WorldDisconnectReasons.IsFinal(reason) || _lastKick is not null || _options.ReconnectWindow <= TimeSpan.Zero)
                    {
                        Finish(new WorldDisconnectInfo(reason, _lastKick, false, null));
                        return;
                    }
                }

                _state = WorldConnectionState.Reconnecting;
                Post(() => Reconnecting?.Invoke());
                if (!await ReconnectAsync().ConfigureAwait(false))
                {
                    if (!_closing.IsCancellationRequested)
                    {
                        Finish(new WorldDisconnectInfo(_lastDisconnect?.Reason ?? WorldDisconnectReasons.ClientClosed, _lastKick, false, "다시 들어가지 못했습니다."));
                    }

                    return;
                }

                Reconnects++;
            }
        }
        catch (Exception ex)
        {
            Finish(new WorldDisconnectInfo(WorldDisconnectReasons.ClientClosed, null, false, ex.Message));
            return;
        }

        Finish(new WorldDisconnectInfo(WorldDisconnectReasons.ClientClosed, null, false, null));
    }

    private async Task<bool> PromotedAsync(Standby standby)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        CancelAfter(timeout, _options.ConnectTimeout);
        using (timeout.Token.Register(() => DropStandby(standby)))
        {
            return await standby.Done.Task.ConfigureAwait(false);
        }
    }

    /// <summary>게이트웨이에서 새 티켓 → 존 서버. 유예 안이면 같은 캐릭터 · 같은 존으로 돌아간다.</summary>
    private async Task<bool> ReconnectAsync()
    {
        var until = _clock.Elapsed + _options.ReconnectWindow;
        for (var attempt = 0; _clock.Elapsed < until && !_closing.IsCancellationRequested; attempt++)
        {
            var delays = _options.ReconnectDelays;
            var delay = delays.Count == 0 ? TimeSpan.FromSeconds(1) : delays[Math.Min(attempt, delays.Count - 1)];
            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await DelayAsync(delay, _closing.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }

            var grant = await _world.RequestEntryAsync(CharacterId, _closing.Token).ConfigureAwait(false);
            if (grant.IsFailure)
            {
                if (grant.Error!.Status is 401 or 403 or 404)
                {
                    return false; // 로그아웃 · 캐릭터 없음 — 소용없다
                }

                continue;
            }

            var (result, _) = await OpenAsync(EndpointOf(grant.Value), grant.Value.Ticket, _closing.Token).ConfigureAwait(false);
            if (result is { Ok: true })
            {
                return true;
            }

            if (result is { Code: WorldEnterCodes.SchemaMismatch or WorldEnterCodes.CharacterUnavailable })
            {
                return false;
            }
        }

        return false;
    }

    private void Finish(WorldDisconnectInfo info)
    {
        if (_state == WorldConnectionState.Closed)
        {
            return;
        }

        _state = WorldConnectionState.Closed;
        Post(() =>
        {
            Disconnected?.Invoke(info);
            _closed.TrySetResult(true);
        });
    }

    private async Task PingLoopAsync()
    {
        try
        {
            while (!_closing.IsCancellationRequested && _state != WorldConnectionState.Closed)
            {
                await DelayAsync(_options.PingInterval, _closing.Token).ConfigureAwait(false);
                Send(new Ping { ClientTime = NowMs() });
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private uint NowMs() => unchecked((uint)_clock.ElapsedMilliseconds);

    /// <summary>입장 응답 · 끝남을 기다리는 쪽을 어디서 이을지 — 스레드 풀이 있으면 따로(받기 작업을 붙잡지 않게), 없으면 그 자리에서.</summary>
    private TaskCreationOptions ContinuationOptions => _options.SingleThreaded ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously;

    private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        => _options.Delay is { } delayAsync ? delayAsync(delay, cancellationToken) : Task.Delay(delay, cancellationToken);

    /// <summary>CancelAfter 는 타이머가 필요하다 — <see cref="WorldConnectionOptions.Delay"/> 가 있으면 그것으로 잰다.</summary>
    private void CancelAfter(CancellationTokenSource source, TimeSpan after)
    {
        if (_options.Delay is null)
        {
            source.CancelAfter(after);
            return;
        }

        _ = CancelLaterAsync(source, after);
    }

    private async Task CancelLaterAsync(CancellationTokenSource source, TimeSpan after)
    {
        try
        {
            await DelayAsync(after, source.Token).ConfigureAwait(false);
            source.Cancel();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // 먼저 끝났다 (연결 · 입장 · 닫기)
        }
    }

    // ── 받기 작업 (I/O 스레드) ─────────────────────────────

    private async Task ReadLoopAsync(IWorldTransport transport)
    {
        if (!_options.SingleThreaded)
        {
            await Task.Yield(); // 부른 쪽(입장 · 이동)을 붙잡지 않게 — 스레드 풀이 없으면 받기가 기다리는 Task 를 바로 돌려준다
        }

        var buffer = new byte[ReceiveBufferSize];
        var filled = 0;
        try
        {
            while (true)
            {
                if (filled == buffer.Length)
                {
                    throw new WorldProtocolException("프레임이 수신 버퍼보다 큽니다.");
                }

                var read = await transport.ReceiveAsync(buffer.AsMemory(filled), _closing.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                Interlocked.Add(ref _bytesReceived, read);
                filled += read;
                var consumed = Parse(transport, buffer.AsSpan(0, filled));
                if (consumed > 0)
                {
                    Buffer.BlockCopy(buffer, consumed, buffer, 0, filled - consumed);
                    filled -= consumed;
                }
            }
        }
        catch (Exception ex) when (IsConnectionError(ex) || ex is OperationCanceledException or WorldProtocolException)
        {
        }
        finally
        {
            if (_standby is { } standby && standby.Transport == transport)
            {
                DropStandby(standby); // 넘어가기 전에 닫혔다 (멀어졌다 · 그 서버가 죽었다)
            }
            else if (ReferenceEquals(_transport, transport) && Volatile.Read(ref _enterApplying) == 0)
            {
                _enter?.TrySetResult(null); // 입장 응답 · ZoneInfo 전에 끊겼다
            }
        }
    }

    /// <summary>온 프레임을 모두 읽는다. 읽은 바이트 수를 돌려준다.</summary>
    private int Parse(IWorldTransport transport, ReadOnlySpan<byte> data)
    {
        var rest = data;
        while (WorldFrame.TryRead(ref rest, WorldFrame.MaxLength, out var id, out var body, out var error))
        {
            Interlocked.Increment(ref _messagesReceived);
            Func<IWorldMessage>? factory;
            lock (_handlerGate)
            {
                _factories.TryGetValue(id, out factory);
            }

            if (factory is null)
            {
                continue; // 모르는 메시지 — 새 서버 기능
            }

            var message = factory();
            var reader = new WorldReader(body);
            message.Read(ref reader);
            OnReceived(transport, message);
        }

        return data.Length - rest.Length;
    }

    /// <summary>I/O 스레드에서 먼저 볼 것(입장 응답 · 왕복 시간 · 이동 · 끊김)을 보고, 나머지는 메인 스레드로.</summary>
    private void OnReceived(IWorldTransport transport, IWorldMessage message)
    {
        IWorldTransport? retired = null;
        if (!ReferenceEquals(_transport, transport))
        {
            var before = _transport;
            if (message is not EnterResult { Ok: true } || !Promote(transport))
            {
                return; // 넘어간 뒤 옛 연결에 남아 있던 것 — 새 서버가 모두 다시 보낸다
            }

            retired = before;
            _crossing = true;
        }

        var crossing = _crossing && (message is EnterResult || message is ZoneInfo);
        if (message is ZoneInfo)
        {
            _crossing = false;
        }

        switch (message)
        {
            case BorderPrepare prepare:
                _ = PrepareAsync(prepare);
                break;
            case BorderCancel cancel:
                if (_standby is { } standby && standby.Prepare.MapId == cancel.MapId)
                {
                    DropStandby(standby);
                }

                break;
            case Pong pong:
                var rtt = unchecked(NowMs() - pong.ClientTime);
                var previous = Volatile.Read(ref _rttMs);
                Volatile.Write(ref _rttMs, previous < 0 ? rtt : previous + (rtt - previous) * 0.2);
                break;
            case Transfer transfer:
                Volatile.Write(ref _pendingTransfer, transfer);
                break;
            case Disconnect disconnect:
                _lastDisconnect = disconnect;
                break;
            case Kicked kicked:
                _lastKick = kicked.Reason;
                Post(() => Kicked?.Invoke(kicked.Reason));
                break;
        }

        Post(() =>
        {
            if (retired is not null)
            {
                _retired = retired;
            }

            if (ReferenceEquals(_retired, transport))
            {
                return;
            }

            if (crossing)
            {
                HandleCrossing(message);
                return;
            }

            Handle(message);
            if (message is AoiUpdate applied)
            {
                Volatile.Write(ref _reliableTick, applied.Tick);
            }
        });
        switch (message)
        {
            case EnterResult { Ok: true } ok when _enter is { Task.IsCompleted: false }:
                _enterOk = ok; // ZoneInfo 가 바로 뒤에 온다 — 둘 다 적용한 뒤 입장을 끝낸다
                break;
            case EnterResult result:
                _enter?.TrySetResult(result); // 거절. 같은 서버 안 존 이동의 EnterResult 는 이미 끝난 TCS — 무시된다
                break;
            case ZoneInfo when _enterOk is { } entered:
                _enterOk = null;
                Volatile.Write(ref _enterApplying, 1);
                var pending = _enter;
                Post(() => WithoutContext(() => pending?.TrySetResult(entered))); // Handle(ZoneInfo) 다음 — Zone · 위치가 채워진 뒤
                break;
        }
    }

    /// <summary>메인 스레드: 걸어서 다른 서버로 넘어왔다 — 화면은 그대로 두고 연결 · 존 정보만 바꾼다.</summary>
    private void HandleCrossing(IWorldMessage message)
    {
        switch (message)
        {
            case EnterResult result:
                EntityId = result.EntityId;
                CloseUdp();
                Entities.Continue();
                Trade.Reset();   // 거래 · 창고는 서버가 닫았다
                Storage.Reset();
                break;
            case ZoneInfo info:
                Zone = info;
                Crossings++;
                ZoneCrossed?.Invoke(info);
                break;
        }

        Notify(message);
    }

    /// <summary>메인 스레드: 상태를 고치고 처리기를 부른다.</summary>
    private void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case EnterResult result when result.Ok:
                EntityId = result.EntityId;
                _spawn = result.Spawn; // 위치는 존 크기(ZoneInfo, 바로 뒤에 온다)를 알아야 푼다
                CloseUdp(); // 앞 존의 늦은 데이터그램이 섞이지 않게
                Entities.Clear();
                Combat.Reset();
                Trade.Reset(); // 서버는 끊김 · 존 이동 때 거래를 닫았다
                Storage.Reset(); // 열어 둔 창고도 닫혔다
                Entered?.Invoke(result);
                break;
            case ZoneInfo info:
                Zone = info;
                Entities.Reset(info);
                Movement.Reset(Entities.DecodeX(_spawn.X), Entities.DecodeZ(_spawn.Z));
                ZoneChanged?.Invoke(info);
                break;
            case ZoneCrossed crossed when Zone is { } zone:
                Zone = new ZoneInfo
                {
                    MapId = crossed.MapId, Channel = crossed.Channel, Instance = zone.Instance, Width = zone.Width, Height = zone.Height, ViewRadius = zone.ViewRadius,
                    TickRate = zone.TickRate, MaxSpeed = zone.MaxSpeed, Continent = zone.Continent,
                    OriginX = crossed.OriginX, OriginZ = crossed.OriginZ, ZoneWidth = crossed.ZoneWidth, ZoneHeight = crossed.ZoneHeight,
                };
                Crossings++;
                ZoneCrossed?.Invoke(Zone);
                break;
            case UdpOffer offer:
                OpenUdp(offer);
                break;
            case AoiUpdate update:
                Entities.Apply(update);
                break;
            case EntityInfos infos:
                Entities.Apply(infos);
                break;
            case EntitySnapshot snapshot:
                Entities.Apply(snapshot);
                break;
            case MoveAck ack:
                _udp?.Acknowledge(ack.Seq);
                Movement.Acknowledge(ack.Seq, Entities.DecodeX(ack.X), Entities.DecodeZ(ack.Z), ack.Corrected);
                break;
            case GoldPickup pickup:
                GoldPicked?.Invoke(pickup);
                break;
            case ChatMessage chat:
                ChatReceived?.Invoke(chat);
                break;
            case ChatResult rejected:
                ChatRejected?.Invoke(rejected);
                break;
            case TargetInfo or SkillResult or CombatEvent or Vitals or Died or Respawned or Progress or Stats or LootReceived or Inventory or EquipResult:
                Combat.Handle(message);
                break;
            case PartyState or PartyVitals or PartyInvited or PartyResult:
                Party.Handle(message);
                break;
            case TradeRequested or TradeState or TradeResult or TradeClosed:
                Trade.Handle(message);
                break;
            case QuestCatalog or QuestLog or QuestDialog or QuestUpdated or QuestResult or QuestCompleted:
                Quests.Handle(message);
                break;
            case GuildState or GuildPresence or GuildBank or GuildInvited or GuildResult:
                Guild.Handle(message);
                break;
            case StorageCatalog or StorageContents or StorageResult:
                Storage.Handle(message);
                break;
            case MailCatalog or MailList or MailContent or MailArrived or MailResult:
                Mail.Handle(message);
                break;
            case AuctionCatalog or AuctionPage or AuctionResult:
                Auction.Handle(message);
                break;
        }

        Notify(message);
    }

    private void Notify(IWorldMessage message)
    {
        List<Action<IWorldMessage>>? handlers;
        lock (_handlerGate)
        {
            handlers = _handlers.TryGetValue(message.MessageId, out var list) && list.Count > 0 ? new List<Action<IWorldMessage>>(list) : null;
        }

        if (handlers is not null)
        {
            foreach (var handler in handlers)
            {
                handler(message);
            }
        }
    }

    private void Post(Action action) => _dispatcher.Post(action);

    // ── UDP 이동 채널 (메인 스레드에서 열고 닫는다) ──

    private void OpenUdp(UdpOffer offer)
    {
        CloseUdp();
        if (!_options.EnableUdp || _options.SingleThreaded || _closing.IsCancellationRequested)
        {
            return;
        }

        var link = new WorldUdpLink(offer, () => Volatile.Read(ref _reliableTick), OnUdp, move => Send(move));
        _udp = link;
        if (_closing.IsCancellationRequested)
        {
            link.Dispose(); // 그 사이 닫혔다
            return;
        }

        var host = _host;
        _ = Task.Run(() => link.RunAsync(host, offer.Port));
    }

    private void CloseUdp()
    {
        Volatile.Write(ref _reliableTick, 0);
        if (_udp is not { } link)
        {
            return;
        }

        _udp = null;
        link.Dispose();
        _udpSentBefore += link.Sent;
        _udpReceivedBefore += link.Received;
        Interlocked.Add(ref _bytesSent, link.BytesSent);
    }

    /// <summary>UDP 받기 작업에서.</summary>
    private void OnUdp(WorldUdpLink link, IReadOnlyList<IWorldMessage> messages, int bytes)
    {
        Interlocked.Add(ref _bytesReceived, bytes);
        if (messages.Count == 0)
        {
            return;
        }

        Interlocked.Add(ref _messagesReceived, messages.Count);
        Post(() =>
        {
            if (_udp != link)
            {
                return; // 그 사이 존이 바뀌었다
            }

            foreach (var message in messages)
            {
                Handle(message);
            }
        });
    }

    /// <summary>
    /// 단일 스레드 플랫폼: SynchronizationContext 를 잠시 비우고 실행한다 — 메인 스레드 컨텍스트에서 Task 를 끝내면 안쪽의 ConfigureAwait(false) 이어짐이
    /// 스레드 풀(없다)로 넘어가 멈추므로, 닫기처럼 게임 코드에서 시작해 기다리던 작업을 끝내는 일은 컨텍스트 없이 한다.
    /// </summary>
    private void WithoutContext(Action action)
    {
        if (!_options.SingleThreaded)
        {
            action();
            return;
        }

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            action();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static bool IsConnectionError(Exception ex)
        => ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or System.Net.WebSockets.WebSocketException;

    // ── 끝내기 ─────────────────────────────────────────

    /// <summary>연결을 닫는다 (서버는 재접속 유예 뒤 캐릭터를 내보내고 저장한다). 다시 들어가지 않는다.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_closing.IsCancellationRequested)
        {
            return;
        }

        WithoutContext(() =>
        {
            _closing.Cancel();
            _transport?.Dispose();
            _udp?.Dispose();
            DropStandby();
        });
        if (_reader is { } reader)
        {
            await reader.ConfigureAwait(false);
        }

        if (_runner is { } runner)
        {
            await runner.ConfigureAwait(false);
        }

        _state = WorldConnectionState.Closed;
        _closed.TrySetResult(true);
    }

    private sealed class Subscription : IDisposable
    {
        private Action? _dispose;

        public Subscription(Action dispose) => _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
