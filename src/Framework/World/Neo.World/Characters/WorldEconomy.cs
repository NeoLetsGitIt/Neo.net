using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;

namespace Neo.World.Characters;

/// <summary>
/// 월드의 가치 있는 자산 (§7 · §11-E): 골드와 거래 가능한 아이템은 모두 <c>Neo.Economy</c> 원장이 정본이다 (소유자 = 캐릭터 ID).
/// 귀속 아이템 · 소모품은 캐릭터 진행(<see cref="CharacterProgress.Bound"/>)에 둔다.
/// </summary>
public interface IWorldEconomy
{
    /// <summary>골드 드롭 (존 틱에서 불러도 된다 — 메모리에 모았다가 <see cref="WorldPersistenceOptions.GoldFlushInterval"/> 마다 · 퇴장 때 원장 작업 하나로).</summary>
    void AddGold(string characterId, long amount);

    /// <summary>아직 원장에 반영하지 않은 골드 (반영 중인 것 포함).</summary>
    long PendingGold(string characterId);

    /// <summary>모은 골드를 지금 원장에 반영한다. 실패하면 false — 같은 참조 ID 로 다음에 다시 (한 번만 반영).</summary>
    Task<bool> FlushGoldAsync(string characterId, CancellationToken cancellationToken = default);

    /// <summary>거래 가능한 아이템 · 재화의 지급 · 회수 (퀘스트 보상, 상점, 강화 결과 등) — 바로, 원자적으로. 참조 ID 로 한 번만.</summary>
    Task<Result<LedgerReceiptDto>> ChangeAsync(string characterId, string reason, string referenceId, IEnumerable<AssetChange> changes, CancellationToken cancellationToken = default);

    /// <summary>플레이어 간 거래: 양쪽 차감 · 지급을 원장 작업 하나로 (모두 반영되거나 하나도 안 된다). 참조 ID = 거래 ID.</summary>
    Task<Result<LedgerReceiptDto>> TradeAsync(WorldTrade trade, CancellationToken cancellationToken = default);

    Task<WalletDto> GetWalletAsync(string characterId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 한 소유자에서 다른 소유자로 옮긴다 (길드 금고 · 계정 창고, M9): <paramref name="from"/> 에서 빼고 <paramref name="to"/> 에 더하는 원장 작업 하나 (여러 소유자 — 모두 되거나 하나도 안 된다).
    /// <paramref name="assets"/> 는 옮길 양(0 보다 큰). 참조 ID 로 한 번만 — 응답을 못 받았으면 같은 참조 ID 로 다시.
    /// </summary>
    Task<Result<LedgerReceiptDto>> MoveAsync(string reason, string referenceId, string from, string to, IReadOnlyList<AssetChange> assets, CancellationToken cancellationToken = default);
}

/// <summary>거래 한쪽이 내놓는 것.</summary>
public sealed record WorldTradeOffer(string CharacterId, long Gold = 0, IReadOnlyDictionary<string, long>? Items = null);

/// <summary>두 캐릭터의 거래. <see cref="TradeId"/> 가 원장 참조 ID (같은 거래를 다시 보내도 한 번만).</summary>
public sealed record WorldTrade(string TradeId, WorldTradeOffer A, WorldTradeOffer B);

/// <summary>원장 사유 코드.</summary>
public static class WorldLedgerReasons
{
    /// <summary>몬스터 골드 드롭을 모은 것.</summary>
    public const string Loot = "world.loot";

    public const string Trade = "world.trade";

    /// <summary>퀘스트 반납 (모은 아이템을 내고 보상을 받는다).</summary>
    public const string Quest = "world.quest";

    /// <summary>길드 만들기 비용 · 금고 넣기 · 꺼내기 (M9).</summary>
    public const string Guild = "world.guild";

    /// <summary>계정 창고 넣기 · 꺼내기 (M9).</summary>
    public const string Storage = "world.storage";

    /// <summary>우편 보내기 · 받기 · 반송 (M10).</summary>
    public const string Mail = "world.mail";

    /// <summary>경매 올리기 · 입찰 · 구매 · 정산 (M10).</summary>
    public const string Auction = "world.auction";
}

/// <summary>
/// <see cref="IWorldEconomy"/> 를 <see cref="ILedgerService"/> 위에. 골드는 캐릭터별로 모아 참조 ID
/// <c>{서버}:{캐릭터}:{실행}.{번호}</c> 로 반영한다 — 반영이 실패하면(원장 응답을 못 받은 경우 포함) 같은 참조 ID 로 다시 보내 원장이 한 번만 반영한다.
/// 실행 ID 는 프로세스마다 새로 만든다 (같은 서버 ID 로 다시 시작해도 번호가 겹치지 않게).
/// </summary>
internal sealed class LedgerWorldEconomy(ILedgerService ledger, WorldPersistenceOptions options, ILogger<LedgerWorldEconomy> logger) : IWorldEconomy
{
    private readonly ConcurrentDictionary<string, GoldAccount> _accounts = new(StringComparer.Ordinal);
    private readonly string _run = Convert.ToHexString(Guid.NewGuid().ToByteArray(), 0, 4).ToLowerInvariant();
    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;
    private volatile bool _abandoned;
    private long _sequence; // 참조 ID 번호 — 프로세스 전체에서 하나씩 (계정은 퇴장 때 내려가므로 계정마다 세면 다시 들어온 캐릭터가 같은 번호를 쓴다)

    public string ServerId { get; set; } = "world";

    public void Start() => _loop = Task.Run(() => LoopAsync(_stopping.Token));

    /// <summary>멈추고 남은 골드를 모두 반영한다.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        if (!_abandoned)
        {
            foreach (var id in _accounts.Keys.ToList())
            {
                await ReleaseAsync(id).ConfigureAwait(false);
            }
        }
    }

    /// <summary>프로세스가 죽은 것처럼 — 모은 골드를 반영하지 않고 버린다 (테스트).</summary>
    public void Abandon()
    {
        _abandoned = true;
        _stopping.Cancel();
    }

    public void AddGold(string characterId, long amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        var account = _accounts.GetOrAdd(characterId, _ => new GoldAccount());
        lock (account)
        {
            account.Pending = checked(account.Pending + amount);
            account.Leaving = false;
        }
    }

    public long PendingGold(string characterId)
    {
        if (!_accounts.TryGetValue(characterId, out var account))
        {
            return 0;
        }

        lock (account)
        {
            return account.Pending + account.InFlight;
        }
    }

    public async Task<bool> FlushGoldAsync(string characterId, CancellationToken cancellationToken = default)
    {
        if (_abandoned || !_accounts.TryGetValue(characterId, out var account))
        {
            return !_abandoned;
        }

        await account.Flushing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long amount;
            string reference;
            lock (account)
            {
                if (account.InFlightReference is null)
                {
                    if (account.Pending == 0)
                    {
                        return true;
                    }

                    // 이번에 보낼 양과 참조 ID 를 정해 둔다 — 실패하면 같은 것으로 다시
                    account.InFlight = account.Pending;
                    account.Pending = 0;
                    account.InFlightReference = $"{ServerId}:{characterId}:{_run}.{Interlocked.Increment(ref _sequence)}";
                }

                amount = account.InFlight;
                reference = account.InFlightReference;
            }

            Result<LedgerReceiptDto> result;
            try
            {
                result = await ledger.ApplyAsync(new LedgerOperation(characterId, WorldLedgerReasons.Loot, reference, [AssetChange.Currency(options.GoldCode, amount)]), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "골드 반영 실패: {Character} {Amount} ({Reference}) — 같은 참조 ID 로 다시", characterId, amount, reference);
                return false;
            }

            if (!result.IsSuccess)
            {
                logger.LogWarning("골드 반영 실패: {Character} {Amount} ({Reference}): {Code} — 같은 참조 ID 로 다시", characterId, amount, reference, result.Error.Code);
                return false;
            }

            lock (account)
            {
                account.InFlight = 0;
                account.InFlightReference = null;
            }

            return true;
        }
        finally
        {
            account.Flushing.Release();
        }
    }

    /// <summary>퇴장: 모은 골드를 반영하고 계정을 내린다. 실패하면 남겨 두고 주기 반영이 다시 시도한다.</summary>
    public async Task<bool> ReleaseAsync(string characterId)
    {
        if (!_accounts.TryGetValue(characterId, out var account))
        {
            return true;
        }

        lock (account)
        {
            account.Leaving = true;
        }

        var flushed = await FlushGoldAsync(characterId).ConfigureAwait(false);
        lock (account)
        {
            if (flushed && account.Leaving && account.Pending == 0 && account.InFlightReference is null)
            {
                _accounts.TryRemove(new KeyValuePair<string, GoldAccount>(characterId, account));
            }
        }

        return flushed;
    }

    public Task<Result<LedgerReceiptDto>> ChangeAsync(string characterId, string reason, string referenceId, IEnumerable<AssetChange> changes, CancellationToken cancellationToken = default)
        => ledger.ApplyAsync(new LedgerOperation(characterId, reason, referenceId, changes), cancellationToken);

    public Task<Result<LedgerReceiptDto>> TradeAsync(WorldTrade trade, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trade);
        if (trade.A.CharacterId == trade.B.CharacterId)
        {
            return Task.FromResult<Result<LedgerReceiptDto>>(Error.Validation("같은 캐릭터끼리는 거래할 수 없습니다."));
        }

        // 한쪽이 내놓는 것은 그쪽에서 빼고 상대에게 더한다 — 자산마다 합쳐 0 이 아닌 것만
        var net = new Dictionary<(string Owner, string Kind, string Code), long>();
        void Add(string owner, string kind, string code, long delta)
        {
            if (delta != 0)
            {
                net[(owner, kind, code)] = checked(net.GetValueOrDefault((owner, kind, code)) + delta);
            }
        }

        foreach (var (from, to) in new[] { (trade.A, trade.B), (trade.B, trade.A) })
        {
            if (from.Gold < 0 || (from.Items?.Values.Any(v => v < 0) ?? false))
            {
                return Task.FromResult<Result<LedgerReceiptDto>>(Error.Validation("거래 수량은 0 이상이어야 합니다."));
            }

            Add(from.CharacterId, AssetKinds.Currency, options.GoldCode, -from.Gold);
            Add(to.CharacterId, AssetKinds.Currency, options.GoldCode, from.Gold);
            foreach (var (code, count) in from.Items ?? new Dictionary<string, long>())
            {
                Add(from.CharacterId, AssetKinds.Item, code, -count);
                Add(to.CharacterId, AssetKinds.Item, code, count);
            }
        }

        var changes = net.Where(c => c.Value != 0).ToList();
        if (changes.Count == 0)
        {
            return Task.FromResult<Result<LedgerReceiptDto>>(Error.Validation("거래할 것이 없습니다."));
        }

        var operation = new LedgerOperation(
            trade.A.CharacterId,
            WorldLedgerReasons.Trade,
            trade.TradeId,
            changes.Where(c => c.Key.Owner == trade.A.CharacterId).Select(c => new AssetChange(c.Key.Kind, c.Key.Code, c.Value)));
        foreach (var other in changes.Where(c => c.Key.Owner != trade.A.CharacterId))
        {
            operation.OtherOwnerChanges.Add(new OwnedAssetChange(other.Key.Owner, new AssetChange(other.Key.Kind, other.Key.Code, other.Value)));
        }

        if (operation.Changes.Count == 0)
        {
            // A 쪽에 변화가 없다 (B 만 준 거래) — B 를 작업 소유자로
            operation = new LedgerOperation(trade.B.CharacterId, WorldLedgerReasons.Trade, trade.TradeId, changes.Select(c => new AssetChange(c.Key.Kind, c.Key.Code, c.Value)));
        }

        return ledger.ApplyAsync(operation, cancellationToken);
    }

    public Task<WalletDto> GetWalletAsync(string characterId, CancellationToken cancellationToken = default)
        => ledger.GetWalletAsync(characterId, cancellationToken);

    public Task<Result<LedgerReceiptDto>> MoveAsync(string reason, string referenceId, string from, string to, IReadOnlyList<AssetChange> assets, CancellationToken cancellationToken = default)
    {
        if (from == to || assets.Count == 0 || assets.Any(a => a.Delta <= 0))
        {
            return Task.FromResult<Result<LedgerReceiptDto>>(Error.Validation("옮길 것이 없거나 수량이 0 이하입니다."));
        }

        var operation = new LedgerOperation(from, reason, referenceId, assets.Select(a => new AssetChange(a.Kind, a.Code, -a.Delta)));
        foreach (var asset in assets)
        {
            operation.OtherOwnerChanges.Add(new OwnedAssetChange(to, asset));
        }

        return ledger.ApplyAsync(operation, cancellationToken);
    }

    private async Task LoopAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(options.GoldFlushInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false))
            {
                foreach (var (id, account) in _accounts.ToList())
                {
                    bool leaving;
                    lock (account)
                    {
                        leaving = account.Leaving;
                    }

                    if (leaving)
                    {
                        await ReleaseAsync(id).ConfigureAwait(false);
                    }
                    else
                    {
                        await FlushGoldAsync(id, stopping).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private sealed class GoldAccount
    {
        public long Pending;
        public long InFlight;
        public string? InFlightReference;
        public bool Leaving;
        public readonly SemaphoreSlim Flushing = new(1, 1);
    }
}
