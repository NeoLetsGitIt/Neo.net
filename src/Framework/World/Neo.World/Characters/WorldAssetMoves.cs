using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;

namespace Neo.World.Characters;

/// <summary>골드와 아이템 묶음 (아이템은 원장 코드 → 개수).</summary>
public sealed record WorldAssets(long Gold, IReadOnlyDictionary<string, long> Items)
{
    public static readonly WorldAssets None = new(0, new Dictionary<string, long>());

    public bool IsEmpty => Gold == 0 && Items.Count == 0;
}

/// <summary>
/// 여러 소유자 사이의 옮기기를 모아 원장 작업 하나로 만든다 (우편 · 경매장, M10): 같은 소유자 · 자산의 변화는 합치고 0 은 뺀다.
/// 모두 되거나 하나도 안 된다.
/// </summary>
internal sealed class WorldAssetMoves
{
    private readonly Dictionary<(string Owner, string Kind, string Code), long> _net = [];

    /// <summary><paramref name="from"/> 에서 <paramref name="to"/> 로. to 가 null 이면 없앤다 (수수료), from 이 null 이면 만들어 낸다 (운영 지급).</summary>
    public WorldAssetMoves Move(string? from, string? to, string kind, string code, long amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        Add(from, kind, code, -amount);
        Add(to, kind, code, amount);
        return this;
    }

    public WorldAssetMoves Move(string? from, string? to, string goldCode, WorldAssets assets)
    {
        Move(from, to, AssetKinds.Currency, goldCode, assets.Gold);
        foreach (var (code, count) in assets.Items)
        {
            Move(from, to, AssetKinds.Item, code, count);
        }

        return this;
    }

    public bool IsEmpty => _net.Values.All(v => v == 0);

    /// <summary>작업 하나로. <paramref name="owner"/> 는 멱등 키의 소유자 — 변화가 있는 소유자여야 한다.</summary>
    public LedgerOperation ToOperation(string owner, string reason, string referenceId, Func<DbContext, CancellationToken, Task> alsoSave)
    {
        var changes = _net.Where(c => c.Value != 0).ToList();
        var operation = new LedgerOperation(owner, reason, referenceId, changes.Where(c => c.Key.Owner == owner).Select(c => new AssetChange(c.Key.Kind, c.Key.Code, c.Value)))
        {
            AlsoSave = alsoSave,
        };
        foreach (var other in changes.Where(c => c.Key.Owner != owner))
        {
            operation.OtherOwnerChanges.Add(new OwnedAssetChange(other.Key.Owner, new AssetChange(other.Key.Kind, other.Key.Code, other.Value)));
        }

        return operation;
    }

    private void Add(string? owner, string kind, string code, long delta)
    {
        if (owner is not null && delta != 0)
        {
            _net[(owner, kind, code)] = checked(_net.GetValueOrDefault((owner, kind, code)) + delta);
        }
    }
}

/// <summary>원장 작업과 함께 저장할 행(우편 · 경매)이 읽은 뒤에 바뀌었다 — 아무것도 저장되지 않았다. 다시 읽고 다시.</summary>
internal sealed class WorldRowChangedException() : Exception("원장 작업과 함께 저장할 행이 그 사이 바뀌었습니다.");

internal enum WorldLedgerOutcome
{
    /// <summary>반영했다.</summary>
    Applied,

    /// <summary>같은 참조 ID 로 전에 반영한 작업이다 (다른 서버가 먼저 했거나, 응답을 잃었다).</summary>
    Replayed,

    /// <summary>잔액이 모자란다 — 아무것도 바뀌지 않았다.</summary>
    Insufficient,

    /// <summary>함께 저장할 행이 바뀌었다 (<see cref="WorldRowChangedException"/>) — 아무것도 바뀌지 않았다.</summary>
    Changed,

    Busy,
}

internal static class WorldLedger
{
    /// <summary><see cref="ApplyAsync(Func{Task{Result{LedgerReceiptDto}}}, string, string, int, ILogger, CancellationToken)"/> — 원장 작업 하나를.</summary>
    public static Task<WorldLedgerOutcome> ApplyAsync(ILedgerService ledger, LedgerOperation operation, int attempts, ILogger logger, CancellationToken cancellationToken)
        => ApplyAsync(() => ledger.ApplyAsync(operation, cancellationToken), operation.Reason, operation.ReferenceId, attempts, logger, cancellationToken);

    /// <summary>
    /// 작업을 반영한다 — 월드의 모든 기능(거래 · 길드 · 창고 · 퀘스트 · 드롭 · 우편 · 경매)이 이 규칙 하나를 쓴다.
    /// 응답을 못 받으면(반영됐을 수도) 같은 작업을 같은 참조 ID 로 <paramref name="attempts"/> 번까지 다시 보낸다 — 원장이 한 번만 반영한다.
    /// 잔액 부족 · 거절은 다시 보내도 같으므로 바로 끝낸다. 마지막 시도의 예외는 그대로 던진다 (반영됐는지 모른다).
    /// </summary>
    public static async Task<WorldLedgerOutcome> ApplyAsync(
        Func<Task<Result<LedgerReceiptDto>>> operation, string reason, string referenceId, int attempts, ILogger logger, CancellationToken cancellationToken = default)
    {
        var unknown = false; // 앞 시도의 결과를 모른다
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = await operation().ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    // 이 호출 안에서 응답을 잃은 뒤의 Replayed 는 우리가 반영한 것이다
                    return result.Value!.Replayed && !unknown ? WorldLedgerOutcome.Replayed : WorldLedgerOutcome.Applied;
                }

                if (result.Error.Code == EconomyErrorCodes.InsufficientBalance)
                {
                    return WorldLedgerOutcome.Insufficient;
                }

                if (result.Error.Code != EconomyErrorCodes.Busy)
                {
                    logger.LogWarning("원장 작업 거절: {Reason} {Reference} {Code}", reason, referenceId, result.Error.Code);
                    return WorldLedgerOutcome.Busy;
                }
            }
            catch (WorldRowChangedException) when (!unknown || attempt >= attempts)
            {
                return WorldLedgerOutcome.Changed;
            }
            catch (WorldRowChangedException)
            {
                // 응답을 잃은 앞 시도가 방금 반영돼 행이 바뀐 것일 수 있다 — 한 번 더 보내 Replayed 인지 본다
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < attempts)
            {
                unknown = true;
                logger.LogWarning(ex, "원장 작업 오류 ({Attempt}/{Max}): {Reason} {Reference} — 같은 참조 ID 로 다시", attempt, attempts, reason, referenceId);
            }

            if (attempt >= attempts)
            {
                return WorldLedgerOutcome.Busy;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken).ConfigureAwait(false);
        }
    }
}
