using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Protocol;
using Neo.World.Trade;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 플레이어 간 거래 (M8, docs/MMORPG_SERVER_DESIGN.md §10). 같은 존(= 같은 존 서버)의 두 캐릭터만 — 서버 간 메시지가 없다.
/// <list type="number">
/// <item>신청(이름, <see cref="WorldTradeOptions.Range"/> 안) → 받은 쪽이 수락하면 창이 열린다 (<see cref="WorldTradeOptions.RequestLifetime"/> 안에 답이 없으면 닫힌다)</item>
/// <item>양쪽이 내놓을 것(골드 · 아이템)을 정한다 — 바꾸면 상대의 잠금 · 양쪽 확인이 풀린다</item>
/// <item>둘 다 잠그고 둘 다 확정하면 <b>원장 작업 하나</b>(<see cref="IWorldEconomy.TradeAsync"/> — 소유자 = 캐릭터 ID, 참조 ID = 거래 ID)로 주고받는다. 응답을 못 받으면 같은 거래 ID 로 다시 (원장이 한 번만 반영)</item>
/// <item>멀어짐(<see cref="WorldTradeOptions.KeepRange"/>) · 끊김 · 존 이동 · 로그아웃 · 시간 초과(<see cref="WorldTradeOptions.Timeout"/>) · 취소로 닫힌다. 주고받는 중에는 닫지 않는다 (원장 작업은 모두 되거나 하나도 안 된다)</item>
/// </list>
/// 상태는 모두 <c>_tradeGate</c> 안에서 바꾼다 (요청은 I/O 스레드 여럿에서 동시에 온다 — 확정이 두 번 와도 주고받기는 한 번만).
/// 원장이 정본이라 메모리 가방 확인을 비켜 간 것(다른 서버의 같은 캐릭터 등)은 원장의 잔액 0 이상 검사가 막는다.
/// </summary>
public sealed partial class WorldEntryHost
{
    private readonly ConcurrentDictionary<string, TradeSession> _trades = new(StringComparer.Ordinal);
    private readonly Lock _tradeGate = new();
    private Task? _tradeLoop;

    private WorldTradeOptions TradeOptions => _world.Trade;

    private bool TradeEnabled => _persistence is not null && TradeOptions.Enabled;

    /// <summary>열려 있는 거래 수 (신청 · 창 · 주고받는 중).</summary>
    public int ActiveTrades => _trades.Count;

    /// <summary>거래가 끝났다 (완료 · 취소 · 실패 등 — <see cref="WorldTradeOutcome.Reason"/>). 지표 · 로그 · 테스트용 — 오래 걸리는 일은 하지 않는다.</summary>
    public event Action<WorldTradeOutcome>? TradeClosed;

    /// <summary>
    /// 이 사용자가 열린 거래에 내놓은 아이템 수 (원장 코드). 다른 곳에서 아이템을 쓰기 전에(퀘스트 반납 등) 뺀다 — 잠근 제안이 주고받기 전에 사라지지 않게.
    /// </summary>
    internal long OfferedInTrade(string userId, string code)
    {
        if (!_players.TryGetValue(userId, out var player) || player.Trade is not { } trade)
        {
            return 0;
        }

        lock (_tradeGate)
        {
            var side = trade.SideOf(player);
            return side < 0 || trade.Status == TradeStatus.Closed ? 0 : trade.Sides[side].Items.Where(i => i.Item.ResolvedCode == code).Sum(i => i.Count);
        }
    }

    // ── 클라이언트 요청 (I/O 스레드) ──────────────────────────────

    internal void OnTradeRequest(IWorldSession session, string target)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RequestTradeAsync(player, target).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "거래 신청 실패: {UserId}", player.UserId);
                SendTradeResult(player, TradeActions.Request, TradeResultCodes.Unavailable, target);
            }
        });
    }

    internal void OnTradeRespond(IWorldSession session, string tradeId, bool accept)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RespondTradeAsync(player, tradeId, accept).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "거래 답 실패: {UserId}", player.UserId);
                SendTradeResult(player, TradeActions.Respond, TradeResultCodes.Unavailable, "");
            }
        });
    }

    internal void OnTradeOffer(IWorldSession session, uint gold, IReadOnlyList<ItemStack> items)
    {
        if (_bySession.TryGetValue(session.Id, out var player))
        {
            OfferTrade(player, gold, items);
        }
    }

    internal void OnTradeLock(IWorldSession session)
    {
        if (_bySession.TryGetValue(session.Id, out var player))
        {
            LockTrade(player);
        }
    }

    internal void OnTradeConfirm(IWorldSession session)
    {
        if (_bySession.TryGetValue(session.Id, out var player))
        {
            ConfirmTrade(player);
        }
    }

    internal void OnTradeCancel(IWorldSession session)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        byte code;
        lock (_tradeGate)
        {
            var trade = player.Trade;
            code = trade is null || trade.Status == TradeStatus.Closed ? TradeResultCodes.NoTrade
                : trade.Status == TradeStatus.Settling ? TradeResultCodes.Settling
                : TradeResultCodes.Ok;
            if (code == TradeResultCodes.Ok)
            {
                CloseTradeLocked(trade!, TradeCloseReasons.Cancelled, player, 0);
            }
        }

        SendTradeResult(player, TradeActions.Cancel, code, "");
    }

    // ── 신청 · 답 ──────────────────────────────────────────────

    private async Task RequestTradeAsync(WorldPlayer player, string name)
    {
        name = name.Trim();
        var code = !TradeEnabled ? TradeResultCodes.Unavailable
            : !BagLoaded(player) ? TradeResultCodes.Loading
            : player.Trade is not null ? TradeResultCodes.AlreadyTrading
            : TradeResultCodes.Ok;
        var target = code == TradeResultCodes.Ok ? FindLocal(name) : null;
        if (code == TradeResultCodes.Ok)
        {
            code = target is null ? TradeResultCodes.NotFound
                : target.UserId == player.UserId ? TradeResultCodes.Self
                : !BagLoaded(target) ? TradeResultCodes.Loading
                : target.Trade is not null ? TradeResultCodes.PartnerBusy
                : await WithinAsync(player, target, TradeOptions.Range).ConfigureAwait(false) ? TradeResultCodes.Ok
                : TradeResultCodes.TooFar;
        }

        if (code != TradeResultCodes.Ok)
        {
            SendTradeResult(player, TradeActions.Request, code, target?.ChatName ?? name);
            return;
        }

        TradeSession? trade = null;
        lock (_tradeGate)
        {
            // 거리를 재는 동안 다른 거래가 생겼을 수 있다 — 여기서 한 번에 확인하고 둘에게 붙인다
            code = player.Trade is not null ? TradeResultCodes.AlreadyTrading
                : target!.Trade is not null ? TradeResultCodes.PartnerBusy
                : TradeResultCodes.Ok;
            if (code == TradeResultCodes.Ok)
            {
                trade = new TradeSession($"{ServerId}:trade:{Guid.NewGuid():N}", player, target!, _time.GetUtcNow() + TradeOptions.RequestLifetime);
                player.Trade = trade;
                target!.Trade = trade;
                _trades[trade.Id] = trade;
            }
        }

        SendTradeResult(player, TradeActions.Request, code, target!.ChatName);
        if (trade is not null)
        {
            SendToPlayer(target!, new TradeRequested { TradeId = trade.Id, FromId = player.CharacterId, FromName = player.ChatName });
            _logger.LogDebug("거래 신청: {Trade} {From} → {To}", trade.Id, player.UserId, target!.UserId);
        }
    }

    private async Task RespondTradeAsync(WorldPlayer player, string tradeId, bool accept)
    {
        TradeSession? trade;
        lock (_tradeGate)
        {
            trade = player.Trade;
            if (trade is null || trade.Id != tradeId || trade.Status != TradeStatus.Requested || trade.B != player)
            {
                trade = null;
            }
            else if (!accept)
            {
                CloseTradeLocked(trade, TradeCloseReasons.Declined, player, 0);
            }
        }

        if (trade is null)
        {
            SendTradeResult(player, TradeActions.Respond, TradeResultCodes.NoTrade, "");
            return;
        }

        if (!accept)
        {
            SendTradeResult(player, TradeActions.Respond, TradeResultCodes.Ok, trade.A.ChatName);
            return;
        }

        var near = await WithinAsync(trade.A, player, TradeOptions.Range).ConfigureAwait(false);
        byte code;
        lock (_tradeGate)
        {
            code = trade.Status != TradeStatus.Requested ? TradeResultCodes.NoTrade : near ? TradeResultCodes.Ok : TradeResultCodes.TooFar;
            if (code == TradeResultCodes.Ok)
            {
                trade.Status = TradeStatus.Open;
                trade.Deadline = _time.GetUtcNow() + TradeOptions.Timeout;
                trade.Version++;
                SendTradeStateLocked(trade);
            }
            else if (code == TradeResultCodes.TooFar)
            {
                CloseTradeLocked(trade, TradeCloseReasons.TooFar, null, 0);
            }
        }

        SendTradeResult(player, TradeActions.Respond, code, trade.A.ChatName);
    }

    // ── 제안 · 잠금 · 확정 ─────────────────────────────────────

    private void OfferTrade(WorldPlayer player, uint gold, IReadOnlyList<ItemStack> stacks)
    {
        // 아이템 정의 · 개수는 거래 상태와 상관없이 먼저 본다
        var code = TradeResultCodes.Ok;
        var items = new List<(ItemDefinition Item, long Count)>(stacks.Count);
        if (stacks.Count > TradeOptions.MaxItems)
        {
            code = TradeResultCodes.InvalidOffer;
        }

        foreach (var stack in stacks)
        {
            if (code != TradeResultCodes.Ok)
            {
                break;
            }

            var item = Combat.FindItem(stack.ItemId);
            code = item is null ? TradeResultCodes.UnknownItem
                : !item.CanTrade ? TradeResultCodes.NotTradable
                : stack.Count == 0 || items.Exists(i => i.Item.Id == item.Id) ? TradeResultCodes.InvalidOffer
                : TradeResultCodes.Ok;
            if (code == TradeResultCodes.Ok)
            {
                items.Add((item!, stack.Count));
            }
        }

        if (code == TradeResultCodes.Ok)
        {
            code = Owns(player, gold, items);
        }

        lock (_tradeGate)
        {
            var trade = player.Trade;
            var side = trade?.SideOf(player) ?? -1;
            if (code == TradeResultCodes.Ok)
            {
                code = trade is null || side < 0 || trade.Status != TradeStatus.Open ? TradeResultCodes.NoTrade
                    : trade.Sides[side].Locked ? TradeResultCodes.Locked
                    : TradeResultCodes.Ok;
            }

            if (code == TradeResultCodes.Ok)
            {
                var mine = trade!.Sides[side];
                mine.Gold = gold;
                mine.Items = items;

                // 내 제안이 바뀌었다 — 상대가 다시 보고 잠그도록 상대 잠금 · 양쪽 확인을 푼다
                var theirs = trade.Sides[1 - side];
                theirs.Locked = false;
                theirs.Confirmed = false;
                mine.Confirmed = false;
                trade.Version++;
                SendTradeStateLocked(trade);
            }
        }

        SendTradeResult(player, TradeActions.Offer, code, "");
    }

    private void LockTrade(WorldPlayer player)
    {
        byte code;
        lock (_tradeGate)
        {
            var trade = player.Trade;
            var side = trade?.SideOf(player) ?? -1;
            code = trade is null || side < 0 || trade.Status != TradeStatus.Open ? TradeResultCodes.NoTrade : TradeResultCodes.Ok;
            if (code == TradeResultCodes.Ok && !trade!.Sides[side].Locked)
            {
                trade.Sides[side].Locked = true;
                trade.Version++;
                SendTradeStateLocked(trade);
            }
        }

        SendTradeResult(player, TradeActions.Lock, code, "");
    }

    private void ConfirmTrade(WorldPlayer player)
    {
        byte code;
        TradeSession? settle = null;
        lock (_tradeGate)
        {
            var trade = player.Trade;
            var side = trade?.SideOf(player) ?? -1;
            code = trade is null || side < 0 || trade.Status == TradeStatus.Closed || trade.Status == TradeStatus.Requested ? TradeResultCodes.NoTrade
                : trade.Status == TradeStatus.Settling ? TradeResultCodes.Settling
                : !trade.Sides[0].Locked || !trade.Sides[1].Locked ? TradeResultCodes.NotLocked
                : trade.Sides[0].IsEmpty && trade.Sides[1].IsEmpty ? TradeResultCodes.InvalidOffer // 주고받을 것이 없다
                : TradeResultCodes.Ok;
            if (code == TradeResultCodes.Ok && !trade!.Sides[side].Confirmed)
            {
                trade.Sides[side].Confirmed = true;
                trade.Version++;
                SendTradeStateLocked(trade);
                if (trade.Sides[0].Confirmed && trade.Sides[1].Confirmed)
                {
                    // 여기서 한 번만 — 이 뒤로는 제안 · 취소 · 닫기(멀어짐 · 끊김)가 바꾸지 못한다
                    trade.Status = TradeStatus.Settling;
                    trade.SettleStarted = Stopwatch.GetTimestamp();
                    settle = trade;
                }
            }
        }

        SendTradeResult(player, TradeActions.Confirm, code, "");
        if (settle is not null)
        {
            _ = Task.Run(() => SettleTradeAsync(settle));
        }
    }

    // ── 주고받기 ───────────────────────────────────────────────

    private async Task SettleTradeAsync(TradeSession trade)
    {
        var (reason, by) = (TradeCloseReasons.Failed, (WorldPlayer?)null);
        try
        {
            (reason, by) = await SettleCoreAsync(trade).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "거래 반영 실패: {Trade}", trade.Id);
        }

        var elapsed = Stopwatch.GetElapsedTime(trade.SettleStarted).TotalMilliseconds;
        if (reason == TradeCloseReasons.Completed)
        {
            ApplyTrade(trade);
            _logger.LogInformation("거래 완료: {Trade} {A} ↔ {B} ({Elapsed:F1}ms)", trade.Id, trade.A.CharacterId, trade.B.CharacterId, elapsed);
        }

        lock (_tradeGate)
        {
            CloseTradeLocked(trade, reason, by, elapsed);
        }

        if (reason == TradeCloseReasons.Completed)
        {
            foreach (var player in new[] { trade.A, trade.B })
            {
                ApplyStats(player);
                SendInventory(player);
                RefreshCollectQuests(player);
            }
        }
    }

    /// <summary>확인 → 골드 반영 → 원장 작업. 사유와 그 쪽(내 쪽 사유면 그 사람)을 돌려준다.</summary>
    private async Task<(byte Reason, WorldPlayer? By)> SettleCoreAsync(TradeSession trade)
    {
        // 확정 뒤 · 주고받기 전에 떠났거나 멀어졌으면 하지 않는다
        foreach (var player in new[] { trade.A, trade.B })
        {
            if (!Present(player))
            {
                return (TradeCloseReasons.Left, player);
            }
        }

        if (!await WithinAsync(trade.A, trade.B, TradeOptions.KeepRange).ConfigureAwait(false))
        {
            return (TradeCloseReasons.TooFar, null);
        }

        for (var side = 0; side < 2; side++)
        {
            var player = trade.Player(side);
            var offer = trade.Sides[side];
            if (Owns(player, offer.Gold, offer.Items) != TradeResultCodes.Ok)
            {
                return (TradeCloseReasons.NotOwned, player);
            }

            if (!HasRoom(trade.Player(1 - side), offer.Items, trade.Sides[1 - side].Items))
            {
                return (TradeCloseReasons.BagFull, trade.Player(1 - side));
            }
        }

        // 모아 둔 골드(아직 원장에 없음)를 먼저 반영한다 — 원장 잔액으로 거래한다
        var economy = _persistence!.Economy;
        for (var side = 0; side < 2; side++)
        {
            if (trade.Sides[side].Gold > 0 && !await economy.FlushGoldAsync(trade.Player(side).CharacterId).ConfigureAwait(false))
            {
                return (TradeCloseReasons.Failed, null);
            }
        }

        var request = new WorldTrade(trade.Id, OfferOf(trade, 0), OfferOf(trade, 1));
        for (var attempt = 1; attempt <= TradeOptions.SettleAttempts; attempt++)
        {
            try
            {
                var result = await economy.TradeAsync(request).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    return (TradeCloseReasons.Completed, null);
                }

                if (result.Error.Code == EconomyErrorCodes.InsufficientBalance)
                {
                    _logger.LogInformation("거래 잔액 부족: {Trade} — {Message}", trade.Id, result.Error.Message);
                    return (TradeCloseReasons.NotOwned, null);
                }

                if (result.Error.Code != EconomyErrorCodes.Busy)
                {
                    _logger.LogWarning("거래 반영 거절: {Trade} {Code}", trade.Id, result.Error.Code);
                    return (TradeCloseReasons.Failed, null);
                }
            }
            catch (Exception ex) when (attempt < TradeOptions.SettleAttempts)
            {
                // 응답을 못 받았다 (반영됐을 수도) — 같은 거래 ID 로 다시 보내면 원장이 한 번만 반영한다
                _logger.LogWarning(ex, "거래 반영 오류 ({Attempt}/{Max}): {Trade} — 같은 거래 ID 로 다시", attempt, TradeOptions.SettleAttempts, trade.Id);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt)).ConfigureAwait(false);
        }

        return (TradeCloseReasons.Failed, null);
    }

    private static WorldTradeOffer OfferOf(TradeSession trade, int side)
    {
        var offer = trade.Sides[side];
        return new WorldTradeOffer(
            trade.Player(side).CharacterId,
            offer.Gold,
            offer.Items.Count == 0 ? null : offer.Items.ToDictionary(i => i.Item.ResolvedCode, i => i.Count, StringComparer.Ordinal));
    }

    /// <summary>원장에 반영됐다 — 두 사람의 메모리 가방 · 골드를 고치고, 더 갖고 있지 않은 장비는 뺀다.</summary>
    private void ApplyTrade(TradeSession trade)
    {
        for (var side = 0; side < 2; side++)
        {
            var player = trade.Player(side);
            var given = trade.Sides[side];
            var taken = trade.Sides[1 - side];
            lock (player)
            {
                player.WalletGold += taken.Gold - given.Gold;
                if (player.Items is { } bag)
                {
                    foreach (var (item, count) in given.Items)
                    {
                        bag[item.ResolvedCode] = bag.GetValueOrDefault(item.ResolvedCode) - count;
                    }

                    foreach (var (item, count) in taken.Items)
                    {
                        bag[item.ResolvedCode] = bag.GetValueOrDefault(item.ResolvedCode) + count;
                    }
                }
            }

            if (player.Character is { } character && given.Items.Count > 0)
            {
                character.Update(c =>
                {
                    foreach (var (slot, code) in c.Progress.Equipped.ToArray())
                    {
                        if (given.Items.Exists(i => i.Item.ResolvedCode == code) && Owned(player, code) <= 0)
                        {
                            c.Progress.Equipped.Remove(slot);
                        }
                    }
                });
            }
        }
    }

    // ── 닫기 ──────────────────────────────────────────────────

    /// <summary>떠난다(끊김 · 존 이동 · 퇴장): 열린 거래를 닫는다. 주고받는 중이면 그대로 둔다 (주고받기가 떠난 것을 보고 닫거나, 이미 원장에 보냈으면 끝낸다).</summary>
    private void LeaveTrade(WorldPlayer player)
    {
        if (player.Trade is null)
        {
            return;
        }

        lock (_tradeGate)
        {
            if (player.Trade is { Status: TradeStatus.Requested or TradeStatus.Open } trade)
            {
                CloseTradeLocked(trade, TradeCloseReasons.Left, player, 0);
            }
        }
    }

    /// <summary><c>_tradeGate</c> 안에서: 한 번만 닫고 둘에게 <c>TradeClosed</c>.</summary>
    private void CloseTradeLocked(TradeSession trade, byte reason, WorldPlayer? by, double settleMilliseconds)
    {
        if (trade.Status == TradeStatus.Closed)
        {
            return;
        }

        trade.Status = TradeStatus.Closed;
        _trades.TryRemove(trade.Id, out _);
        foreach (var player in new[] { trade.A, trade.B })
        {
            if (player.Trade == trade)
            {
                player.Trade = null;
            }

            SendToPlayer(player, new TradeClosed { TradeId = trade.Id, Reason = reason, ByMe = by == player });
        }

        var outcome = new WorldTradeOutcome(trade.Id, trade.A.CharacterId, trade.B.CharacterId, reason, settleMilliseconds);
        try
        {
            TradeClosed?.Invoke(outcome);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "TradeClosed 처리기 오류");
        }
    }

    /// <summary>답이 없는 신청 · 너무 오래 열린 창 · 멀어진 거래를 닫는다 (<see cref="WorldTradeOptions.CheckInterval"/>).</summary>
    private async Task TradeLoopAsync(CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await Task.Delay(TradeOptions.CheckInterval, _time, stopping).ConfigureAwait(false);
                if (_trades.IsEmpty)
                {
                    continue;
                }

                var now = _time.GetUtcNow();
                var open = new List<TradeSession>();
                lock (_tradeGate)
                {
                    foreach (var trade in _trades.Values.ToList())
                    {
                        if (trade.Status is TradeStatus.Requested or TradeStatus.Open && trade.Deadline <= now)
                        {
                            CloseTradeLocked(trade, TradeCloseReasons.Expired, null, 0);
                        }
                        else if (trade.Status == TradeStatus.Open)
                        {
                            open.Add(trade);
                        }
                    }
                }

                // 거리는 존 틱에 묻는다 — 모두 한꺼번에
                var checks = open.Select(t => WithinAsync(t.A, t.B, TradeOptions.KeepRange)).ToList();
                var near = await Task.WhenAll(checks).ConfigureAwait(false);
                lock (_tradeGate)
                {
                    for (var i = 0; i < open.Count; i++)
                    {
                        if (!near[i] && open[i].Status == TradeStatus.Open)
                        {
                            CloseTradeLocked(open[i], TradeCloseReasons.TooFar, null, 0);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "거래 확인 루프가 멈췄다");
        }
    }

    // ── 확인 도우미 ────────────────────────────────────────────

    /// <summary>둘이 같은 존(또는 이어진 이웃 존) · 그 거리 안에 있다 (존 틱이 위치를 답한다). 한쪽이라도 존에 없으면 false.</summary>
    private async Task<bool> WithinAsync(WorldPlayer a, WorldPlayer b, float range)
    {
        var positions = await Task.WhenAll(PositionOrNullAsync(a.Session.Id), PositionOrNullAsync(b.Session.Id)).ConfigureAwait(false);
        if (positions[0] is not { } pa || positions[1] is not { } pb || !Connected(pa, pb))
        {
            return false;
        }

        var (dx, dz) = (pa.WorldX - pb.WorldX, pa.WorldZ - pb.WorldZ);
        return dx * dx + dz * dz <= range * range;
    }

    /// <summary>접속해 있다 (이 서버 · 유예 중 아님).</summary>
    private bool Present(WorldPlayer player)
        => _players.TryGetValue(player.UserId, out var current) && current == player && player.DetachedUntil is null && player.Session.IsConnected;

    private static bool BagLoaded(WorldPlayer player)
    {
        if (player.Character is null)
        {
            return false;
        }

        lock (player)
        {
            return player.Items is not null;
        }
    }

    /// <summary>골드(원장 + 아직 반영 안 된 것)와 아이템을 그만큼 갖고 있다.</summary>
    private static byte Owns(WorldPlayer player, long gold, List<(ItemDefinition Item, long Count)> items)
    {
        lock (player)
        {
            if (player.Items is not { } bag)
            {
                return TradeResultCodes.Loading;
            }

            if (gold > player.WalletGold + Interlocked.Read(ref player.GoldEarned))
            {
                return TradeResultCodes.NotOwned;
            }

            foreach (var (item, count) in items)
            {
                if (bag.GetValueOrDefault(item.ResolvedCode) < count)
                {
                    return TradeResultCodes.NotOwned;
                }
            }
        }

        return TradeResultCodes.Ok;
    }

    private static long Owned(WorldPlayer player, string code)
    {
        lock (player)
        {
            return player.Items?.GetValueOrDefault(code) ?? 0;
        }
    }

    /// <summary>받을 것을 넣어도 가방 칸(<see cref="WorldCombatOptions.BagSlots"/>, 아이템 종류 수)을 넘지 않는다 — 내놓아 0 이 되는 종류는 칸이 빈다.</summary>
    private bool HasRoom(WorldPlayer receiver, List<(ItemDefinition Item, long Count)> incoming, List<(ItemDefinition Item, long Count)> outgoing)
    {
        if (Combat.BagSlots <= 0 || incoming.Count == 0)
        {
            return true;
        }

        lock (receiver)
        {
            if (receiver.Items is not { } bag)
            {
                return false;
            }

            var after = new Dictionary<string, long>(bag.Where(b => b.Value > 0), StringComparer.Ordinal);
            foreach (var (item, count) in outgoing)
            {
                after[item.ResolvedCode] = after.GetValueOrDefault(item.ResolvedCode) - count;
            }

            foreach (var (item, count) in incoming)
            {
                after[item.ResolvedCode] = after.GetValueOrDefault(item.ResolvedCode) + count;
            }

            return after.Count(a => a.Value > 0 && Combat.FindItem(a.Key) is not null) <= Combat.BagSlots;
        }
    }

    // ── 보내기 ────────────────────────────────────────────────

    private void SendTradeResult(WorldPlayer player, byte action, byte code, string name)
        => SendToPlayer(player, new TradeResult { Action = action, Code = code, Name = name });

    private void SendTradeStateLocked(TradeSession trade)
    {
        for (var side = 0; side < 2; side++)
        {
            var (mine, theirs) = (trade.Sides[side], trade.Sides[1 - side]);
            var partner = trade.Player(1 - side);
            var state = new TradeState
            {
                TradeId = trade.Id,
                PartnerId = partner.CharacterId,
                PartnerName = partner.ChatName,
                Version = trade.Version,
                MyGold = (uint)mine.Gold,
                MyLocked = mine.Locked,
                MyConfirmed = mine.Confirmed,
                TheirGold = (uint)theirs.Gold,
                TheirLocked = theirs.Locked,
                TheirConfirmed = theirs.Confirmed,
            };
            foreach (var (item, count) in mine.Items)
            {
                state.MyItems.Add(new ItemStack { ItemId = item.Id, Count = (uint)count });
            }

            foreach (var (item, count) in theirs.Items)
            {
                state.TheirItems.Add(new ItemStack { ItemId = item.Id, Count = (uint)count });
            }

            SendToPlayer(trade.Player(side), state);
        }
    }

    private enum TradeStatus
    {
        Requested,
        Open,
        Settling,
        Closed,
    }

    /// <summary>거래 하나 — 모든 필드는 <c>_tradeGate</c> 안에서 바꾼다 (주고받는 중에는 아무도 바꾸지 않는다).</summary>
    private sealed class TradeSession(string id, WorldPlayer a, WorldPlayer b, DateTimeOffset deadline)
    {
        public string Id { get; } = id;

        /// <summary>신청한 쪽 (side 0).</summary>
        public WorldPlayer A { get; } = a;

        /// <summary>받은 쪽 (side 1).</summary>
        public WorldPlayer B { get; } = b;

        public TradeStatus Status { get; set; }

        /// <summary>신청이면 답을 기다리는 끝, 창이면 열려 있을 수 있는 끝.</summary>
        public DateTimeOffset Deadline { get; set; } = deadline;

        public uint Version { get; set; }

        public long SettleStarted { get; set; }

        public TradeSide[] Sides { get; } = [new(), new()];

        public WorldPlayer Player(int side) => side == 0 ? A : B;

        public int SideOf(WorldPlayer player) => player == A ? 0 : player == B ? 1 : -1;
    }

    private sealed class TradeSide
    {
        public long Gold { get; set; }

        public List<(ItemDefinition Item, long Count)> Items { get; set; } = [];

        public bool Locked { get; set; }

        public bool Confirmed { get; set; }

        public bool IsEmpty => Gold == 0 && Items.Count == 0;
    }
}
