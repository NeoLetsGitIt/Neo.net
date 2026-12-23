using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 심리스 대륙의 경계 (§13): 이웃 존의 엔터티를 유령으로 두고, 경계 근처의 내 엔터티를 이웃에 알리고, 경계를 넘은 플레이어를 넘긴다.
/// 모두 존 틱 스레드에서 — 이웃 존과는 <see cref="BorderInbox"/> 로만 만난다 (잠금 없음).
/// </summary>
public sealed partial class Zone
{
    /// <summary>플레이어 유령은 프레임에서 빠져도 이만큼(틱) 기다린다 — 다른 이웃 존으로 넘어가는 사이 깜빡이지 않게.</summary>
    private const uint PlayerGhostGrace = 3;

    /// <summary>방금 넘긴 플레이어의 유령은 새 주인의 프레임이 올 때까지 이만큼(틱).</summary>
    private const uint HandoffGrace = 20;

    /// <summary>넘긴 플레이어 앞으로 늦게 온 명령을 새 존으로 보내 주는 시간 (초).</summary>
    private const uint ForwardSeconds = 5;

    /// <summary>주인이 바뀌는 사이 존 사이를 도는 메시지의 상한.</summary>
    private const int MaxHops = 4;

    private readonly ContinentPlace? _place;
    private readonly float _originX;
    private readonly float _originZ;
    private readonly ZoneBorder[] _borders = [];
    private readonly Dictionary<long, (Zone To, uint Until)> _forward = [];
    private readonly ZoneCrossed _zoneCrossed = new();

    /// <summary>대륙 안의 자리 (대륙이 아니면 null).</summary>
    internal ContinentPlace? Place => _place;

    /// <summary>세션의 존이 바뀌었다 (이 존 틱 스레드): 세션 ID, 옛 존, 새 존.</summary>
    internal Action<long, Zone, Zone>? SessionCrossed { get; set; }

    // 다른 서버의 이웃에 다가간 플레이어: 준비 중인 경계 · 미리 붙었는지
    private readonly Dictionary<long, (int Mark, bool Ready)> _crossing = [];

    /// <summary>다른 서버의 이웃 존에 다가갔다 — 미리 붙게 한다 (존 틱 스레드): 존, 세션 ID, 이웃 맵. false 면 다음 틱에 다시 (막 들어와 아직 등록 전).</summary>
    internal Func<Zone, long, ushort, bool>? BorderApproached { get; set; }

    /// <summary>다가갔다가 멀어졌다: 존, 세션 ID, 이웃 맵.</summary>
    internal Action<Zone, long, ushort>? BorderLeft { get; set; }

    /// <summary>다른 서버의 이웃 존으로 넘어갔다 — 이 존은 이미 놓았다: 존, 세션 ID, 이웃 맵, 상태.</summary>
    internal Action<Zone, long, ushort, PlayerHandoff>? BorderCrossed { get; set; }

    /// <summary>미리 붙지 못한 채 넘어갔다 — 기존 존 이동(Transfer)으로: 존, 세션 ID, 이웃 맵, 대륙 좌표.</summary>
    internal Action<Zone, long, ushort, float, float>? BorderTransfer { get; set; }

    /// <summary>이웃 맵과의 경계 (이웃이 아니면 null).</summary>
    internal ZoneBorder? BorderOf(ushort mapId) => Array.Find(_borders, b => b.Neighbor.MapId == mapId);

    /// <summary>같은 프로세스의 이웃 존과 잇는다 (양쪽).</summary>
    internal static void Link(Zone a, Zone b)
    {
        if (a.BorderOf(b.Id.MapId) is { } ab && b.BorderOf(a.Id.MapId) is { } ba && ab.Peer?.Local != b)
        {
            ab.Peer = new LocalBorderPeer(b, ba.Inbox);
            ba.Peer = new LocalBorderPeer(a, ab.Inbox);
        }
    }

    // ── 받기 ──

    private void ReadBorders(uint tick)
    {
        foreach (var border in _borders)
        {
            ReadMessages(border, tick);
            if (border.Inbox.TryRead(out var frame))
            {
                border.Live = true;
                border.LastFrameTick = tick;
                ApplyFrame(border, frame, tick);
            }
            else if (border.Live && tick - border.LastFrameTick > 2 * (uint)Definition.TickRate)
            {
                // 이웃이 멈췄다 (서버가 죽음) — 유령을 지우고 경계는 벽이 된다
                border.Live = false;
                RemoveGhosts(border.Mark, tick, all: true);
            }
        }

        if (_forward.Count > 0 && tick % (uint)Definition.TickRate == 0)
        {
            foreach (var (session, forward) in _forward)
            {
                if ((int)(tick - forward.Until) >= 0)
                {
                    _forward.Remove(session);
                }
            }
        }
    }

    private void ReadMessages(ZoneBorder border, uint tick)
    {
        while (border.Inbox.Messages.TryDequeue(out var message))
        {
            OnBorderMessage(border, message, tick);
        }
    }

    private void ApplyFrame(ZoneBorder border, BorderFrame frame, uint tick)
    {
        for (var i = 0; i < frame.Count; i++)
        {
            ref var e = ref frame.Items[i];
            if (_store.TryGetSlot(e.Id, out var slot))
            {
                if (_store.Ghost[slot] == 0)
                {
                    continue; // 막 넘겨받았다 — 이웃의 옛 프레임
                }
            }
            else
            {
                slot = _store.Spawn(e.Kind, 0, 0, e.Id);
            }

            _store.Ghost[slot] = border.Mark;
            _store.GhostUntil[slot] = tick + (e.Kind == EntityKind.Player ? PlayerGhostGrace : 0);
            _store.GhostSession[slot] = e.SessionId;
            _store.X[slot] = e.X - _originX;
            _store.Z[slot] = e.Z - _originZ;
            _store.Yaw[slot] = e.Yaw;
            _store.Anim[slot] = e.Anim;
            _store.Hp[slot] = e.Hp;
            _store.MaxHp[slot] = e.MaxHp;
            _store.Defense[slot] = e.Defense;
            _store.DeadUntil[slot] = (e.Flags & BorderEntityFlags.Dead) != 0 ? uint.MaxValue : 0;
            _store.Invulnerable[slot] = (e.Flags & BorderEntityFlags.Invulnerable) != 0;
            _store.Party[slot] = e.Party;
            _store.Info[slot] = e.Info;
            _store.InfoVersion[slot] = e.InfoVersion;
        }

        RemoveGhosts(border.Mark, tick, all: false);
    }

    /// <summary>이 경계의 유령 중 이번 프레임에 없던 것(기다릴 틱이 지난 것)을 지운다.</summary>
    private void RemoveGhosts(int mark, uint tick, bool all)
    {
        for (var slot = 0; slot < _store.High; slot++)
        {
            if (_store.Alive[slot] && _store.Ghost[slot] == mark && (all || (int)(tick - _store.GhostUntil[slot]) > 0))
            {
                if (_store.Cell[slot] >= 0)
                {
                    Grid.Remove(slot, _store.Cell[slot], tick);
                }

                _store.Despawn(slot);
            }
        }
    }

    private void OnBorderMessage(ZoneBorder border, in BorderMessage message, uint tick)
    {
        switch (message.Kind)
        {
            case BorderMessageKind.Handoff:
                Adopt(message.Player!, tick);
                break;

            case BorderMessageKind.Damage:
                if (!_store.TryGetSlot(message.Target, out var target))
                {
                    break; // 이미 사라졌다
                }

                if (_store.Ghost[target] != 0)
                {
                    Forward(_store.Ghost[target], message);
                }
                else if (_store.Hp[target] > 0 && _store.DeadUntil[target] == 0 && !IsInvulnerable(target))
                {
                    var source = _store.TryGetSlot(message.Source, out var found) ? found : -1;
                    ApplyDamage(source, message.Source, target, message.Skill, message.Amount, (message.Flags & CombatFlags.Critical) != 0, tick);
                }

                break;

            case BorderMessageKind.CombatEvent:
                _combatEvent.SourceId = message.Source;
                _combatEvent.TargetId = message.Target;
                _combatEvent.SkillId = message.Skill;
                _combatEvent.Amount = (uint)message.Amount;
                _combatEvent.Flags = message.Flags;
                _combatEvent.TargetHpPct = message.HpPct;
                SendNear(message.X - _originX, message.Z - _originZ, _combatEvent);
                break;

            case BorderMessageKind.Say:
                SendNear(message.X - _originX, message.Z - _originZ, new ChatMessage { Channel = message.Flags, SpeakerId = message.Source, From = message.From!, To = "", Text = message.Text! });
                break;

            case BorderMessageKind.Killed:
                if (_store.TryGetSlot(message.Source, out var killer))
                {
                    var type = message.Skill;
                    if (_store.Ghost[killer] != 0)
                    {
                        Forward(_store.Ghost[killer], message);
                    }
                    else if (_combat.Monsters.Find(m => m.Id == type) is { } monster)
                    {
                        RewardKill(killer, monster, message.Target, message.X - _originX, message.Z - _originZ);
                    }
                }

                break;
        }
    }

    // ── 보내기 ──

    private void SendTo(int mark, in BorderMessage message) => _borders[mark - 1].Peer?.Send(message);

    private void Forward(int mark, BorderMessage message)
    {
        if (++message.Hops <= MaxHops)
        {
            SendTo(mark, message);
        }
    }

    /// <summary>(x, z) 가 보이는 이웃 존에도 전한다.</summary>
    private void RelayNear(BorderMessage message, float x, float z)
    {
        (message.X, message.Z) = (x + _originX, z + _originZ);
        foreach (var border in _borders)
        {
            // Depth = 시야 + Overlap: 이웃이 맡은 플레이어는 이 존의 땅에 Overlap 만큼 들어와 있을 수 있다
            if (border.Neighbor.Distance2(message.X, message.Z) <= _place!.Depth * _place.Depth)
            {
                border.Peer?.Send(message);
            }
        }
    }

    private void PublishBorders(uint tick)
    {
        var depth2 = _place!.Depth * _place.Depth;
        foreach (var border in _borders)
        {
            if (border.Peer is not { } peer)
            {
                continue;
            }

            var frame = peer.BeginFrame();
            for (var slot = 0; slot < _store.High; slot++)
            {
                if (!_store.Alive[slot] || _store.Ghost[slot] != 0)
                {
                    continue;
                }

                var (x, z) = (_store.X[slot] + _originX, _store.Z[slot] + _originZ);
                if (border.Neighbor.Distance2(x, z) > depth2)
                {
                    continue;
                }

                ref var e = ref frame.Add();
                e.Id = _store.Ids[slot];
                e.Kind = _store.Kind[slot];
                e.X = x;
                e.Z = z;
                e.Yaw = _store.Yaw[slot];
                e.Anim = _store.Anim[slot];
                e.Hp = _store.Hp[slot];
                e.MaxHp = _store.MaxHp[slot];
                e.Defense = _store.Defense[slot];
                e.Flags = (_store.DeadUntil[slot] != 0 ? BorderEntityFlags.Dead : 0) | (IsInvulnerable(slot) ? BorderEntityFlags.Invulnerable : 0);
                e.InfoVersion = _store.InfoVersion[slot];
                e.Info = _store.Info[slot];
                e.Party = _store.Party[slot];
                e.SessionId = _store.Session[slot]?.Id ?? 0;
            }

            peer.EndFrame(tick);
        }
    }

    // ── 넘어가기 ──

    /// <summary>
    /// 맵 밖(이웃 땅)에 서도 되는가 — 이웃이 살아 있을 때만 (<c>Overlap</c> 까지는 충돌 격자가 막는다).
    /// 이웃이 멈췄으면 이미 들어가 있던 사람은 돌아오는 쪽으로만 움직인다.
    /// </summary>
    private bool CanStand(float x0, float z0, float x1, float z1)
    {
        if (_borders.Length == 0)
        {
            return true;
        }

        var (cx, cz) = (x1 + _originX, z1 + _originZ);
        if (_place!.Contains(cx, cz))
        {
            return true;
        }

        foreach (var border in _borders)
        {
            if (border.Neighbor.Contains(cx, cz))
            {
                return border.Live || _place.Distance2(cx, cz) < _place.Distance2(x0 + _originX, z0 + _originZ);
            }
        }

        return false;
    }

    private void CrossBorders(uint tick)
    {
        for (var i = _playerCount - 1; i >= 0; i--)
        {
            var slot = _players[i];
            var (x, z) = (_store.X[slot] + _originX, _store.Z[slot] + _originZ);
            var session = _store.Session[slot]!;
            if (_leaving.Contains(session.Id))
            {
                continue;
            }

            PrepareCrossing(session, x, z);
            var depth2 = _place!.Distance2(x, z);
            if (depth2 < ContinentPlace.CrossDistance * ContinentPlace.CrossDistance)
            {
                continue;
            }

            foreach (var border in _borders)
            {
                if (border.Neighbor.Contains(x, z))
                {
                    if (border.Live && border.Peer is { Local: { } target } peer && target.PlayerCount < target.Definition.MaxPlayers)
                    {
                        HandOff(slot, border, peer, target, tick);
                    }
                    else if (border.Live && border.Peer is RemoteBorderPeer)
                    {
                        if (_crossing.TryGetValue(session.Id, out var crossing) && crossing.Mark == border.Mark && crossing.Ready)
                        {
                            HandOffRemote(slot, border, tick);
                        }
                        else if (depth2 >= _place.Overlap * _place.Overlap / 4)
                        {
                            // 미리 붙지 못했다 (느린 망 · 옛 클라이언트) — 기존 존 이동으로
                            _leaving.Add(session.Id);
                            BorderTransfer?.Invoke(this, session.Id, border.Neighbor.MapId, x, z);
                        }
                    }

                    break;
                }
            }
        }
    }

    /// <summary>다른 서버의 이웃에 시야 반경 안으로 다가가면 미리 붙게 하고, 멀어지면 그만둔다. 한 번에 가장 가까운 이웃 하나.</summary>
    private void PrepareCrossing(IWorldSession session, float x, float z)
    {
        ZoneBorder? nearest = null;
        var best = Definition.ViewRadius * Definition.ViewRadius;
        foreach (var border in _borders)
        {
            if (border.Live && border.Peer is RemoteBorderPeer && border.Neighbor.Distance2(x, z) is var d && d < best)
            {
                (nearest, best) = (border, d);
            }
        }

        if (_crossing.TryGetValue(session.Id, out var current))
        {
            var chosen = _borders[current.Mark - 1];
            var keep = _place!.Depth;
            if (chosen.Live && chosen.Neighbor.Distance2(x, z) is var kept && kept <= keep * keep && (nearest is null || nearest == chosen || kept <= best + 16))
            {
                return;
            }

            _crossing.Remove(session.Id);
            BorderLeft?.Invoke(this, session.Id, chosen.Neighbor.MapId);
        }

        if (nearest is not null && session.IsConnected && BorderApproached is { } approached && approached(this, session.Id, nearest.Neighbor.MapId))
        {
            _crossing[session.Id] = (nearest.Mark, false);
        }
    }

    /// <summary>다른 서버로: 여기서는 바로 놓고(더 움직이지 않는다) 상태를 넘긴다. 슬롯은 새 주인의 프레임이 올 때까지 유령.</summary>
    private void HandOffRemote(int slot, ZoneBorder border, uint tick)
    {
        var session = _store.Session[slot]!;
        var player = Capture(slot, tick);
        _crossing.Remove(session.Id);
        _slotBySession.Remove(session.Id);
        RemovePlayer(slot);
        Demote(slot, border.Mark, 0, tick);
        _store.GhostUntil[slot] = tick + 3 * (uint)Definition.TickRate; // 저장 · 잠금 넘기기를 기다린다
        BorderCrossed?.Invoke(this, session.Id, border.Neighbor.MapId, player);
    }

    /// <summary>같은 서버의 이웃 존으로 넘긴다. 이 존의 슬롯은 유령이 된다 (같은 ID — 보던 사람에게는 아무 일도 없다).</summary>
    private void HandOff(int slot, ZoneBorder border, IBorderPeer peer, Zone target, uint tick)
    {
        var session = _store.Session[slot]!;
        peer.Send(new BorderMessage { Kind = BorderMessageKind.Handoff, Player = Capture(slot, tick) });

        // 순서: 넘긴 뒤에 세션의 존을 바꾼다 — 새 존은 이 세션의 명령을 받기 전에 반드시 넘겨받은 것을 볼 수 있다
        SessionCrossed?.Invoke(session.Id, this, target);
        if (_crossing.Remove(session.Id, out var preparing))
        {
            BorderLeft?.Invoke(this, session.Id, _borders[preparing.Mark - 1].Neighbor.MapId);
        }

        _slotBySession.Remove(session.Id);
        _forward[session.Id] = (target, tick + ForwardSeconds * (uint)Definition.TickRate);
        RemovePlayer(slot);
        Demote(slot, border.Mark, session.Id, tick);
    }

    private void Demote(int slot, int mark, long sessionId, uint tick)
    {
        _store.Session[slot] = null;
        _store.Observer[slot] = null;
        _store.SkillReady[slot] = null;
        _store.TargetSlot[slot] = -1;
        _store.TargetId[slot] = 0;
        _store.Ghost[slot] = mark;
        _store.GhostUntil[slot] = tick + HandoffGrace;
        _store.GhostSession[slot] = sessionId;
        if (_store.DeadUntil[slot] != 0)
        {
            _store.DeadUntil[slot] = uint.MaxValue;
        }
    }

    private PlayerHandoff Capture(int slot, uint tick)
    {
        var ready = _store.SkillReady[slot]!;
        return new PlayerHandoff
        {
            Id = _store.Ids[slot],
            Session = _store.Session[slot]!,
            X = _store.X[slot] + _originX,
            Z = _store.Z[slot] + _originZ,
            Yaw = _store.Yaw[slot],
            Anim = _store.Anim[slot],
            Hp = _store.Hp[slot],
            MaxHp = _store.MaxHp[slot],
            SentHp = _store.SentHp[slot],
            Attack = _store.Attack[slot],
            Defense = _store.Defense[slot],
            MoveBudget = _store.MoveBudget[slot],
            LastSeq = _store.LastSeq[slot],
            TargetId = _store.TargetId[slot],
            GlobalCooldown = Left(_store.GcdTick[slot], tick),
            Cooldowns = [.. ready.Select(r => Left(r, tick))],
            SinceCombat = tick - _store.CombatTick[slot],
            Party = _store.Party[slot],
            Info = _store.Info[slot],
            InfoVersion = _store.InfoVersion[slot],
            Observer = _store.Observer[slot]!,
            Tick = tick,
        };
    }

    private static uint Left(uint ready, uint tick) => ready > tick ? ready - tick : 0;

    /// <summary>이웃 존에서 걸어온 플레이어를 맡는다. 유령으로 보이던 슬롯이 그대로 진짜가 된다.</summary>
    private void Adopt(PlayerHandoff player, uint tick)
    {
        if (!_store.TryGetSlot(player.Id, out var slot))
        {
            slot = _store.Spawn(EntityKind.Player, 0, 0, player.Id);
        }
        else if (_store.Ghost[slot] == 0)
        {
            slot = _store.Spawn(EntityKind.Player, 0, 0); // 다시 뜬 서버: 그 번호를 이미 다른 엔터티가 쓴다 — 새 번호로 (입장 응답에 실린다)
        }

        _store.Ghost[slot] = 0;
        _store.GhostSession[slot] = 0;
        _store.X[slot] = player.X - _originX;
        _store.Z[slot] = player.Z - _originZ;
        _store.Yaw[slot] = player.Yaw;
        _store.Anim[slot] = player.Anim;
        _store.Hp[slot] = player.Hp;
        _store.MaxHp[slot] = player.MaxHp;
        _store.SentHp[slot] = player.SentHp;
        _store.Attack[slot] = player.Attack;
        _store.Defense[slot] = player.Defense;
        _store.DeadUntil[slot] = 0;
        _store.MoveBudget[slot] = player.MoveBudget;
        _store.LastSeq[slot] = player.LastSeq;
        _store.TargetId[slot] = player.TargetId;
        _store.TargetSlot[slot] = player.TargetId != 0 && _store.TryGetSlot(player.TargetId, out var target) ? target : -1;
        _store.SentTargetHp[slot] = -1;
        _store.GcdTick[slot] = tick + player.GlobalCooldown;
        _store.SkillReady[slot] = [.. player.Cooldowns.Select(c => tick + c)];
        _store.CombatTick[slot] = tick - player.SinceCombat;
        _store.Party[slot] = player.Party;
        _store.Info[slot] = player.Info;
        _store.InfoVersion[slot] = player.InfoVersion;
        _store.Session[slot] = player.Session;
        _store.Observer[slot] = player.Observer;
        if (player.FromMap != 0)
        {
            // 다른 서버에서: 새 연결이라 모두 새로 보낸다. 클라이언트의 틱은 이어지게 — 넘어오는 동안 지난 틱은 이웃 프레임의 틱으로 안다
            var elapsed = BorderOf(player.FromMap) is { } from ? (int)(Volatile.Read(ref from.RemoteTick) - player.Tick) : 0;
            elapsed = Math.Clamp(elapsed, 0, 200);
            player.Observer.TickOffset = unchecked(player.ClientTick + (uint)elapsed + 1 - tick);
            _store.MoveBudget[slot] += elapsed * _budgetPerTick; // 넘어오는 동안에도 클라이언트는 걸었다
            _slotBySession[player.Session.Id] = slot;
            AddPlayer(slot);
            SendWelcome(player.Session, slot, tick);
            return;
        }

        player.Observer.Rebase(tick - 1 - player.Tick); // 이번 틱이 클라이언트에는 바로 다음 틱으로 보인다
        foreach (var id in player.Observer.Known.Keys)
        {
            // 슬롯은 존마다 다르다. 이 존이 모르는 것은 이번 갱신에서 사라짐으로 알린다
            System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(player.Observer.Known, id).Slot = _store.TryGetSlot(id, out var known) ? known : slot;
        }

        _slotBySession[player.Session.Id] = slot;
        _forward.Remove(player.Session.Id);
        AddPlayer(slot);

        _zoneCrossed.MapId = Id.MapId;
        _zoneCrossed.Channel = Id.Channel;
        _zoneCrossed.OriginX = (ushort)_originX;
        _zoneCrossed.OriginZ = (ushort)_originZ;
        _zoneCrossed.ZoneWidth = (ushort)Definition.Width;
        _zoneCrossed.ZoneHeight = (ushort)Definition.Height;
        player.Session.Send(_zoneCrossed);
    }

    /// <summary>
    /// 이 존에 없는 세션의 명령: 막 넘어오는 중이면 넘겨받고 true. 이미 이웃으로 넘어갔으면 그 존으로 보내고 false.
    /// </summary>
    private bool Arrived(in ZoneCommand command, uint tick)
    {
        foreach (var border in _borders)
        {
            ReadMessages(border, tick);
        }

        if (_slotBySession.ContainsKey(command.Session.Id))
        {
            return true;
        }

        var session = command.Payload is ZoneReattachRequest reattach ? reattach.OldSessionId : command.Session.Id;
        if (_slotBySession.ContainsKey(session) || !_forward.TryGetValue(session, out var forward))
        {
            return true; // 모르는 세션이면 하던 대로 (답을 기다리는 쪽에 없다고 답한다)
        }

        if (session != command.Session.Id)
        {
            _forward[command.Session.Id] = forward;
            SessionCrossed?.Invoke(command.Session.Id, this, forward.To); // 새 세션도 옮겨 간 존으로
        }

        if (command.Kind == ZoneCommandKind.Move)
        {
            forward.To.TryEnqueue(command);
        }
        else
        {
            WorldZones.Enqueue(forward.To, command); // 나가기 · 바꾸기는 빠뜨리면 안 된다
        }

        return false;
    }
}
