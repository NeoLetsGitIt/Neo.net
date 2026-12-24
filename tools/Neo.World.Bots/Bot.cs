using System.Globalization;
using Neo.Client;
using Neo.Client.World;

namespace Neo.World.Bots;

/// <summary>실행 설정.</summary>
public sealed class BotOptions
{
    public const string Usage = """
        neo-world-bots [옵션]
          --server <url>        게이트웨이 주소 (기본 http://localhost:5090)
          --bots <n>            봇 수 (기본 100)
          --rate <hz>           이동 입력 빈도 (기본 20)
          --duration <초>       올린 뒤 측정 시간 (기본 60)
          --ramp <초>           봇을 고르게 들여보내는 시간 (기본 20)
          --speed <m/s>         걷는 속도 (기본 5 — 서버 최대 7)
          --exit-chance <0~1>   1분에 출구(존 이동)로 향할 확률 (기본 0.2)
          --hunt <0~1>          사냥하는 봇 비율 — 가까운 몬스터를 타깃 · 다가가 스킬 (쿨다운마다), 죽으면 부활 (기본 0.5)
          --party <0~1>         파티에 드는 봇 비율 (기본 0) — 차례대로 --party-size 명씩, 첫 봇이 파티장으로 이름 초대 · 나머지는 수락,
                                파티장은 가끔 파티 채팅, 숲의 동굴 입구(파티 던전)로 자주 간다
          --party-size <n>      파티 인원 (기본 4)
          --trade <0~1>         거래하는 봇 비율 (기본 0) — 파티 다음 번호부터 둘씩 짝, 앞 봇이 사냥해 젤리 · 골드를 얻으면
                                짝과 만나는 자리(시작점 둘레)로 가서 이름으로 신청 → 제안 → 둘 다 잠금 → 확정. 출구로 가지 않는다
          --quest <0~1>         퀘스트하는 봇 비율 (기본 0) — 거래 봇 다음 번호부터, 장로(초원)에게 슬라임 퇴치 · 젤리 모으기를 받아
                                사냥하고 반납 (젤리 모으기는 되풀이). 출구로 가지 않는다
          --guild <0~1>         길드에 드는 봇 비율 (기본 0) — 퀘스트 봇 다음 번호부터 --guild-size 명씩, 첫 봇이 사냥해 만들기 비용
                                (--guild-cost)을 모으면 길드를 만들고 이름으로 초대 · 첫 길드원을 간부로. 길드원은 돌아다니며 (출구 → 다른 존 서버)
                                가끔 길드 채팅 · 금고에 1 골드, 간부는 가끔 1 골드 꺼내기
          --guild-size <n>      길드 인원 (기본 10)
          --guild-cost <n>      길드 만들기 비용 — 서버 Neo:World:Guild:CreateCost 와 같게 (기본 5, 샘플 Neo Wander)
          --storage <0~1>       계정 창고를 쓰는 봇 비율 (기본 0) — 길드 봇 다음 번호부터, 사냥해 젤리 · 골드를 모으면 초원의 창고지기에게 가서
                                열고 넣기, 다음에는 꺼내기 (번갈아). 출구로 가지 않는다
          --mail <0~1>          우편을 쓰는 봇 비율 (기본 0) — 창고 봇 다음 번호부터 둘씩 짝, 사냥해 젤리 · 골드를 모으면 초원의 우편함에서
                                짝에게 젤리 1 · 골드 1 을 보내고, 온 우편의 첨부를 받고 지운다. 출구로 가지 않는다
          --auction <0~1>       경매하는 봇 비율 (기본 0) — 우편 봇 다음 번호부터, 짝수는 젤리를 1분 경매로 올리고 홀수는 찾아서 입찰 · 즉시 구매.
                                물건 · 대금 · 환불은 옆 우편함에서 받는다. 출구로 가지 않는다
          --websocket           TCP 대신 WebSocket
          --tls-pin HEX         존 서버 인증서의 SHA-256 지문 (자체 서명 인증서로 TLS 를 켠 서버)
          --no-udp              서버가 UDP 이동 채널을 줘도 쓰지 않는다 (TCP 와 비교)
          --drop-at <초>        올린 뒤 이 시각에 재접속 물결 — 봇 일부의 연결을 갑자기 끊는다 (SDK 가 유예 안에 다시 들어온다)
          --drop-fraction <0~1> 재접속 물결에서 끊을 봇 비율 (기본 0.3)
          --stats <url>         서버 수치(api/wander/stats)를 읽을 프로세스 (여러 번 — 존 서버 프로세스마다. 기본 --server)
          --out <파일>          결과 JSON
        """;

    public Uri Server { get; private set; } = new("http://localhost:5090/");
    public int Bots { get; private set; } = 100;
    public double Rate { get; private set; } = 20;
    public TimeSpan Duration { get; private set; } = TimeSpan.FromSeconds(60);
    public TimeSpan Ramp { get; private set; } = TimeSpan.FromSeconds(20);
    public float Speed { get; private set; } = 5;
    public double ExitChancePerMinute { get; private set; } = 0.2;
    public double HuntFraction { get; private set; } = 0.5;
    public double PartyFraction { get; private set; }
    public int PartySize { get; private set; } = 4;
    public double TradeFraction { get; private set; }
    public double QuestFraction { get; private set; }
    public double GuildFraction { get; private set; }
    public int GuildSize { get; private set; } = 10;
    public uint GuildCost { get; private set; } = 5;
    public double StorageFraction { get; private set; }
    public double MailFraction { get; private set; }
    public double AuctionFraction { get; private set; }
    public bool WebSocket { get; private set; }
    public bool Udp { get; private set; } = true;

    public string[]? TlsPins { get; private set; }
    public string? Output { get; private set; }
    public TimeSpan? DropAt { get; private set; }
    public double DropFraction { get; private set; } = 0.3;
    public List<Uri> Stats { get; } = [];

    public static BotOptions? Parse(string[] args)
    {
        var o = new BotOptions();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 에 값이 필요합니다.");
            double Number() => double.Parse(Next(), CultureInfo.InvariantCulture);
            switch (args[i])
            {
                case "--server": o.Server = new Uri(Next().TrimEnd('/') + "/"); break;
                case "--bots": o.Bots = (int)Number(); break;
                case "--rate": o.Rate = Number(); break;
                case "--duration": o.Duration = TimeSpan.FromSeconds(Number()); break;
                case "--ramp": o.Ramp = TimeSpan.FromSeconds(Number()); break;
                case "--speed": o.Speed = (float)Number(); break;
                case "--exit-chance": o.ExitChancePerMinute = Number(); break;
                case "--hunt": o.HuntFraction = Number(); break;
                case "--party": o.PartyFraction = Number(); break;
                case "--party-size": o.PartySize = (int)Number(); break;
                case "--trade": o.TradeFraction = Number(); break;
                case "--quest": o.QuestFraction = Number(); break;
                case "--guild": o.GuildFraction = Number(); break;
                case "--guild-size": o.GuildSize = (int)Number(); break;
                case "--guild-cost": o.GuildCost = (uint)Number(); break;
                case "--storage": o.StorageFraction = Number(); break;
                case "--mail": o.MailFraction = Number(); break;
                case "--auction": o.AuctionFraction = Number(); break;
                case "--websocket": o.WebSocket = true; break;
                case "--no-udp": o.Udp = false; break;
                case "--tls-pin": o.TlsPins = [Next()]; break;
                case "--out": o.Output = Next(); break;
                case "--drop-at": o.DropAt = TimeSpan.FromSeconds(Number()); break;
                case "--drop-fraction": o.DropFraction = Number(); break;
                case "--stats": o.Stats.Add(new Uri(Next().TrimEnd('/') + "/")); break;
                default: return null;
            }
        }

        return o.Bots > 0 && o.Rate > 0 && o.PartySize is >= 2 and <= 40 && o.GuildSize is >= 2 and <= 500 ? o : null;
    }
}

/// <summary>
/// 봇 하나: 게스트 로그인 → 캐릭터 만들기 → 입장 → 틱마다 목표 쪽으로 한 걸음. 목표는 가까운 골드(보이면), 없으면 아무 곳,
/// 가끔은 출구(샘플 Neo Wander 의 맵 동 · 서쪽 끝 — 존 이동). 사냥 봇(--hunt)은 가까운 몬스터를 타깃해 다가가 스킬을 쓴다 (쿨다운마다).
/// 메시지는 봇의 잠금 안에서 처리한다 (틱과 겹치지 않게).
/// </summary>
public sealed class Bot
{
    // 샘플 Neo Wander 의 출구 (appsettings.json) — 초원 · 숲은 이어진 대륙이라 경계 너머의 자리 (대륙 좌표)
    private static readonly Dictionary<int, (float X, float Z)> Exits = new() { [1] = (204, 96), [2] = (180, 96), [3] = (48, 94.5f) };

    // 숲(맵 2)의 동굴 입구 — 파티 던전 (인스턴스)
    private static readonly (float X, float Z) Cave = (203, 60);

    private readonly int _index;
    private readonly string _run;
    private readonly BotOptions _options;
    private readonly BotStats _stats;
    private readonly BotDispatcher _dispatcher = new();
    private readonly Random _random;
    private NeoClient? _client;
    private WorldConnection? _connection;
    private (float X, float Z) _target;
    private bool _heading;
    private uint _goldTarget;
    private int _corrections;
    private readonly (ushort Seq, long At)[] _movedAt = new (ushort, long)[64];
    private DroppableTransport? _transport;
    private long _lastAck;          // 마지막 이동 확인 (Stopwatch 틱)
    private long _crossedFrom;      // 심리스 경계를 넘었다: 그 앞의 마지막 이동 확인 (0 = 아님)
    private long _transferStarted;  // Stopwatch 틱 (0 = 존 이동 중 아님)
    private long _dropped;          // 끊은 시각 (0 = 끊지 않았거나 이미 돌아왔다)
    private bool _hunter;
    private uint _prey;
    private uint _skip;
    private int _sinceSkill;
    private readonly int _leader = -1; // 파티 봇이면 파티장 봇 번호 (자기면 파티장)
    private readonly int _partyEnd;    // 파티장: 파티원 번호 끝 (제외)
    private int _partyTicks;
    private long _invitedAt;

    // 거래 (M8): 짝 봇 번호 · 내가 신청하는 쪽인지 · 만나는 자리
    private const ushort Jelly = 2001;
    private readonly int _tradePartner = -1;
    private readonly bool _tradeInitiator;
    private readonly (float X, float Z) _meet;
    private int _tradeTicks;
    private long _tradeOpenedAt;     // 창이 열린 시각 (0 = 없음)
    private long _tradeConfirmedAt;  // 둘 다 확정을 보낸 시각 — 닫힘까지 = 반영 시간 (봇 쪽)
    private bool _offered;
    private bool _confirmed;

    // 퀘스트 (M8): 샘플 Neo Wander 의 장로 · 슬라임 퇴치(1) · 젤리 모으기(2)
    private readonly bool _quester;
    private int _questTicks;
    private long _turnInAt;

    // 길드 (M9): 길드장 봇 번호 (자기면 길드장) · 길드원 번호 끝
    private readonly int _guildLeader = -1;
    private readonly int _guildEnd;
    private int _guildTicks;
    private long _guildInvitedAt;   // 길드장: 처음 초대한 시각 — 다 모이기까지
    private long _guildBankAt;      // 금고 넣기 · 꺼내기를 보낸 시각 — 내 GuildBank 알림까지
    private bool _promoted;

    // 계정 창고 (M9): 넣기 · 꺼내기 번갈아
    private readonly bool _storer;
    private int _storageTicks;
    private bool _storageWithdraw;
    private long _storageAt;        // 넣기 · 꺼내기를 보낸 시각 — 성공 결과까지
    private long _storageOpenAt;    // 열기를 보낸 시각 — 내용까지

    // 우편 · 경매 (M10): 우편함과 경매인 사이에 선다 (둘 다 5m 안)
    private static readonly (float X, float Z) MarketSpot = (92, 91);
    private readonly int _mailPartner = -1;
    private readonly bool _seller;
    private readonly bool _buyer;
    private int _marketTicks;
    private bool _mailListed;       // 새 우편이 온 뒤 목록을 받았다
    private bool _auctionListed;    // 이번 찾기의 쪽이 왔다
    private long _marketAt;         // 보낸 요청의 시각 (0 = 없음) — 결과까지

    private bool IsMarket => _mailPartner >= 0 || _seller || _buyer;

    private string Name(int index) => $"b{_run}_{index}";

    private bool IsLeader => _leader == _index;

    private bool IsGuildLeader => _guildLeader == _index;

    private string GuildName(int leader) => $"g{_run}{leader}";

    public Bot(int index, string run, BotOptions options, BotStats stats)
    {
        _index = index;
        _run = run;
        _options = options;
        _stats = stats;
        _random = new Random(HashCode.Combine(run, index));
        _hunter = _random.NextDouble() < options.HuntFraction;
        var partied = (int)(options.Bots * options.PartyFraction) / options.PartySize * options.PartySize;
        if (index < partied)
        {
            _leader = index / options.PartySize * options.PartySize;
            _partyEnd = _leader + options.PartySize;
        }

        var traders = (int)(options.Bots * options.TradeFraction) / 2 * 2;
        if (index >= partied && index < partied + traders)
        {
            var offset = index - partied;
            _tradeInitiator = offset % 2 == 0;
            _tradePartner = _tradeInitiator ? index + 1 : index - 1;
            var angle = offset / 2 * 2.399 % (Math.PI * 2); // 짝마다 다른 자리 — 시작점(96,96) 둘레 6~16m
            var radius = 6 + offset / 2 % 11;
            _meet = (96 + (float)(Math.Cos(angle) * radius), 96 + (float)(Math.Sin(angle) * radius));
            _hunter |= _tradeInitiator; // 신청하는 쪽은 사냥해서 내놓을 것을 얻는다
        }

        var questers = (int)(options.Bots * options.QuestFraction);
        if (index >= partied + traders && index < partied + traders + questers)
        {
            _quester = true;
            _hunter = true;
        }

        var guildStart = partied + traders + questers;
        var guilded = (int)(options.Bots * options.GuildFraction) / options.GuildSize * options.GuildSize;
        if (index >= guildStart && index < guildStart + guilded)
        {
            _guildLeader = guildStart + (index - guildStart) / options.GuildSize * options.GuildSize;
            _guildEnd = _guildLeader + options.GuildSize;
            _hunter |= IsGuildLeader; // 길드장은 사냥해서 만들기 비용을 모은다
        }

        var storers = (int)(options.Bots * options.StorageFraction);
        if (index >= guildStart + guilded && index < guildStart + guilded + storers)
        {
            _storer = true;
            _hunter = true;
        }

        var mailStart = guildStart + guilded + storers;
        var mailers = (int)(options.Bots * options.MailFraction) / 2 * 2;
        if (index >= mailStart && index < mailStart + mailers)
        {
            _mailPartner = (index - mailStart) % 2 == 0 ? index + 1 : index - 1;
        }

        var auctioneers = (int)(options.Bots * options.AuctionFraction);
        if (index >= mailStart + mailers && index < mailStart + mailers + auctioneers)
        {
            _seller = (index - mailStart - mailers) % 2 == 0;
            _buyer = !_seller;
        }

        _hunter |= IsMarket;
    }

    public WorldConnection? Connection => _connection;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _client = new NeoClient(new NeoClientOptions
            {
                BaseUrl = _options.Server,
                ClientVersion = "neo-world-bots/1.0",
                DeviceName = "bot",
                Dispatcher = _dispatcher,
                DeviceCredentialStore = new MemoryDeviceCredentialStore(),
                TokenStore = new MemoryTokenStore(),
                RateLimitRetries = 3,
                MaxRateLimitDelay = TimeSpan.FromSeconds(30),
            });
            var login = await _client.Auth.LoginAsGuestAsync(cancellationToken);
            if (login.IsFailure)
            {
                _stats.Error("login", login.Error!.ToString());
                return;
            }

            var world = new NeoWorld(_client, new WorldConnectionOptions
            {
                ClientVersion = "neo-world-bots/1.0",
                PreferWebSocket = _options.WebSocket,
                EnableUdp = _options.Udp,
                // 재접속 물결용 — 지금 연결을 갑자기 끊을 수 있게 감싼다
                TransportFactory = endpoint => _transport = new DroppableTransport(_options.WebSocket && endpoint.WebSocketUrl is not null ? new WebSocketWorldTransport() : new TcpWorldTransport(_options.TlsPins)),
            });
            var created = await world.CreateCharacterAsync(Name(_index), cancellationToken);
            if (created.IsFailure)
            {
                _stats.Error("character", created.Error!.ToString());
                return;
            }

            var entered = await world.EnterAsync(created.Value.Id, cancellationToken);
            if (entered.IsFailure)
            {
                _stats.Error("enter", entered.Error!.ToString());
                return;
            }

            var connection = entered.Value;
            connection.GoldPicked += g =>
            {
                _stats.Gold(g.Amount);
                _heading = false;
            };
            connection.ZoneChanged += _ => _heading = false;
            connection.ZoneCrossed += _ => Interlocked.CompareExchange(ref _crossedFrom, Interlocked.Read(ref _lastAck), 0);
            connection.On<Neo.World.Protocol.MoveAck>(OnMoveAck);
            connection.Transferring += _ => Interlocked.Exchange(ref _transferStarted, System.Diagnostics.Stopwatch.GetTimestamp());
            connection.Entered += _ =>
            {
                if (Interlocked.Exchange(ref _transferStarted, 0) is var t and > 0)
                {
                    _stats.Transferred(System.Diagnostics.Stopwatch.GetElapsedTime(t));
                }

                if (Interlocked.Exchange(ref _dropped, 0) is var d and > 0)
                {
                    _stats.Recovered(System.Diagnostics.Stopwatch.GetElapsedTime(d));
                }
            };
            connection.Disconnected += d => _stats.Error("disconnected", d.ToString());
            connection.Combat.SkillResult += r =>
            {
                _stats.Skill(r.Code);
                if (r.Code is WorldSkillResultCodes.TargetDead or WorldSkillResultCodes.NoTarget or WorldSkillResultCodes.NotVisible or WorldSkillResultCodes.InvalidTarget)
                {
                    _skip = _prey;
                    _prey = 0; // 다른 봇이 먼저 잡았거나 시야에서 사라졌다 — 다른 사냥감
                }
            };
            connection.Combat.CombatEvent += e =>
            {
                if (e.SourceId == connection.EntityId)
                {
                    _stats.Hit((e.Flags & (byte)WorldCombatFlags.Killed) != 0);
                }
            };
            connection.Combat.Died += _ => _stats.Died();
            connection.Combat.ProgressChanged += p => _stats.Exp(p.Gained, false);
            connection.Combat.LeveledUp += _ => _stats.Exp(0, true);
            connection.Combat.LootReceived += l => _stats.Loot(l.Items.Count);
            connection.ZoneChanged += _ => _prey = 0;
            connection.ZoneChanged += z =>
            {
                if (z.Instance != 0) _stats.InstanceEntered();
            };
            connection.Party.Invited += invite =>
            {
                // 내 파티장의 초대만 받는다
                if (_leader >= 0 && !IsLeader && invite.FromName == Name(_leader)) connection.RespondPartyInvite(invite.FromId, accept: true);
            };
            connection.Party.Changed += () =>
            {
                // 모두 모였을 때만 시작 시각을 비운다 (한 명씩 들어올 때마다 Changed)
                if (IsLeader && connection.Party.Members.Count >= _partyEnd - _leader && Interlocked.Exchange(ref _invitedAt, 0) is var t and > 0)
                {
                    _stats.PartyFormed(System.Diagnostics.Stopwatch.GetElapsedTime(t));
                }
            };
            connection.Party.Result += r => _stats.PartyResult(r.Action, r.Code);
            connection.Party.VitalsChanged += _stats.PartyVitals;
            connection.ChatReceived += m =>
            {
                if (m.Channel == WorldChatChannels.Party) _stats.PartyChat();
                if (m.Channel == WorldChatChannels.Guild) _stats.GuildChat();
            };
            connection.Trade.Requested += t =>
            {
                // 내 짝의 신청만 받는다
                if (_tradePartner >= 0 && t.FromName == Name(_tradePartner)) connection.RespondTrade(t.TradeId, accept: true);
            };
            connection.Trade.Result += r => _stats.TradeResult(r.Action, r.Code);
            connection.Trade.Closed += t =>
            {
                var confirmed = Interlocked.Exchange(ref _tradeConfirmedAt, 0);
                var opened = Interlocked.Exchange(ref _tradeOpenedAt, 0);
                _offered = false;
                _confirmed = false;
                if (_tradeInitiator) // 한 거래를 두 번 세지 않게 신청한 쪽만
                {
                    _stats.TradeClosed(t.Reason, opened > 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(opened) : null, confirmed > 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(confirmed) : null);
                }
            };
            connection.Quests.Result += r => _stats.QuestResult(r.Action, r.Code);
            connection.Guild.Invited += invite =>
            {
                // 내 길드장의 길드만 받는다
                if (_guildLeader >= 0 && !IsGuildLeader && invite.GuildName == GuildName(_guildLeader)) connection.RespondGuildInvite(invite.GuildId, accept: true);
            };
            connection.Guild.Changed += () =>
            {
                if (IsGuildLeader && connection.Guild.Members.Count >= _guildEnd - _guildLeader && Interlocked.Exchange(ref _guildInvitedAt, 0) is var t and > 0)
                {
                    _stats.GuildFormed(System.Diagnostics.Stopwatch.GetElapsedTime(t));
                }
            };
            connection.Guild.Result += r => _stats.GuildResult(r.Action, r.Code);
            connection.Guild.PresenceChanged += (_, _) => _stats.GuildPresence();
            connection.Guild.BankChanged += b =>
            {
                if (b.By == Name(_index) && Interlocked.Exchange(ref _guildBankAt, 0) is var t and > 0)
                {
                    _stats.GuildBank(b.Delta, System.Diagnostics.Stopwatch.GetElapsedTime(t));
                }
            };
            connection.Storage.Changed += () =>
            {
                if (Interlocked.Exchange(ref _storageOpenAt, 0) is var t and > 0) _stats.StorageOpened(System.Diagnostics.Stopwatch.GetElapsedTime(t));
            };
            connection.Storage.Result += r =>
            {
                var at = Interlocked.Exchange(ref _storageAt, 0);
                _stats.StorageResult(r.Action, r.Code, r.Code == WorldStorageResultCodes.Ok && at > 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(at) : null);
                if (r.Code == WorldStorageResultCodes.Ok && r.Action != WorldStorageActions.Open) _storageWithdraw = !_storageWithdraw;
            };
            connection.Mail.Arrived += _ => _mailListed = false;
            connection.Mail.Changed += () => _mailListed = true;
            connection.Mail.Result += r =>
            {
                var at = Interlocked.Exchange(ref _marketAt, 0);
                _stats.MailResult(r.Action, r.Code, r.Code == WorldMailResultCodes.Ok && at > 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(at) : null);
            };
            connection.Auction.Changed += () =>
            {
                _auctionListed = true;
                if (Interlocked.Exchange(ref _marketAt, 0) is var t and > 0) _stats.AuctionSearched(System.Diagnostics.Stopwatch.GetElapsedTime(t));
            };
            connection.Auction.Result += r =>
            {
                var at = Interlocked.Exchange(ref _marketAt, 0);
                _stats.AuctionResult(r.Action, r.Code, r.Code == WorldAuctionResultCodes.Ok && at > 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(at) : null);
            };
            connection.Quests.QuestCompleted += q =>
            {
                _stats.QuestCompleted(q.QuestId, Interlocked.Exchange(ref _turnInAt, 0) is var t and > 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(t) : null);
            };
            lock (_dispatcher.Gate)
            {
                _connection = connection;
            }

            _stats.Entered();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _stats.Error("start", ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>한 걸음 (틱 타이머 스레드).</summary>
    public void Tick()
    {
        lock (_dispatcher.Gate)
        {
            var c = _connection;
            if (c is null || c.State != WorldConnectionState.Entered || c.Zone is null)
            {
                return;
            }

            var me = c.Movement;
            if (c.Combat.IsDead)
            {
                if (c.Combat.RespawnIn == TimeSpan.Zero && ++_sinceSkill % 20 == 0)
                {
                    c.Respawn(); // 1초마다 (부활 시간이 끝났으면)
                }

                return;
            }

            if (_leader >= 0)
            {
                PartyTick(c);
            }

            if (_tradePartner >= 0 && TradeTick(c))
            {
                return;
            }

            if (_quester && QuestTick(c))
            {
                return;
            }

            if (_guildLeader >= 0)
            {
                GuildTick(c);
            }

            if (_storer && StorageTick(c))
            {
                return;
            }

            if (IsMarket && MarketTick(c))
            {
                return;
            }

            if (_hunter && Hunt(c))
            {
                return;
            }

            // 보정을 받았으면 (장애물 · 맵 끝에 막힘) 다른 곳으로 — 같은 목표로 계속 밀면 틱마다 보정된다
            var blocked = me.Corrections != _corrections;
            _corrections = me.Corrections;
            if (blocked || !_heading || Distance(me.X, me.Z, _target) < 0.3f || (_goldTarget != 0 && !c.Entities.TryGet(_goldTarget, out _)))
            {
                PickTarget(c);
            }

            var dx = _target.X - me.X;
            var dz = _target.Z - me.Z;
            var distance = MathF.Sqrt(dx * dx + dz * dz);
            var step = MathF.Min(_options.Speed / (float)_options.Rate, distance);
            if (distance > 0.001f)
            {
                var yaw = (byte)((MathF.Atan2(dz, dx) / (MathF.PI * 2) * 256 + 256) % 256);
                Step(c, me.X + dx / distance * step, me.Z + dz / distance * step, yaw);
            }
        }
    }

    /// <summary>사냥 한 틱: 몬스터를 쫓거나 치면 true (걷기는 여기서), 사냥감이 없으면 false (평소처럼 돌아다닌다).</summary>
    private bool Hunt(WorldConnection c)
    {
        var me = c.Movement;
        if (_prey == 0 || !c.Entities.TryGet(_prey, out var prey) || prey.Anim == 3 || prey.HpPct == 0)
        {
            _prey = 0;
            // 거리에 무작위를 더해 고른다 — 모두 가장 가까운 것을 고르면 채널의 사냥 봇이 한 덩어리로 같은 몬스터만 쫓는다
            var best = float.MaxValue;
            foreach (var entity in c.Entities.All.Values)
            {
                if (entity.Kind == WorldEntityKinds.Monster && entity.Id != _skip && entity.Anim != 3 && entity.HpPct > 0 && Distance(me.X, me.Z, (entity.X, entity.Z)) is var d && d < 30f
                    && d + Random.Shared.NextSingle() * 30f is var score && score < best)
                {
                    best = score;
                    _prey = entity.Id;
                }
            }

            if (_prey == 0 || !c.Entities.TryGet(_prey, out prey))
            {
                return false;
            }

            c.SelectTarget(_prey);
        }

        var distance = Distance(me.X, me.Z, (prey.X, prey.Z));
        if (distance > 2.2f)
        {
            var step = MathF.Min(_options.Speed / (float)_options.Rate, distance - 1.5f);
            var (dx, dz) = ((prey.X - me.X) / distance, (prey.Z - me.Z) / distance);
            Step(c, me.X + dx * step, me.Z + dz * step, (byte)((MathF.Atan2(dz, dx) / (MathF.PI * 2) * 256 + 256) % 256));
            return true;
        }

        // 닿았다 — 강타(긴 쿨다운)가 되면 강타, 아니면 공격. 쿨다운이 끝났을 때만 보낸다
        var skill = c.Combat.CooldownOf(2) == TimeSpan.Zero ? (ushort)2 : (ushort)1;
        if (c.Combat.CooldownOf(skill) == TimeSpan.Zero && ++_sinceSkill >= 4)
        {
            _sinceSkill = 0; // 결과(쿨다운)가 오기 전에 같은 스킬을 거듭 보내지 않게 (4틱 = 200ms)
            c.UseSkill(skill, _prey);
        }

        return true;
    }

    /// <summary>
    /// 거래 한 틱: 창이 열려 있으면 제안 → 잠금 → 확정을 이어 가고 true. 신청하는 쪽은 내놓을 것(젤리 · 골드)이 있으면 만나는 자리로 가서
    /// 1초마다 신청, 받는 쪽은 만나는 자리 둘레에 머문다 (true). 내놓을 것이 없으면 false (사냥 · 돌아다니기).
    /// </summary>
    private bool TradeTick(WorldConnection c)
    {
        var trade = c.Trade;
        var ticks = ++_tradeTicks;
        if (trade.Current is { } state)
        {
            if (Interlocked.Read(ref _tradeOpenedAt) == 0) Interlocked.Exchange(ref _tradeOpenedAt, System.Diagnostics.Stopwatch.GetTimestamp());
            if (System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _tradeOpenedAt)) > TimeSpan.FromSeconds(20))
            {
                if (ticks % (int)Math.Max(1, _options.Rate) == 0) c.CancelTrade(); // 멈춘 거래는 접는다
                return true;
            }

            if (ticks % 4 != 0) return true; // 200ms 마다 한 단계
            if (_tradeInitiator && !_offered)
            {
                _offered = true;
                if (c.Combat.Items.TryGetValue(Jelly, out var jelly) && jelly > 0) c.OfferTrade(c.Combat.Gold > 0 ? 1u : 0u, [new KeyValuePair<ushort, uint>(Jelly, 1)]);
                else c.OfferTrade(Math.Min(c.Combat.Gold, 5u), null);
            }
            else if (!state.MyLocked && (_tradeInitiator ? state.MyGold > 0 || state.MyItems.Count > 0 : state.TheirGold > 0 || state.TheirItems.Count > 0))
            {
                c.LockTrade(); // 신청하는 쪽: 내 제안이 반영된 뒤 · 받는 쪽: 상대 제안을 본 뒤
            }
            else if (trade.CanConfirm && !_confirmed)
            {
                _confirmed = true; // 한 번만 — 서버의 확정 표시가 오기 전에 다시 보내면 Settling 으로 거절된다
                c.ConfirmTrade();
                if (_tradeInitiator) Interlocked.CompareExchange(ref _tradeConfirmedAt, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
            }

            return true;
        }

        if (c.Zone!.MapId != 1) return false;
        var hasGoods = c.Combat.Gold > 0 || c.Combat.Items.GetValueOrDefault(Jelly) > 0;
        if (_tradeInitiator && !hasGoods) return false;
        var me = c.Movement;
        if (Distance(me.X, me.Z, _meet) > 2f)
        {
            StepTo(c, _meet);
            return true;
        }

        if (_tradeInitiator && ticks % (int)Math.Max(1, _options.Rate * 2) == 0)
        {
            c.RequestTrade(Name(_tradePartner)); // 짝이 아직 멀면 TooFar — 2초 뒤 다시
            _stats.TradeRequested();
        }

        return true;
    }

    /// <summary>
    /// 퀘스트 한 틱 (1초마다 판단): 받지 않은 퀘스트가 있거나 반납할 것이 있으면 장로에게 가서 받기 · 반납 (true), 아니면 false (사냥).
    /// </summary>
    private bool QuestTick(WorldConnection c)
    {
        var quests = c.Quests;
        if (c.Zone!.MapId != 1 || quests.Definitions.Count == 0 || quests.FindNpc(1) is not { } elder) return false;
        var wantSlimes = quests.StateOf(1) == WorldQuestStates.None && quests.TimesCompleted(1) == 0;
        var wantJelly = quests.StateOf(2) == WorldQuestStates.None;
        var ready = quests.Active.Values.FirstOrDefault(p => p.IsReady);
        if (!wantSlimes && !wantJelly && ready.Id == 0) return false;

        var me = c.Movement;
        if (Distance(me.X, me.Z, (elder.X, elder.Z)) > 4f)
        {
            StepTo(c, (elder.X, elder.Z));
            return true;
        }

        if (++_questTicks % (int)Math.Max(1, _options.Rate) != 0) return true;
        if (ready.Id != 0)
        {
            Interlocked.CompareExchange(ref _turnInAt, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
            c.TurnInQuest(ready.Id);
            return true;
        }

        if (_questTicks % ((int)Math.Max(1, _options.Rate) * 5) == 0) c.TalkToNpc(elder.Id); // 가끔 대화도 (대화 · 목록)
        if (wantSlimes) c.AcceptQuest(1);
        if (wantJelly) c.AcceptQuest(2);
        _stats.QuestAccepting();
        return true;
    }

    /// <summary>
    /// 길드 한 틱 (5초마다 판단): 길드장은 비용을 모았으면 만들고, 빠진 길드원을 이름으로 초대 · 첫 길드원을 간부로.
    /// 길드원은 가끔 길드 채팅 · 금고에 1 골드, 간부는 가끔 1 골드 꺼내기. 걷기는 평소대로 (출구 → 다른 존 서버도).
    /// </summary>
    private void GuildTick(WorldConnection c)
    {
        var every = (int)Math.Max(1, _options.Rate * 5);
        if (++_guildTicks % every != 0) return;
        var guild = c.Guild;
        if (IsGuildLeader)
        {
            if (!guild.InGuild)
            {
                if (c.Combat.Gold >= _options.GuildCost)
                {
                    c.CreateGuild(GuildName(_index));
                    _stats.GuildCreating();
                }

                return;
            }

            var missing = 0;
            for (var i = _guildLeader + 1; i < _guildEnd; i++)
            {
                if (guild.Members.Any(m => m.Name == Name(i))) continue;
                missing++;
                c.InviteToGuild(Name(i)); // 아직 안 들어왔으면 NotFound — 다음에 다시
                _stats.GuildInvite();
            }

            if (missing > 0) Interlocked.CompareExchange(ref _guildInvitedAt, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
            if (!_promoted && guild.Members.FirstOrDefault(m => m.Name == Name(_guildLeader + 1)) is { Id.Length: > 0 } first)
            {
                _promoted = true;
                c.SetGuildRank(first.Id, WorldGuildRanks.Officer);
            }
        }

        if (!guild.InGuild || _random.NextDouble() > 0.5) return; // 10초에 한 번쯤
        switch (_random.Next(3))
        {
            case 0:
                c.SayToGuild("ㅎㅇ");
                break;
            case 1 when c.Combat.Gold > 0 && Interlocked.Read(ref _guildBankAt) == 0:
                Interlocked.Exchange(ref _guildBankAt, System.Diagnostics.Stopwatch.GetTimestamp());
                c.DepositToGuild(1);
                break;
            case 2 when guild.RankOf(c.CharacterId) is WorldGuildRanks.Officer or WorldGuildRanks.Master && guild.Bank > 0 && Interlocked.Read(ref _guildBankAt) == 0:
                Interlocked.Exchange(ref _guildBankAt, System.Diagnostics.Stopwatch.GetTimestamp());
                c.WithdrawFromGuild(1);
                break;
        }
    }

    /// <summary>
    /// 계정 창고 한 틱 (열기 1초 · 넣기/꺼내기 5초마다): 넣을 차례면 젤리 2개 이상 · 골드 3 이상일 때, 꺼낼 차례면 창고에 무엇이 있을 때 초원의 창고지기에게 가서 (true)
    /// 열고 → 넣기(젤리 모두 · 골드 절반) · 꺼내기(모두). 할 일이 없으면 false (사냥).
    /// </summary>
    private bool StorageTick(WorldConnection c)
    {
        var storage = c.Storage;
        if (c.Zone!.MapId != 1 || storage.Npcs.FirstOrDefault(n => n.MapId == 1) is not { Id: > 0 } npc) return false;
        var jelly = c.Combat.Items.GetValueOrDefault(Jelly);
        var want = _storageWithdraw ? !storage.IsOpen || storage.Gold > 0 || storage.Items.Count > 0 : jelly >= 2 || c.Combat.Gold >= 3;
        if (!want) return false;

        var me = c.Movement;
        if (Distance(me.X, me.Z, (npc.X, npc.Z)) > 3.5f)
        {
            StepTo(c, (npc.X - 2, npc.Z));
            return true;
        }

        if (++_storageTicks % (int)Math.Max(1, _options.Rate * (storage.IsOpen ? 5 : 1)) != 0) return true; // 열기는 1초, 넣기 · 꺼내기는 5초마다
        if (!storage.IsOpen)
        {
            Interlocked.CompareExchange(ref _storageOpenAt, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
            c.OpenStorage(npc.Id);
            return true;
        }

        if (Interlocked.Read(ref _storageAt) != 0) return true; // 결과를 기다린다
        Interlocked.Exchange(ref _storageAt, System.Diagnostics.Stopwatch.GetTimestamp());
        if (_storageWithdraw)
        {
            c.WithdrawFromStorage(storage.Gold, storage.Items.ToList());
        }
        else
        {
            c.DepositToStorage(c.Combat.Gold / 2, jelly > 0 ? [new KeyValuePair<ushort, uint>(Jelly, jelly)] : null);
        }

        _stats.StorageMove();
        return true;
    }

    /// <summary>
    /// 우편 · 경매 한 틱 (2초마다 요청 하나): 할 일이 있으면 우편함 · 경매인 사이로 가서 (true) 온 우편 받기 · 지우기 → 보내기 / 올리기 / 찾아서 입찰 · 구매.
    /// 할 일이 없으면 false (사냥).
    /// </summary>
    private bool MarketTick(WorldConnection c)
    {
        var mail = c.Mail;
        if (c.Zone!.MapId != 1 || !mail.Available) return false;
        var jelly = c.Combat.Items.GetValueOrDefault(Jelly);
        var gold = c.Combat.Gold;
        var pending = (!_mailListed && mail.Unread > 0) || (_mailListed && mail.Mails.Count > 0);
        var act = _mailPartner >= 0 ? jelly >= 1 && gold >= mail.Postage + 1 : _seller ? jelly >= 1 && gold >= c.Auction.ListingFee : gold >= 3;
        if (!pending && !act) return false;

        var me = c.Movement;
        if (Distance(me.X, me.Z, MarketSpot) > 1.5f)
        {
            StepTo(c, MarketSpot);
            return true;
        }

        if (++_marketTicks % (int)Math.Max(1, _options.Rate * 2) != 0) return true;
        var at = Interlocked.Read(ref _marketAt);
        if (at != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(at) < TimeSpan.FromSeconds(20)) return true; // 결과를 기다린다
        if (at != 0) _stats.MarketTimeout();
        Interlocked.Exchange(ref _marketAt, 0);
        if (!_mailListed && mail.Unread > 0)
        {
            c.RequestMail(); // 답은 목록 (시간은 재지 않는다)
            return true;
        }

        Interlocked.Exchange(ref _marketAt, System.Diagnostics.Stopwatch.GetTimestamp());
        if (_mailListed && mail.Mails.Count > 0)
        {
            var claim = mail.Mails.FirstOrDefault(m => m.Claimable);
            if (claim.Id is { Length: > 0 }) c.ClaimMail(claim.Id);
            else c.DeleteMail(mail.Mails[0].Id);
        }
        else if (_mailPartner >= 0)
        {
            c.SendMail(Name(_mailPartner), "젤리", "잘 받아", 1, [new KeyValuePair<ushort, uint>(Jelly, 1)]);
        }
        else if (_seller)
        {
            c.CreateAuction(Jelly, 1, 1, _random.NextDouble() < 0.5 ? 3u : 0u); // 가장 짧은 기간 (샘플 1분) — 정산까지 본다
        }
        else if (!_auctionListed)
        {
            c.SearchAuctions(itemId: Jelly, sort: (byte)_random.Next(4));
        }
        else
        {
            _auctionListed = false; // 다음에는 다시 찾는다
            var offers = c.Auction.Auctions.Where(a => a.Flags == 0 && a.MinBid <= gold).ToList();
            if (offers.Count == 0)
            {
                Interlocked.Exchange(ref _marketAt, 0);
                return true;
            }

            var offer = offers[_random.Next(offers.Count)];
            if (offer.Buyout > 0 && offer.Buyout <= gold && _random.NextDouble() < 0.5) c.BuyoutAuction(offer.Id);
            else c.BidAuction(offer.Id, offer.MinBid);
        }

        return true;
    }

    private void StepTo(WorldConnection c, (float X, float Z) to)
    {
        var me = c.Movement;
        var distance = Distance(me.X, me.Z, to);
        if (distance < 0.001f) return;
        var step = MathF.Min(_options.Speed / (float)_options.Rate, distance);
        var (dx, dz) = ((to.X - me.X) / distance, (to.Z - me.Z) / distance);
        Step(c, me.X + dx * step, me.Z + dz * step, (byte)((MathF.Atan2(dz, dx) / (MathF.PI * 2) * 256 + 256) % 256));
    }

    /// <summary>한 걸음 보내고, 확인(MoveAck)까지 걸린 시간을 잴 수 있게 적어 둔다.</summary>
    private void Step(WorldConnection c, float x, float z, byte yaw)
    {
        var seq = c.Move(x, z, yaw);
        _movedAt[seq % _movedAt.Length] = (seq, System.Diagnostics.Stopwatch.GetTimestamp());
        _stats.Moved();
    }

    private void OnMoveAck(Neo.World.Protocol.MoveAck ack)
    {
        // 경계를 넘은 뒤 첫 확인 — 넘기 전 마지막 확인과의 간격
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Interlocked.Exchange(ref _crossedFrom, 0) is var from and > 0) _stats.Crossed(System.Diagnostics.Stopwatch.GetElapsedTime(from, now));
        Interlocked.Exchange(ref _lastAck, now);

        ref var moved = ref _movedAt[ack.Seq % _movedAt.Length];
        if (moved.At != 0 && moved.Seq == ack.Seq)
        {
            _stats.MoveAcked(System.Diagnostics.Stopwatch.GetElapsedTime(moved.At));
            moved.At = 0;
        }
    }

    /// <summary>파티 한 틱 (5초마다): 파티장은 빠진 파티원을 이름으로 초대하고, 가끔 파티 채팅.</summary>
    private void PartyTick(WorldConnection c)
    {
        if (++_partyTicks % (int)Math.Max(1, _options.Rate * 5) != 0 || !IsLeader)
        {
            return;
        }

        var party = c.Party;
        if (party.Members.Count < _partyEnd - _leader)
        {
            if (Interlocked.Read(ref _invitedAt) == 0)
            {
                Interlocked.Exchange(ref _invitedAt, System.Diagnostics.Stopwatch.GetTimestamp());
            }

            for (var i = _leader + 1; i < _partyEnd; i++)
            {
                var name = Name(i);
                if (!party.Members.Any(m => m.Name == name))
                {
                    c.InviteToParty(name);
                    _stats.PartyInvite();
                }
            }
        }
        else if (_random.NextDouble() < 0.3)
        {
            c.SayToParty("모여");
        }
    }

    private void PickTarget(WorldConnection c)
    {
        _heading = true;
        _goldTarget = 0;
        var me = c.Movement;

        // 파티 봇은 숲에서 동굴(파티 던전)로 자주 — 파티원이 먼저 가면 거절(LeaderFirst)되고 입구 바깥으로
        if (_leader >= 0 && c.Zone!.MapId == 2 && c.Party.InParty && _random.NextDouble() < _options.ExitChancePerMinute / 60 * 12)
        {
            _target = Cave;
            return;
        }

        // 가끔 출구로 (분당 확률 → 틱당) — 거래 · 퀘스트 · 창고 · 우편 · 경매 봇은 초원에 머문다
        if (_tradePartner < 0 && !_quester && !_storer && !IsMarket && Exits.TryGetValue(c.Zone!.MapId, out var exit) && _random.NextDouble() < _options.ExitChancePerMinute / 60 * 3)
        {
            _target = exit;
            return;
        }

        // 보이는 가장 가까운 골드
        var best = float.MaxValue;
        foreach (var entity in c.Entities.All.Values)
        {
            if (entity.Kind != WorldEntityKinds.Gold)
            {
                continue;
            }

            var d = Distance(me.X, me.Z, (entity.X, entity.Z));
            if (d < best && d < 16)
            {
                best = d;
                _goldTarget = entity.Id;
                _target = (entity.X, entity.Z);
            }
        }

        if (_goldTarget == 0)
        {
            // 아무 곳 (10~30m 앞)
            var angle = _random.NextDouble() * Math.PI * 2;
            var length = 10 + _random.NextDouble() * 20;
            _target = (
                Math.Clamp(me.X + (float)(Math.Cos(angle) * length), 4, c.Entities.Width - 5),
                Math.Clamp(me.Z + (float)(Math.Sin(angle) * length), 4, c.Entities.Height - 5));
        }
    }

    /// <summary>재접속 물결: 들어와 있으면 지금 연결을 갑자기 끊는다 (네트워크가 끊긴 것처럼 — 서버는 닫기 없이 끊김을 본다).</summary>
    public bool Drop()
    {
        lock (_dispatcher.Gate)
        {
            if (_connection is not { State: WorldConnectionState.Entered } || _transport is null)
            {
                return false;
            }

            Interlocked.Exchange(ref _dropped, System.Diagnostics.Stopwatch.GetTimestamp());
            _transport.Drop();
            return true;
        }
    }

    public bool AwaitingRecovery => Interlocked.Read(ref _dropped) > 0;

    private static float Distance(float x, float z, (float X, float Z) to) => MathF.Sqrt((to.X - x) * (to.X - x) + (to.Z - z) * (to.Z - z));

    public async Task StopAsync()
    {
        if (_connection is { } connection)
        {
            await connection.DisposeAsync();
        }

        _client?.Dispose();
    }

    /// <summary>실제 전송을 감싸 갑자기 끊을 수 있게 한다.</summary>
    private sealed class DroppableTransport(IWorldTransport inner) : IWorldTransport
    {
        public Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken) => inner.ConnectAsync(endpoint, cancellationToken);

        public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => inner.SendAsync(data, cancellationToken);

        public Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken) => inner.ReceiveAsync(buffer, cancellationToken);

        public void Drop() => inner.Dispose();

        public void Dispose() => inner.Dispose();
    }

    /// <summary>받은 메시지를 봇의 잠금 안에서 처리한다 (틱과 겹치지 않게 — 게임의 메인 스레드 대신).</summary>
    private sealed class BotDispatcher : IMainThreadDispatcher
    {
        public object Gate { get; } = new();

        public void Post(Action action)
        {
            lock (Gate)
            {
                action();
            }
        }
    }
}
