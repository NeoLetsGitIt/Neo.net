using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Characters;
using Neo.World.Party;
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
    private readonly WorldPlayers _registry;
    private readonly WorldFeature[] _features;
    private readonly WorldFeatureRegistry _handlers;
    private readonly WorldInventory _inventory;
    private readonly WorldPartyFeature _party;
    private readonly ConcurrentDictionary<string, WorldPlayer> _players;
    private readonly ConcurrentDictionary<long, WorldPlayer> _bySession;
    private readonly ConcurrentDictionary<WorldPlayer, byte> _expiring = new();
    private readonly ConcurrentDictionary<long, byte> _entering = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _acks = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _whispers = new();
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly WorldInstanceKeeper _instances;
    private readonly WorldServerLease _lease;
    private readonly WorldTransfers _transfers;
    private readonly CancellationTokenSource _stopping = new();
    private IAsyncDisposable? _subscription;
    private Task? _housekeeping;
    private Task? _transferLoop;
    private Task[] _featureLoops = [];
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
        WorldPlayers players,
        IEnumerable<WorldFeature> features,
        TimeProvider time,
        ILogger<WorldEntryHost> logger,
        WorldPersistence? persistence = null,
        IWorldInstanceStore? instances = null,
        IWorldBorderBus? borders = null)
    {
        _borderBus = borders;
        _persistence = persistence;
        _registry = players;
        _players = players.ByUser;
        _bySession = players.BySession;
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
        _features = [.. features];
        _inventory = Feature<WorldInventory>();
        _party = Feature<WorldPartyFeature>();
        _instances = new WorldInstanceKeeper(_world, players, placement, directory, _party, instances, logger);
        _lease = new WorldServerLease(_world, players, _instances, directory, sessions, persistence, time, logger, HousekeepAsync, ExpireInBackground, LostLeaseAsync);
        _transfers = new WorldTransfers(this, _lease, _instances, players, placement, entry, sessions, _options, logger);
        _zones.ExitReached += (_, sessionId, exit) => _transfers.Enqueue(sessionId, exit);
        _handlers = new WorldFeatureRegistry(players);
        foreach (var feature in _features)
        {
            feature.Register(_handlers);
        }

        InitializeBorders();
    }

    /// <summary>디렉터리 · 티켓 · 세션 잠금에서 이 서버를 가리키는 ID.</summary>
    public string ServerId => _registry.ServerId;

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
        _transfers.Stop();
        _ = _subscription?.DisposeAsync().AsTask();
        _ = StopBordersAsync();
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _persistence?.Start(ServerId);
        _subscription = await _bus.SubscribeAsync(ServerId, OnBusMessageAsync, cancellationToken).ConfigureAwait(false);
        await SubscribeBordersAsync(cancellationToken).ConfigureAwait(false);
        await _lease.RegisterAsync(cancellationToken).ConfigureAwait(false);
        _housekeeping = Task.Run(() => _lease.RunAsync(_stopping.Token), CancellationToken.None);
        _transferLoop = Task.Run(() => _transfers.RunAsync(_stopping.Token), CancellationToken.None);
        if (_places.Count > 0)
        {
            _borderLoop = Task.Run(() => BorderLoopAsync(_stopping.Token), CancellationToken.None);
        }

        _featureLoops = [.. _features.Select(f => Task.Run(() => GuardAsync(f, () => f.RunAsync(_stopping.Token)), CancellationToken.None))];

        var info = _lease.Info();
        _logger.LogInformation("존 서버 {Server} 디렉터리 등록 ({Host}:{Port}{Tls}, 맵 {Maps})", ServerId, info.Host, info.TcpPort, _world.TcpUsesTls ? " TLS" : "", string.Join(",", _zones.Maps));
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _transfers.Stop();
        await Task.WhenAll(_featureLoops.Concat([_housekeeping, _transferLoop, _borderLoop]).Where(t => t is not null).Select(t => t!.ContinueWith(_ => { }, TaskScheduler.Default))).ConfigureAwait(false);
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
                    Each(f => f.OnReattached(existing));
                    if (existing.Character is not null || _persistence is null)
                    {
                        await ReadyAsync(existing).ConfigureAwait(false);
                    }

                    return EnterResultCodes.Ok;
                }
            }

            // 이 서버에 이미 있다 — 이전 세션을 정리한다
            await KickLocalAsync(existing, WorldKickReasons.Duplicate).ConfigureAwait(false);
        }

        var player = new WorldPlayer(ticket.UserId, ticket.CharacterId, Guid.NewGuid().ToString("N"), session, ticket.Zone) { Name = ticket.CharacterName };
        _instances.Remember(ticket.Zone, ticket.InstanceOwner);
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

    /// <summary>존에 넣은 플레이어를 등록하고 나머지(가방 · 기능마다의 상태)를 읽는다.</summary>
    private void Welcome(WorldPlayer player)
    {
        _players[player.UserId] = player;
        _bySession[player.Session.Id] = player;
        Each(f => f.OnEntered(player));
        _ = LoadAndReadyAsync();
        _lease.Nudge();

        async Task LoadAndReadyAsync()
        {
            if (await _inventory.LoadAsync(player).ConfigureAwait(false) || _persistence is null)
            {
                await ReadyAsync(player).ConfigureAwait(false);
            }
        }
    }

    // ── 기능 부르기 (한 기능의 예외가 다른 기능 · 입장을 막지 않는다) ──

    private T Feature<T>() where T : WorldFeature
        => _features.OfType<T>().FirstOrDefault() ?? throw new InvalidOperationException($"{typeof(T).Name} 가 등록되지 않았습니다 — AddEntry() 로 등록하세요.");

    private void Each(Action<WorldFeature> call)
    {
        foreach (var feature in _features)
        {
            try
            {
                call(feature);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "기능 {Feature} 처리 중 예외", feature.GetType().Name);
            }
        }
    }

    private async Task GuardAsync(WorldFeature feature, Func<Task> call)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "기능 {Feature} 처리 중 예외", feature.GetType().Name);
        }
    }

    private async Task ReadyAsync(WorldPlayer player)
    {
        foreach (var feature in _features)
        {
            await GuardAsync(feature, () => feature.OnReadyAsync(player)).ConfigureAwait(false);
        }
    }

    /// <summary>존에 다시 들어갔다 (같은 서버 존 이동 · 제자리) — 존에 건 것을 다시 건다.</summary>
    internal void ZoneChanged(WorldPlayer player) => Each(f => f.OnZoneChanged(player));

    internal void Leaving(WorldPlayer player) => Each(f => f.OnLeaving(player));

    /// <summary>입장한 세션의 기능 패킷 (I/O 스레드). 받는 기능이 없으면 버린다.</summary>
    internal void Dispatch(IWorldSession session, ushort messageId, ref WorldReader body) => _handlers.TryDispatch(session, messageId, ref body);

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

        Leaving(player); // 끊기면 거래 등은 닫는다 (재접속 유예와 상관없이)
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
        Leaving(player);
        CancelCrossing(player, tellClient: false);
        _players.TryRemove(new KeyValuePair<string, WorldPlayer>(player.UserId, player));
        _bySession.TryRemove(player.Session.Id, out _);
        var at = await _zones.LeaveAsync(player.Session.Id).ConfigureAwait(false);
        await SaveOnLeaveAsync(player, at).ConfigureAwait(false);
        await _sessions.ReleaseAsync(player.UserId, ServerId, player.SessionToken).ConfigureAwait(false);
        _lease.Nudge();
        if (logout)
        {
            foreach (var feature in _features)
            {
                _ = GuardAsync(feature, () => feature.OnLogoutAsync(player));
            }
        }
    }

    /// <summary>퇴장 저장 — 잠금을 풀거나 넘기기 전에 (다음 서버가 저장본을 읽는다).</summary>
    internal async Task SaveOnLeaveAsync(WorldPlayer player, ZonePosition? at, int? mapId = null, float? x = null, float? z = null)
    {
        if (_persistence is null || player.Character is not { } character)
        {
            return;
        }

        // 닫는다: 이 뒤로 주기 저장(WorldServerLease — 위치를 묻는 동안 이 퇴장이 끼어들 수 있다)이 옛 위치를 적거나 다시 쓰지 않는다.
        // 그러지 않으면 잠금을 넘긴 뒤 옛 맵 위치로 한 번 더 써서, 다음 서버의 저장이 버전 충돌로 막히고 다음 접속이 옛 맵으로 간다.
        if (mapId is { } map)
        {
            var (savedMap, savedX, savedZ) = _instances.Persisted(map, x ?? -1, z ?? -1);
            character.Close(savedMap, savedX, savedZ); // 존 이동: 도착 맵 · 위치로 저장 (인스턴스 전용 맵이면 돌아갈 곳)
        }
        else if (at is { } position)
        {
            var (savedMap, savedX, savedZ) = _instances.Persisted(position.Zone.MapId, position.X, position.Z);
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
                Neo.World.Chat.WorldChat.Deliver(player.Session, ChatChannels.Whisper, 0, from, player.ChatName, text);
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
        var found = _handlers.TryGetBus(message, out var handler, out var background);
        if (!found)
        {
            handler = HandleOwnMessageAsync;
            background = message.Kind is WorldBusMessageKind.Kick or WorldBusMessageKind.BorderOpen or WorldBusMessageKind.BorderHandOff;
        }

        if (background)
        {
            _ = Task.Run(() => HandleBusMessageAsync(message, handler!));
            return Task.CompletedTask;
        }

        return HandleBusMessageAsync(message, handler!);
    }

    private async Task HandleBusMessageAsync(WorldBusMessage message, Func<WorldBusMessage, Task> handler)
    {
        try
        {
            await handler(message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "서버 간 메시지 처리 실패: {Kind} {UserId}", message.Kind, message.UserId);
        }
    }

    /// <summary>입장 · 귓속말 · 심리스 경계의 메시지 (나머지는 기능이 받는다).</summary>
    private async Task HandleOwnMessageAsync(WorldBusMessage message)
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

            case >= WorldBusMessageKind.BorderOpen and <= WorldBusMessageKind.BorderHandOffAck:
                await OnBorderBusMessageAsync(message).ConfigureAwait(false);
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

    // ── 간격마다 (디렉터리 · 임대 갱신 루프가 부른다) ──

    /// <summary>이 서버가 띄운 인스턴스 존 수.</summary>
    public int InstanceCount => _instances.Count;

    private async Task HousekeepAsync(DateTimeOffset now)
    {
        await _instances.HousekeepAsync(now).ConfigureAwait(false);
        RetryNeighbors();
        Each(f => f.Housekeep());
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

    internal SemaphoreSlim Gate(string userId) => Pick(_gates, userId);

    internal static SemaphoreSlim Pick(SemaphoreSlim[] gates, string key) => gates[(StringComparer.Ordinal.GetHashCode(key) & int.MaxValue) % gates.Length];
}
