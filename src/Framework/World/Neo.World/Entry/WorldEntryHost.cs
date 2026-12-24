using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Characters;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 존 서버 쪽 입장 · 퇴장 (§6 · §8.4, M3): 티켓 소비 · 월드 세션 잠금 · 중복 접속 kick · 제재 kick · 재접속 유예 · 존 이동.
/// 디렉터리에 이 서버를 올리고(임대 갱신) 서버 간 메시지를 받는다. <c>AddNeoWorld(...).AddZones().AddEntry()</c>.
/// <para>
/// 한 사용자에 대한 입장 · kick · 끊김 · 이동은 사용자별 잠금(줄 세움)으로 하나씩 처리한다. 존 안의 일은 존 틱이 한다 (입력 큐).
/// </para>
/// </summary>
public sealed partial class WorldEntryHost : IHostedService, IAsyncDisposable
{
    private readonly WorldOptions _world;
    private readonly WorldEntryOptions _options;
    private readonly WorldZones _zones;
    private readonly IWorldDirectory _directory;
    private readonly IWorldTicketStore _tickets;
    private readonly IWorldSessionStore _sessions;
    private readonly IWorldBus _bus;
    private readonly WorldPlacement _placement;
    private readonly WorldEntryService _entry;
    private readonly TimeProvider _time;
    private readonly ILogger<WorldEntryHost> _logger;
    private readonly WorldPersistence? _persistence;
    private readonly Neo.World.Party.IWorldPartyStore? _partyStore;
    private readonly Neo.World.Guild.IWorldGuildStore? _guildStore;
    private readonly ConcurrentDictionary<string, WorldPlayer> _players = new();
    private readonly ConcurrentDictionary<WorldPlayer, byte> _expiring = new();
    private readonly ConcurrentDictionary<long, WorldPlayer> _bySession = new();
    private readonly ConcurrentDictionary<long, byte> _entering = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _acks = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _whispers = new();
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly WorldUserRouter _router;
    private readonly SemaphoreSlim _nudge = new(0, 1);
    private readonly Channel<(long SessionId, ZoneExit Exit, ushort Channel)> _transfers = Channel.CreateUnbounded<(long, ZoneExit, ushort)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stopping = new();
    private IAsyncDisposable? _subscription;
    private Task? _housekeeping;
    private Task? _transferLoop;
    private volatile bool _crashed;

    public WorldEntryHost(
        IOptions<WorldOptions> options,
        WorldZones zones,
        IWorldDirectory directory,
        IWorldTicketStore tickets,
        IWorldSessionStore sessions,
        IWorldBus bus,
        WorldPlacement placement,
        WorldEntryService entry,
        TimeProvider time,
        ILogger<WorldEntryHost> logger,
        WorldPersistence? persistence = null,
        Neo.World.Party.IWorldPartyStore? parties = null,
        IWorldInstanceStore? instances = null,
        Neo.World.Guild.IWorldGuildStore? guilds = null,
        Neo.World.Mail.IWorldMailService? mail = null,
        Neo.World.Auction.IWorldAuctionService? auctions = null,
        Neo.World.Chat.IChatFilter? chatFilter = null,
        IWorldBorderBus? borders = null)
    {
        _borderBus = borders;
        _mail = mail;
        _auctions = auctions;
        _chatFilter = chatFilter;
        _persistence = persistence;
        _guildStore = guilds;
        _partyStore = parties;
        _instanceStore = instances;
        _world = options.Value;
        _options = _world.Entry;
        _options.Validate();
        _world.Party.Validate();
        _world.Guild.Validate();
        _world.Instances.Validate();
        _world.Trade.Validate();
        _world.Quests.Validate(_world.Combat);
        _zones = zones;
        _directory = directory;
        _tickets = tickets;
        _sessions = sessions;
        _bus = bus;
        _placement = placement;
        _entry = entry;
        _time = time;
        _logger = logger;
        ServerId = string.IsNullOrWhiteSpace(_options.ServerId) ? $"{Environment.MachineName}-{Environment.ProcessId}" : _options.ServerId;
        _zones.ExitReached += (_, sessionId, exit) => _transfers.Writer.TryWrite((sessionId, exit, 0));
        _zones.GoldPicked += OnGoldPicked;
        _zones.MonsterKilled += OnMonsterKilled;
        _router = new WorldUserRouter(bus, sessions, ServerId, logger);
        _partyVersions = new WorldVersionMap(time);
        _guildVersions = new WorldVersionMap(time);
        InitializeBorders();
    }

    /// <summary>디렉터리 · 티켓 · 세션 잠금에서 이 서버를 가리키는 ID.</summary>
    public string ServerId { get; }

    /// <summary>이 서버에 있는 월드 세션 수 (끊긴 채 유예 중 포함).</summary>
    public int PlayerCount => _players.Count;

    /// <summary>이 서버에 이 사용자가 있는지 · 끊긴 채 유예 중인지.</summary>
    public bool TryGetPlayer(string userId, out bool detached)
    {
        var found = _players.TryGetValue(userId, out var player);
        detached = found && player!.DetachedUntil is not null;
        return found;
    }

    /// <summary>이 서버에 있는 사용자의 캐릭터 (저장을 켰을 때 — <c>AddPersistence</c>). 게임 코드는 <see cref="WorldCharacterState.Update"/> 로 바꾼다.</summary>
    public bool TryGetCharacter(string userId, out WorldCharacterState character)
    {
        character = null!;
        if (_players.TryGetValue(userId, out var player) && player.Character is { } state)
        {
            character = state;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 플레이어가 골드를 주웠다 (<see cref="Zones.ZoneDefinition.GoldPickups"/>): 사용자 ID, 양. <b>존 틱 스레드에서</b> 불린다 — 오래 걸리는 일은 하지 않는다.
    /// 저장을 켰으면(<c>AddPersistence</c>) 이 이벤트 전에 캐릭터의 골드로 모아 둔다 (<see cref="IWorldEconomy.AddGold"/> — 원장 반영은 묶어서).
    /// </summary>
    public event Action<string, int>? GoldPicked;

    private void OnGoldPicked(Zone zone, long sessionId, int amount)
    {
        if (!_bySession.TryGetValue(sessionId, out var player))
        {
            return;
        }

        if (_persistence is not null && player.Character is { } character)
        {
            _persistence.Economy.AddGold(character.CharacterId, amount);
            Interlocked.Add(ref player.GoldEarned, amount);
        }

        GoldPicked?.Invoke(player.UserId, amount);
    }

    /// <summary>저장 · 원장 (<c>AddPersistence</c> 를 안 했으면 null).</summary>
    public WorldPersistence? Persistence => _persistence;

    /// <summary>
    /// <b>테스트 전용</b>: 프로세스가 죽은 것처럼 멈춘다 — 저장 · 골드 반영 · 잠금 해제 · 디렉터리 정리를 하지 않는다 (임대가 끝나야 풀린다).
    /// </summary>
    internal void SimulateCrash()
    {
        _crashed = true;
        _persistence?.Abandon();
        _stopping.Cancel();
        _transfers.Writer.TryComplete();
        _ = _subscription?.DisposeAsync().AsTask();
        _ = StopBordersAsync();
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _persistence?.Start(ServerId);
        _subscription = await _bus.SubscribeAsync(ServerId, OnBusMessageAsync, cancellationToken).ConfigureAwait(false);
        await SubscribeBordersAsync(cancellationToken).ConfigureAwait(false);
        await RegisterAsync(cancellationToken).ConfigureAwait(false);
        _housekeeping = Task.Run(() => HousekeepingAsync(_stopping.Token), CancellationToken.None);
        _transferLoop = Task.Run(() => TransferLoopAsync(_stopping.Token), CancellationToken.None);
        if (_places.Count > 0)
        {
            _borderLoop = Task.Run(() => BorderLoopAsync(_stopping.Token), CancellationToken.None);
        }

        if (_partyStore is not null)
        {
            _vitalsLoop = Task.Run(() => PartyVitalsLoopAsync(_stopping.Token), CancellationToken.None);
        }

        if (TradeEnabled)
        {
            _tradeLoop = Task.Run(() => TradeLoopAsync(_stopping.Token), CancellationToken.None);
        }

        if (MailEnabled)
        {
            _mailLoop = Task.Run(() => MailLoopAsync(_stopping.Token), CancellationToken.None);
        }

        if (AuctionEnabled)
        {
            _auctionLoop = Task.Run(() => AuctionLoopAsync(_stopping.Token), CancellationToken.None);
        }

        _logger.LogInformation("존 서버 {Server} 디렉터리 등록 ({Host}:{Port}{Tls}, 맵 {Maps})", ServerId, Info().Host, Info().TcpPort, _world.TcpUsesTls ? " TLS" : "", string.Join(",", _zones.Maps));
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _transfers.Writer.TryComplete();
        await Task.WhenAll(new[] { _housekeeping, _transferLoop, _vitalsLoop, _tradeLoop, _mailLoop, _auctionLoop, _borderLoop }.Where(t => t is not null).Select(t => t!.ContinueWith(_ => { }, TaskScheduler.Default))).ConfigureAwait(false);
        if (_crashed)
        {
            return;
        }

        if (_subscription is not null)
        {
            await _subscription.DisposeAsync().ConfigureAwait(false);
        }

        await StopBordersAsync().ConfigureAwait(false);

        // 정상 종료: 모두 저장하고 골드를 반영한 뒤 잠금을 푼다
        if (_persistence is not null)
        {
            foreach (var player in _players.Values)
            {
                try
                {
                    if (player.Character is { } character)
                    {
                        if (await _zones.LeaveAsync(player.Session.Id).WaitAsync(TimeSpan.FromSeconds(2), _time).ConfigureAwait(false) is { } at)
                        {
                            character.Close(at.Zone.MapId, at.X, at.Z);
                        }
                        else
                        {
                            character.Close();
                        }

                        await _persistence.LeaveAsync(character).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "종료 저장 실패: {UserId}", player.UserId);
                }
            }

            await _persistence.StopAsync().ConfigureAwait(false);
        }

        try
        {
            await _directory.RemoveAsync(ServerId, cancellationToken).ConfigureAwait(false);
            foreach (var player in _players.Values)
            {
                await _sessions.ReleaseAsync(player.UserId, ServerId, player.SessionToken, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "존 서버 {Server} 종료 정리 실패 (임대가 끝나면 풀린다)", ServerId);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_stopping.IsCancellationRequested)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }

        _stopping.Dispose();
    }

    // ── 입장 ──────────────────────────────────────────────────

    /// <summary>
    /// <c>Enter{ticket}</c> 처리 (I/O 스레드에서 불러 기다리지 않는다): 티켓 소비 → 서버 확인 → 유예 중 캐릭터면 다시 붙이기,
    /// 아니면 월드 세션 잠금(다른 곳에 있으면 kick 하고 정리 응답을 기다림) → 존 입장. 실패는 EnterResult 코드로.
    /// </summary>
    public async Task EnterAsync(IWorldSession session, string token)
    {
        if (_bySession.ContainsKey(session.Id) || !_entering.TryAdd(session.Id, 0))
        {
            Reject(session, EnterResultCodes.AlreadyInZone);
            return;
        }

        try
        {
            var ticket = await _tickets.ConsumeAsync(token).ConfigureAwait(false);
            if (ticket is null)
            {
                Reject(session, EnterResultCodes.InvalidTicket);
                return;
            }

            if (ticket.ServerId != ServerId)
            {
                _logger.LogWarning("다른 서버({Expected})의 티켓으로 {Server} 에 입장 시도: {UserId}", ticket.ServerId, ServerId, ticket.UserId);
                Reject(session, EnterResultCodes.WrongServer);
                return;
            }

            if (ticket.CrossingId is not null)
            {
                await ParkAsync(session, ticket).ConfigureAwait(false); // 심리스 경계 — 넘어올 때까지 기다린다
                return;
            }

            var gate = Gate(ticket.UserId);
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var code = await AdmitAsync(session, ticket).ConfigureAwait(false);
                if (code != EnterResultCodes.Ok)
                {
                    Reject(session, code);
                }
            }
            finally
            {
                gate.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "입장 처리 실패 (세션 {Session})", session.Id);
            Reject(session, EnterResultCodes.Busy);
        }
        finally
        {
            _entering.TryRemove(session.Id, out _);
        }
    }

    private async Task<byte> AdmitAsync(IWorldSession session, WorldTicket ticket)
    {
        if (!session.IsConnected)
        {
            return EnterResultCodes.Busy;
        }

        if (_players.TryGetValue(ticket.UserId, out var existing))
        {
            if (existing.DetachedUntil is not null && existing.CharacterId == ticket.CharacterId)
            {
                // 재접속 유예 안 — 같은 캐릭터에 새 세션을 붙인다 (존이 EnterResult · ZoneInfo 를 다시 보낸다)
                var old = existing.Session;
                if (await _zones.ReattachAsync(old.Id, session).ConfigureAwait(false))
                {
                    _bySession.TryRemove(old.Id, out _);
                    existing.Session = session;
                    existing.DetachedUntil = null;
                    _bySession[session.Id] = existing;
                    await _sessions.ReplaceAsync(existing.Lease(ServerId), ServerId, existing.SessionToken, _options.SessionLease).ConfigureAwait(false);
                    _logger.LogInformation("재접속: {UserId} 존 {Zone} (서버 {Server})", existing.UserId, existing.Zone, ServerId);
                    if (existing.Character is { } character)
                    {
                        SendProgress(existing, character, 0); // 새 세션에 레벨 · 능력치 · 가방을 다시
                        ApplyStats(existing);
                        SendInventory(existing);
                        SendQuests(existing);
                        SendStorageCatalog(existing);
                        await SendMarketCatalogsAsync(existing).ConfigureAwait(false);
                    }

                    _ = LoadPartyAsync(existing); // 새 세션에 파티를 다시
                    _ = LoadGuildAsync(existing, announce: false);

                    return EnterResultCodes.Ok;
                }
            }

            // 이 서버에 이미 있다 — 이전 세션을 정리한다
            await KickLocalAsync(existing, WorldKickReasons.Duplicate).ConfigureAwait(false);
        }

        var player = new WorldPlayer(ticket.UserId, ticket.CharacterId, Guid.NewGuid().ToString("N"), session, ticket.Zone) { Name = ticket.CharacterName };
        RememberInstance(ticket.Zone, ticket.InstanceOwner);
        var lease = player.Lease(ServerId);
        float? spawnX = ticket.X, spawnZ = ticket.Z;
        var holder = await _sessions.TryAcquireAsync(lease, _options.SessionLease).ConfigureAwait(false);
        if (holder is not null)
        {
            if (holder.ServerId == ServerId)
            {
                // 이 서버로 옮겨 오는 중이던 잠금(존 이동) 또는 이 서버에 남은 잠금 — 가져온다
                if (!await _sessions.ReplaceAsync(lease, holder.ServerId, holder.SessionId, _options.SessionLease).ConfigureAwait(false))
                {
                    return EnterResultCodes.Busy;
                }
            }
            else
            {
                // 다른 서버에 있다 — 그 서버가 저장 · 퇴장하고 잠금을 풀 때까지 기다린 뒤 들인다 (아이템 복사 방지)
                var acked = await KickRemoteAsync(holder.ServerId, ticket.UserId, WorldKickReasons.Duplicate).ConfigureAwait(false);
                holder = await _sessions.TryAcquireAsync(lease, _options.SessionLease).ConfigureAwait(false);
                if (holder is not null)
                {
                    _logger.LogWarning("중복 접속 정리 실패: {UserId} 는 아직 서버 {Holder} 에 있다 (응답 {Acked}) — Busy", ticket.UserId, holder.ServerId, acked);
                    return EnterResultCodes.Busy;
                }
            }
        }

        if (_persistence is not null)
        {
            // 이전 접속(이 서버 · 다른 서버)이 저장을 마친 뒤라 마지막 저장본을 읽는다
            WorldCharacterState? character;
            try
            {
                character = await _persistence.LoadAsync(ticket.UserId, ticket.CharacterId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "캐릭터 읽기 실패: {UserId} {Character}", ticket.UserId, ticket.CharacterId);
                character = null;
            }

            if (character is null)
            {
                await _sessions.ReleaseAsync(ticket.UserId, ServerId, player.SessionToken).ConfigureAwait(false);
                return EnterResultCodes.CharacterUnavailable;
            }

            player.Character = character;
            if (spawnX is null && character.MapId == ticket.MapId && character.X >= 0 && character.Z >= 0)
            {
                (spawnX, spawnZ) = (character.X, character.Z);
            }
        }

        if (!_zones.TryJoin(session, ticket.Zone, spawnX, spawnZ))
        {
            await _sessions.ReleaseAsync(ticket.UserId, ServerId, player.SessionToken).ConfigureAwait(false);
            return EnterResultCodes.UnknownZone;
        }

        Welcome(player);
        _logger.LogInformation("입장: {UserId} 캐릭터 {Character} 존 {Zone} (서버 {Server})", player.UserId, player.CharacterId, player.Zone, ServerId);
        return EnterResultCodes.Ok;
    }

    /// <summary>존에 넣은 플레이어를 등록하고 나머지(능력치 · 가방 · 파티 · 길드)를 읽는다.</summary>
    private void Welcome(WorldPlayer player)
    {
        _players[player.UserId] = player;
        _bySession[player.Session.Id] = player;
        ApplyStats(player);              // 레벨 · 낀 장비 (가방을 읽으면 갖고 있는 것만으로 다시)
        _ = LoadBagAsync(player);
        _ = LoadPartyAsync(player);
        _ = LoadGuildAsync(player, announce: true);
        Nudge();
    }

    private static void Reject(IWorldSession session, byte code)
    {
        session.Send(new EnterResult { Ok = false, Code = code });
        session.Flush();
    }

    // ── 끊김 · 재접속 유예 ────────────────────────────────────

    /// <summary>연결이 끊겼다 (I/O 스레드). 이 서버가 맡은 세션이면 true — 캐릭터는 유예 동안 남긴다.</summary>
    public bool OnDisconnected(IWorldSession session)
    {
        if (ForgetParked(session))
        {
            return true;
        }

        if (!_bySession.TryGetValue(session.Id, out var player) || player.Session != session)
        {
            return false;
        }

        LeaveTrade(player); // 끊기면 거래는 닫는다 (재접속 유예와 상관없이)
        _ = DetachAsync(player, session);
        return true;
    }

    private async Task DetachAsync(WorldPlayer player, IWorldSession session)
    {
        var gate = Gate(player.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (player.Session != session || !_players.TryGetValue(player.UserId, out var current) || current != player)
            {
                return; // 이미 kick · 이동 · 재접속으로 바뀌었다
            }

            if (player.HandingOver)
            {
                return; // 다른 서버로 넘어가는 중 — 넘기기가 마무리한다
            }

            CancelCrossing(player, tellClient: false);

            if (_options.ReconnectGrace <= TimeSpan.Zero)
            {
                await RemoveAsync(player, logout: true).ConfigureAwait(false);
                return;
            }

            var placeholder = SessionRef.NewDetached();
            if (!await _zones.ReattachAsync(session.Id, placeholder).ConfigureAwait(false))
            {
                await RemoveAsync(player, logout: true).ConfigureAwait(false);
                return;
            }

            _bySession.TryRemove(session.Id, out _);
            _bySession[placeholder.Id] = player;
            player.Session = placeholder;
            player.DetachedUntil = _time.GetUtcNow() + _options.ReconnectGrace;
            await _sessions.ReplaceAsync(player.Lease(ServerId), ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false);
            _logger.LogInformation("끊김: {UserId} 캐릭터를 {Grace}초 동안 남긴다", player.UserId, _options.ReconnectGrace.TotalSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "끊김 처리 실패: {UserId}", player.UserId);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 월드에서 내보낸다: 존 퇴장 → 저장 · 골드 반영(기다림) → 잠금 해제. 사용자 잠금 안에서.
    /// <paramref name="logout"/> 이면(유예 끝 · 제재 — 다른 곳에 다시 들어오는 중복 접속이 아님) 파티도 떠난다.
    /// </summary>
    private async Task RemoveAsync(WorldPlayer player, bool logout = false)
    {
        LeaveTrade(player);
        CancelCrossing(player, tellClient: false);
        _players.TryRemove(new KeyValuePair<string, WorldPlayer>(player.UserId, player));
        _bySession.TryRemove(player.Session.Id, out _);
        var at = await _zones.LeaveAsync(player.Session.Id).ConfigureAwait(false);
        await SaveOnLeaveAsync(player, at).ConfigureAwait(false);
        await _sessions.ReleaseAsync(player.UserId, ServerId, player.SessionToken).ConfigureAwait(false);
        Nudge();
        if (logout)
        {
            _ = LeavePartyOnLogoutAsync(player);
            _ = GuildLogoutAsync(player);
        }
    }

    /// <summary>퇴장 저장 — 잠금을 풀거나 넘기기 전에 (다음 서버가 저장본을 읽는다).</summary>
    private async Task SaveOnLeaveAsync(WorldPlayer player, ZonePosition? at, int? mapId = null, float? x = null, float? z = null)
    {
        if (_persistence is null || player.Character is not { } character)
        {
            return;
        }

        // 닫는다: 이 뒤로 주기 저장(SaveDirtyAsync — 위치를 묻는 동안 이 퇴장이 끼어들 수 있다)이 옛 위치를 적거나 다시 쓰지 않는다.
        // 그러지 않으면 잠금을 넘긴 뒤 옛 맵 위치로 한 번 더 써서, 다음 서버의 저장이 버전 충돌로 막히고 다음 접속이 옛 맵으로 간다.
        if (mapId is { } map)
        {
            var (savedMap, savedX, savedZ) = Persisted(map, x ?? -1, z ?? -1);
            character.Close(savedMap, savedX, savedZ); // 존 이동: 도착 맵 · 위치로 저장 (인스턴스 전용 맵이면 돌아갈 곳)
        }
        else if (at is { } position)
        {
            var (savedMap, savedX, savedZ) = Persisted(position.Zone.MapId, position.X, position.Z);
            character.Close(savedMap, savedX, savedZ);
        }
        else
        {
            character.Close();
        }

        if (!await _persistence.LeaveAsync(character).ConfigureAwait(false))
        {
            _logger.LogWarning("퇴장 저장 · 골드 반영을 끝내지 못했다: {UserId} {Character}", player.UserId, character.CharacterId);
        }
    }

    // ── kick (중복 접속 · 제재) ──────────────────────────────

    /// <summary>이 서버의 세션을 정리한다: Kicked → 존에서 퇴장(저장) → 끊기 → 잠금 풀기. 사용자 잠금 안에서.</summary>
    private async Task KickLocalAsync(WorldPlayer player, string reason)
    {
        var session = player.Session;
        if (session.IsConnected)
        {
            session.Send(new Kicked { Reason = reason });
        }

        await RemoveAsync(player, logout: reason == WorldKickReasons.Sanctioned).ConfigureAwait(false);
        session.Close(reason == WorldKickReasons.Sanctioned ? WorldDisconnectReason.Sanctioned : WorldDisconnectReason.Duplicate);
        _logger.LogInformation("kick: {UserId} ({Reason}, 서버 {Server})", player.UserId, reason, ServerId);
    }

    /// <summary>다른 서버에 kick 을 보내고 정리 응답을 기다린다 (<see cref="WorldEntryOptions.KickTimeout"/>).</summary>
    private async Task<bool> KickRemoteAsync(string serverId, string userId, string reason)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _acks[requestId] = ack;
        try
        {
            await _bus.PublishAsync(serverId, new WorldBusMessage { Kind = WorldBusMessageKind.Kick, UserId = userId, Reason = reason, RequestId = requestId, ReplyTo = ServerId }).ConfigureAwait(false);
            return await ack.Task.WaitAsync(_options.KickTimeout, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            _acks.TryRemove(requestId, out _);
        }
    }

    // ── 채팅 ──────────────────────────────────────────────────

    /// <summary>이 세션 캐릭터의 채팅 이름 (캐릭터 이름, 저장을 끄면 캐릭터 ID). 입장 티켓으로 들어온 세션이 아니면 null.</summary>
    public string? ChatNameOf(long sessionId) => _bySession.TryGetValue(sessionId, out var player) ? player.ChatName : null;

    /// <summary>
    /// 귓속말: 이 서버에 있으면 바로 전하고, 없으면 모든 존 서버에 묻는다 (백플레인 메시지 — 받은 서버가 전하고 WhisperAck).
    /// 받은 사람의 정확한 이름을, 아무도 없으면(접속 안 함 · 재접속 유예 중 · 시간 초과) null 을 돌려준다.
    /// </summary>
    public async Task<string?> WhisperAsync(string from, string to, string text, TimeSpan timeout)
    {
        if (DeliverWhisper(from, to, text) is { } local)
        {
            return local;
        }

        var requestId = Guid.NewGuid().ToString("N");
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _whispers[requestId] = reply;
        try
        {
            await _bus.PublishAsync(null, new WorldBusMessage { Kind = WorldBusMessageKind.Whisper, RequestId = requestId, ReplyTo = ServerId, From = from, To = to, Text = text }).ConfigureAwait(false);
            return await reply.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _whispers.TryRemove(requestId, out _);
        }
    }

    /// <summary>이 서버에 접속해 있는(유예 중이 아닌) 그 이름의 캐릭터에게 전한다. 이름은 대소문자를 가리지 않는다 (드문 일이라 목록을 훑는다).</summary>
    private string? DeliverWhisper(string from, string to, string text)
    {
        foreach (var player in _players.Values)
        {
            if (player.DetachedUntil is null && string.Equals(player.ChatName, to, StringComparison.OrdinalIgnoreCase))
            {
                Neo.World.Chat.WorldChat.Deliver(player.Session, Neo.World.Chat.ChatChannels.Whisper, 0, from, player.ChatName, text);
                return player.ChatName;
            }
        }

        return null;
    }

    /// <summary>
    /// 서버 간 메시지 (온 차례대로 하나씩). 짧은 것은 그 자리에서 — 파티 · 길드 소식의 차례가 지켜진다.
    /// 저장 · DB · 다른 서버의 답을 기다리는 것은 따로 돌린다 (그동안 답(Ack)을 못 받으면 서로 기다리다 시간 초과가 난다).
    /// </summary>
    private Task OnBusMessageAsync(WorldBusMessage message)
    {
        if (message.Kind is WorldBusMessageKind.Kick or WorldBusMessageKind.PartyInvite or WorldBusMessageKind.GuildInvite or WorldBusMessageKind.MailArrived
            or WorldBusMessageKind.BorderOpen or WorldBusMessageKind.BorderHandOff)
        {
            _ = Task.Run(() => HandleBusMessageAsync(message));
            return Task.CompletedTask;
        }

        return HandleBusMessageAsync(message);
    }

    private async Task HandleBusMessageAsync(WorldBusMessage message)
    {
        try
        {
            switch (message.Kind)
            {
                case WorldBusMessageKind.Whisper:
                    // 보낸 서버는 이미 자기 목록을 봤다
                    if (message.ReplyTo != ServerId && DeliverWhisper(message.From, message.To, message.Text) is { } to && !string.IsNullOrEmpty(message.ReplyTo))
                    {
                        await _bus.PublishAsync(message.ReplyTo, new WorldBusMessage { Kind = WorldBusMessageKind.WhisperAck, RequestId = message.RequestId, To = to }).ConfigureAwait(false);
                    }

                    break;

                case WorldBusMessageKind.WhisperAck:
                    if (_whispers.TryGetValue(message.RequestId, out var whisper))
                    {
                        whisper.TrySetResult(message.To);
                    }

                    break;

                case WorldBusMessageKind.KickAck:
                    if (_acks.TryGetValue(message.RequestId, out var ack))
                    {
                        ack.TrySetResult(true);
                    }

                    break;

                case >= WorldBusMessageKind.PartyInvite and <= WorldBusMessageKind.PartyNotice:
                    await OnPartyBusMessageAsync(message).ConfigureAwait(false);
                    break;

                case >= WorldBusMessageKind.GuildInvite and <= WorldBusMessageKind.GuildNotice:
                    await OnGuildBusMessageAsync(message).ConfigureAwait(false);
                    break;

                case >= WorldBusMessageKind.BorderOpen and <= WorldBusMessageKind.BorderHandOffAck:
                    await OnBorderBusMessageAsync(message).ConfigureAwait(false);
                    break;

                case WorldBusMessageKind.MailArrived:
                    await OnMailArrivedAsync(message).ConfigureAwait(false);
                    break;

                case WorldBusMessageKind.Kick:
                    var gate = Gate(message.UserId);
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (_players.TryGetValue(message.UserId, out var player))
                        {
                            await KickLocalAsync(player, message.Reason).ConfigureAwait(false);
                        }
                        else
                        {
                            // 이 서버로 옮겨 오던 잠금(아직 아무도 안 들어옴)이면 푼다
                            await _sessions.ReleaseAsync(message.UserId, ServerId, null).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        gate.Release();
                    }

                    if (!string.IsNullOrEmpty(message.ReplyTo))
                    {
                        await _bus.PublishAsync(message.ReplyTo, new WorldBusMessage { Kind = WorldBusMessageKind.KickAck, UserId = message.UserId, RequestId = message.RequestId }).ConfigureAwait(false);
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "서버 간 메시지 처리 실패: {Kind} {UserId}", message.Kind, message.UserId);
        }
    }

    // ── 존 이동 ───────────────────────────────────────────────

    private async Task TransferLoopAsync(CancellationToken stopping)
    {
        try
        {
            await foreach (var (sessionId, exit, channel) in _transfers.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
            {
                try
                {
                    await TransferAsync(sessionId, exit, channel).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "존 이동 실패 (세션 {Session} → 맵 {Map})", sessionId, exit.TargetMapId);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// 출구에 들어간 플레이어를 옮긴다: 대상 맵을 배치해 같은 서버면 메모리 이동(존 퇴장 → 입장),
    /// 다른 서버면 티켓을 발급하고 세션 잠금을 그 서버로 넘긴 뒤 <c>Transfer</c> 를 보내고 끊는다 (클라이언트가 다시 붙는다).
    /// </summary>
    /// <param name="sessionId">세션.</param>
    /// <param name="exit">출구 (대상 맵 · 도착 위치).</param>
    /// <param name="channel">0 이 아니면 그 채널로 (심리스 경계의 이웃). 못 가면 제자리(맵 끝)로 되돌린다.</param>
    private async Task TransferAsync(long sessionId, ZoneExit exit, ushort channel = 0)
    {
        if (!_bySession.TryGetValue(sessionId, out var player))
        {
            return;
        }

        var gate = Gate(player.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var session = player.Session;
            if (session.Id != sessionId || player.HandingOver || !_players.TryGetValue(player.UserId, out var current) || current != player)
            {
                return;
            }

            CancelCrossing(player, tellClient: true);
            LeaveTrade(player); // 출구에 들어가면 (같은 서버 · 다른 서버 · 되돌려져도) 거래는 닫는다

            (ZoneId Zone, WorldServerInfo Server)? placed;
            string? owner = null;
            if (exit.Instance != ZoneInstanceMode.None)
            {
                byte rejected = 0;
                var instance = await PlaceInstanceAsync(player, exit, code => rejected = code).ConfigureAwait(false);
                if (instance is not { } chosen)
                {
                    // 입장 규칙에 걸렸다 — 출구 바로 바깥으로 되돌리고 알린다
                    var here = await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
                    var (backX, backZ) = here is { } h ? Outside(exit, h.X, h.Z) : (-1f, -1f);
                    _zones.TryJoin(session, player.Zone, here is null ? null : backX, here is null ? null : (float?)backZ);
                    ApplyStats(player);
                    ApplyParty(player);
                    SendPartyResult(player, Neo.World.Party.PartyActions.Instance, rejected, "");
                    return;
                }

                placed = (chosen.Zone, chosen.Server);
                owner = chosen.Owner;
            }
            else if (channel != 0)
            {
                var neighbor = new ZoneId(exit.TargetMapId, channel);
                placed = await _placement.PlaceChannelAsync(neighbor, ServerId).ConfigureAwait(false) is { } host ? (neighbor, host) : null;
            }
            else
            {
                placed = await _placement.PlaceAsync(exit.TargetMapId).ConfigureAwait(false);
            }

            if (placed is not { } target)
            {
                // 갈 곳이 없다 — 지금 존의 입장 위치로 되돌린다
                _logger.LogWarning("존 이동: 맵 {Map} 을 띄울 서버가 없다 — {UserId} 를 제자리로", exit.TargetMapId, player.UserId);
                var stay = await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
                _zones.TryJoin(session, player.Zone, channel != 0 ? stay?.X : null, channel != 0 ? stay?.Z : null);
                ApplyStats(player);
                ApplyParty(player);
                return;
            }

            if (target.Server.ServerId == ServerId)
            {
                await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
                if (!_zones.TryJoin(session, target.Zone, exit.TargetX, exit.TargetZ))
                {
                    _zones.TryJoin(session, player.Zone);
                    ApplyStats(player);
                    ApplyParty(player);
                    return;
                }

                player.Zone = target.Zone;
                RememberInstance(target.Zone, owner);
                ApplyStats(player);
                ApplyParty(player);
                var (savedMap, savedX, savedZ) = Persisted(target.Zone.MapId, exit.TargetX ?? -1, exit.TargetZ ?? -1);
                player.Character?.SetPosition(savedMap, savedX, savedZ);
                await _sessions.ReplaceAsync(player.Lease(ServerId), ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false);
                Nudge();
                _logger.LogInformation("존 이동 (같은 서버): {UserId} → {Zone}", player.UserId, target.Zone);
                return;
            }

            var grant = await _entry.IssueAsync(player.UserId, player.CharacterId, target.Zone, target.Server, exit.TargetX, exit.TargetZ, characterName: player.ChatName, instanceOwner: owner).ConfigureAwait(false);

            // 저장을 마친 뒤 잠금을 넘기고 Transfer 를 보낸다 — 대상 서버는 이 저장본을 읽는다
            _players.TryRemove(new KeyValuePair<string, WorldPlayer>(player.UserId, player));
            _bySession.TryRemove(sessionId, out _);
            var at = await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
            await SaveOnLeaveAsync(player, at, target.Zone.MapId, exit.TargetX, exit.TargetZ).ConfigureAwait(false);

            var handOver = new WorldSessionLease
            {
                UserId = player.UserId,
                ServerId = target.Server.ServerId,
                SessionId = "", // 그 서버의 첫 입장이 가져간다
                CharacterId = player.CharacterId,
                MapId = target.Zone.MapId,
                Channel = target.Zone.Channel,
                Instance = target.Zone.Instance,
            };
            await _sessions.ReplaceAsync(handOver, ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false);
            session.Send(new Transfer
            {
                Host = grant.Host,
                Port = (ushort)grant.Port,
                WsUrl = grant.WsUrl ?? "",
                Ticket = grant.Ticket,
                MapId = grant.MapId,
                Channel = grant.Channel,
                Instance = grant.Instance,
                Tls = grant.Tls,
            });
            session.Close(WorldDisconnectReason.Transferred);
            Nudge();
            _logger.LogInformation("존 이동 (다른 서버): {UserId} → {Zone} @ {Server}", player.UserId, target.Zone, target.Server.ServerId);
        }
        finally
        {
            gate.Release();
        }
    }

    // ── 디렉터리 · 임대 ───────────────────────────────────────

    private void Nudge()
    {
        if (_nudge.CurrentCount == 0)
        {
            try
            {
                _nudge.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    private WorldServerInfo Info()
    {
        var host = !string.IsNullOrWhiteSpace(_options.PublicHost) ? _options.PublicHost
            : _world.TcpAddress is "0.0.0.0" or "::" ? Environment.MachineName : _world.TcpAddress;
        return new WorldServerInfo
        {
            ServerId = ServerId,
            Host = host,
            TcpPort = _options.PublicTcpPort > 0 ? _options.PublicTcpPort : _world.TcpPort,
            TcpTls = _world.TcpUsesTls,
            WebSocketUrl = string.IsNullOrWhiteSpace(_options.PublicWebSocketUrl) ? null : _options.PublicWebSocketUrl,
            Maps = _zones.Maps,
            Sessions = _players.Count,
            TickHeadroom = _zones.TickHeadroom,
            Zones = _players.Values.GroupBy(p => p.Zone).ToDictionary(g => g.Key.ToString(), g => g.Count()),
        };
    }

    private Task RegisterAsync(CancellationToken cancellationToken) => _directory.RegisterAsync(Info(), _options.ServerLease, cancellationToken);

    private async Task HousekeepingAsync(CancellationToken stopping)
    {
        var lastRefresh = _time.GetUtcNow();
        var lastSave = lastRefresh;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await _nudge.WaitAsync(_options.RefreshInterval, stopping).ConfigureAwait(false);
                await RegisterAsync(stopping).ConfigureAwait(false);

                var now = _time.GetUtcNow();
                await InstanceHousekeepingAsync(now).ConfigureAwait(false);
                RetryNeighbors();
                SweepParties();
                SweepGuilds();
                if (_persistence is not null && now - lastSave >= _persistence.Options.SaveInterval)
                {
                    lastSave = now;
                    await SaveDirtyAsync().ConfigureAwait(false);
                }

                // 유예가 끝난 플레이어는 뒤에서 한꺼번에 내보낸다 — 퇴장 저장(DB)을 하나씩 기다리면 많이 몰릴 때(서버 재시작 · 봇 종료)
                // 이 루프가 몇 분씩 멈춰 디렉터리 · 세션 임대가 끝난다 (새 입장 no_server, 남은 세션은 임대를 잃고 kick)
                foreach (var expired in _players.Values.Where(p => p.DetachedUntil is { } until && until <= now).ToList())
                {
                    ExpireInBackground(expired);
                }

                if (now - lastRefresh >= _options.RefreshInterval / 2)
                {
                    lastRefresh = now;
                    var leases = _players.Values.Select(p => p.Lease(ServerId)).ToList();
                    if (leases.Count > 0)
                    {
                        foreach (var lost in await _sessions.RefreshAsync(leases, _options.SessionLease, stopping).ConfigureAwait(false))
                        {
                            // 다른 곳이 잠금을 가져갔다 (임대가 끝났던 경우) — 이 서버의 세션은 내보낸다
                            if (_players.TryGetValue(lost, out var player))
                            {
                                await LostLeaseAsync(player).ConfigureAwait(false);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "존 서버 {Server} 디렉터리 · 임대 갱신 실패 — 다음 간격에 다시", ServerId);
            }
        }
    }

    /// <summary>
    /// 주기 저장: 존 틱에서 위치를 읽어 적고, 바뀐 캐릭터만 저장 대기열에 (쓰기는 저장 작업자가 — 틱 밖에서).
    /// 위치는 모든 플레이어에게 한꺼번에 묻는다 (존마다 다음 틱 한 번에 답한다 — 하나씩 기다리면 1,000명에 틱 1,000번, 그동안 디렉터리 · 임대 갱신이 밀려 임대가 끝난다).
    /// 답이 늦은 플레이어는 마지막으로 아는 위치로 저장한다 (예외로 갱신 루프를 끊지 않는다).
    /// </summary>
    private async Task SaveDirtyAsync()
    {
        var players = _players.Values.Where(p => p.Character is not null).ToList();
        var positions = players.Select(p => PositionOrNullAsync(p.Session.Id)).ToList();
        var results = await Task.WhenAll(positions).ConfigureAwait(false);
        var skipped = 0;
        for (var i = 0; i < players.Count; i++)
        {
            var character = players[i].Character!;
            // 위치를 묻는 동안 퇴장 · 존 이동한 캐릭터는 닫혀 있다 — 건너뛴다
            if (results[i] is { } at)
            {
                var (savedMap, savedX, savedZ) = Persisted(at.Zone.MapId, at.X, at.Z);
                if (!character.TrySetPosition(savedMap, savedX, savedZ))
                {
                    continue;
                }
            }

            if (!_persistence!.SaveInBackground(character))
            {
                skipped++;
            }
        }

        if (skipped > 0)
        {
            _persistence!.LogSkipped(skipped, players.Count);
        }
    }

    private async Task<ZonePosition?> PositionOrNullAsync(long sessionId)
    {
        try
        {
            return await _zones.GetPositionAsync(sessionId).WaitAsync(TimeSpan.FromSeconds(2), _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private void ExpireInBackground(WorldPlayer player)
    {
        if (!_expiring.TryAdd(player, 0))
        {
            return; // 이미 내보내는 중
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await ExpireAsync(player).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "재접속 유예 끝 처리 실패: {UserId}", player.UserId);
            }
            finally
            {
                _expiring.TryRemove(player, out _);
            }
        });
    }

    private async Task ExpireAsync(WorldPlayer player)
    {
        var gate = Gate(player.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (player.DetachedUntil is { } until && until <= _time.GetUtcNow() && _players.TryGetValue(player.UserId, out var current) && current == player)
            {
                await RemoveAsync(player, logout: true).ConfigureAwait(false);
                _logger.LogInformation("재접속 유예 끝: {UserId} 퇴장", player.UserId);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task LostLeaseAsync(WorldPlayer player)
    {
        var gate = Gate(player.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_players.TryGetValue(player.UserId, out var current) && current == player)
            {
                await KickLocalAsync(player, WorldKickReasons.Duplicate).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim Gate(string userId) => _gates[(StringComparer.Ordinal.GetHashCode(userId) & int.MaxValue) % _gates.Length];

    /// <summary>이 서버에 있는 월드 세션 하나.</summary>
    private sealed class WorldPlayer(string userId, string characterId, string sessionToken, IWorldSession session, ZoneId zone)
    {
        public string UserId { get; } = userId;

        public string CharacterId { get; } = characterId;

        /// <summary>세션 잠금의 세션 ID (재접속해도 같다).</summary>
        public string SessionToken { get; } = sessionToken;

        public IWorldSession Session { get; set; } = session;

        public ZoneId Zone { get; set; } = zone;

        /// <summary>읽어 온 캐릭터 (저장을 켰을 때).</summary>
        public WorldCharacterState? Character { get; set; }

        /// <summary>티켓에 실려 온 캐릭터 이름.</summary>
        public string? Name { get; init; }

        /// <summary>채팅에 쓰는 이름 — 읽어 온 캐릭터 · 티켓의 이름, 둘 다 없으면 캐릭터 ID.</summary>
        public string ChatName => Character?.Name ?? Name ?? CharacterId;

        /// <summary>끊긴 채 유예 중이면 끝나는 시각.</summary>
        public DateTimeOffset? DetachedUntil { get; set; }

        /// <summary>가방: 원장 아이템 코드 → 개수 (입장 뒤 원장을 읽으면 · 드롭이 반영되면). 읽기 전이면 null. <c>lock (player)</c>.</summary>
        public Dictionary<string, long>? Items { get; set; }

        /// <summary>입장 때 원장의 골드 · 그 뒤 이 서버에서 얻은 골드 (가방에 보이는 골드 = 둘의 합).</summary>
        public long WalletGold { get; set; }

        public long GoldEarned;

        private volatile string? _partyId;
        private volatile Neo.World.Zones.PartyLink? _link;

        /// <summary>파티 ID (없으면 null).</summary>
        public string? PartyId { get => _partyId; set => _partyId = value; }

        private volatile string? _guildId;

        /// <summary>길드 ID (없거나 아직 모르면 null, M9).</summary>
        public string? GuildId { get => _guildId; set => _guildId = value; }

        private int _storageNpc;

        /// <summary>열어 둔 계정 창고의 NPC (없으면 null, M9). 재접속 · 입장 때 닫힌다.</summary>
        public ushort? StorageNpc { get => Volatile.Read(ref _storageNpc) is var n and > 0 ? (ushort)n : null; set => Volatile.Write(ref _storageNpc, value ?? 0); }

        /// <summary>우편 · 경매 요청 줄 (M10): 마지막 요청이 끝나면 다음 것을 한다. <c>lock (MarketGate)</c>.</summary>
        public Lock MarketGate { get; } = new();

        public Task MarketTail { get; set; } = Task.CompletedTask;

        public int MarketPending;

        /// <summary>최근 1분에 보낸 우편의 시각 (줄 안에서만 쓴다).</summary>
        public Queue<DateTimeOffset> MailSends { get; } = new();

        /// <summary>열린 거래 (신청 · 창 · 주고받는 중, M8). <c>_tradeGate</c> 안에서 바꾼다.</summary>
        public TradeSession? Trade { get => _trade; set => _trade = value; }

        private volatile TradeSession? _trade;

        private volatile Crossing? _crossing;

        /// <summary>심리스 경계: 다른 서버의 이웃 존에 미리 붙는 중이면 (§13).</summary>
        public Crossing? Crossing { get => _crossing; set => _crossing = value; }

        private volatile bool _handingOver;

        /// <summary>이 서버의 존은 이미 놓았고 다른 서버에 넘기는 중.</summary>
        public bool HandingOver { get => _handingOver; set => _handingOver = value; }

        /// <summary>존과의 파티 연결 (파티가 있을 때).</summary>
        public Neo.World.Zones.PartyLink? Link { get => _link; set => _link = value; }

        public WorldSessionLease Lease(string serverId) => new()
        {
            UserId = UserId,
            ServerId = serverId,
            SessionId = SessionToken,
            CharacterId = CharacterId,
            MapId = Zone.MapId,
            Channel = Zone.Channel,
            Instance = Zone.Instance,
            Detached = DetachedUntil is not null,
        };
    }
}
