using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Data.EntityFramework;
using Neo.Economy.Contracts;
using Neo.Economy.Outbox;
using Neo.Infrastructure.Messaging;

namespace Neo.Economy;

/// <summary>회원(또는 길드 등 소유자) 한 명의 자산 하나의 잔액. 동시성 토큰 <see cref="Version"/> 으로 동시 변경을 막는다.</summary>
public sealed class NeoAssetBalance
{
    public string OwnerId { get; set; } = string.Empty;

    public string Kind { get; set; } = AssetKinds.Currency;

    public string Code { get; set; } = string.Empty;

    /// <summary>잔액 — 원장 서비스는 0 미만으로 만들지 않는다.</summary>
    public long Amount { get; set; }

    /// <summary>바뀔 때마다 1 씩 오른다 (동시성 토큰 — 읽은 뒤 다른 요청이 바꿨으면 저장이 실패하고 다시 읽는다).</summary>
    public long Version { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>원장 작업 — (소유자, 사유, 참조 ID) 마다 하나. 같은 작업이 다시 오면 이 기록으로 알아챈다.</summary>
public sealed class NeoLedgerOperation
{
    public Guid Id { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string ReferenceId { get; set; } = string.Empty;

    /// <summary>변화 목록의 SHA-256 — 같은 참조 ID 로 다른 변화가 오면 409.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    public string? Note { get; set; }

    /// <summary>작업을 한 사람 (관리자 지급이면 관리자 ID, 서버 로직이면 비움).</summary>
    public string? ActorId { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>원장 한 줄 (덧붙이기만 — 고치거나 지우지 않는다).</summary>
public sealed class NeoLedgerEntry
{
    public long Id { get; set; }

    public Guid OperationId { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public string Kind { get; set; } = AssetKinds.Currency;

    public string Code { get; set; } = string.Empty;

    public long Delta { get; set; }

    public long BalanceAfter { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string ReferenceId { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public LedgerEntryDto ToDto() => new(Id, OperationId, Kind, Code, Delta, BalanceAfter, Reason, ReferenceId, CreatedAtUtc);
}

internal static class EconomyModel
{
    public const int OwnerMaxLength = 128;   // SQL Server 키 900바이트 안 (소유자 · 종류 · 코드 PK)
    public const int KindMaxLength = 16;
    public const int CodeMaxLength = 64;
    public const int ReasonMaxLength = 64;
    public const int ReferenceMaxLength = 128;
    public const int NoteMaxLength = 500;

    /// <summary>잔액 0 이상 CHECK 제약 이름.</summary>
    public const string BalanceCheckName = "CK_NeoAssetBalances_Amount_NonNegative";

    /// <summary>
    /// CHECK 식의 열 이름을 엔진에 맞게 감싼다. ModelBuilder 만으로는 공급자를 모르므로, 공급자 규칙이 모델을 만들 때 넣는
    /// "Relational:MaxIdentifierLength" 로 가른다: PostgreSQL 63 → "열" (대소문자 보존), MySQL · MariaDB 64 → `열`,
    /// 그 밖(SQL Server 128 · SQLite 없음) → [열].
    /// </summary>
    internal static string Quote(ModelBuilder builder, string column) => builder.Model.FindAnnotation("Relational:MaxIdentifierLength")?.Value switch
    {
        63 => "\"" + column + "\"",
        64 => "`" + column + "`",
        _ => "[" + column + "]",
    };

    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<NeoAssetBalance>(b =>
        {
            // 잔액은 0 이상 — 앱 검사(차감 전 확인)를 비켜 간 쓰기(직접 SQL · 다른 코드의 AlsoSave 등)도 DB 가 막는다
            b.ToTable("NeoAssetBalances", t => t.HasCheckConstraint(BalanceCheckName, Quote(builder, nameof(NeoAssetBalance.Amount)) + " >= 0"));
            b.HasKey(x => new { x.OwnerId, x.Kind, x.Code });
            b.Property(x => x.OwnerId).HasMaxLength(OwnerMaxLength);
            b.Property(x => x.Kind).HasMaxLength(KindMaxLength);
            b.Property(x => x.Code).HasMaxLength(CodeMaxLength);
            b.Property(x => x.Version).IsConcurrencyToken();
        });

        builder.Entity<NeoLedgerOperation>(b =>
        {
            b.ToTable("NeoLedgerOperations");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.OwnerId).IsRequired().HasMaxLength(OwnerMaxLength);
            b.Property(x => x.Reason).IsRequired().HasMaxLength(ReasonMaxLength);
            b.Property(x => x.ReferenceId).IsRequired().HasMaxLength(ReferenceMaxLength);
            b.Property(x => x.Fingerprint).IsRequired().HasMaxLength(64);
            b.Property(x => x.Note).HasMaxLength(NoteMaxLength);
            b.Property(x => x.ActorId).HasMaxLength(OwnerMaxLength);
            b.HasIndex(x => new { x.OwnerId, x.Reason, x.ReferenceId }).IsUnique();
        });

        builder.Entity<NeoLedgerEntry>(b =>
        {
            b.ToTable("NeoLedgerEntries");
            b.HasKey(x => x.Id);
            b.Property(x => x.OwnerId).IsRequired().HasMaxLength(OwnerMaxLength);
            b.Property(x => x.Kind).IsRequired().HasMaxLength(KindMaxLength);
            b.Property(x => x.Code).IsRequired().HasMaxLength(CodeMaxLength);
            b.Property(x => x.Reason).IsRequired().HasMaxLength(ReasonMaxLength);
            b.Property(x => x.ReferenceId).IsRequired().HasMaxLength(ReferenceMaxLength);
            b.HasIndex(x => new { x.OwnerId, x.Id });
            b.HasIndex(x => x.OperationId);
            b.HasOne<NeoLedgerOperation>().WithMany().HasForeignKey(x => x.OperationId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

/// <summary>원장 설정 (<c>Neo:Economy</c>).</summary>
public sealed class EconomyOptions
{
    public const string SectionName = "Neo:Economy";

    /// <summary>같은 자산에 동시 변경이 몰려 저장이 실패할 때 다시 읽고 시도하는 횟수. 넘으면 409 economy.busy. 기본 10.</summary>
    public int MaxConcurrencyRetries { get; set; } = 10;

    /// <summary>한 작업에 넣을 수 있는 변화 수. 기본 50.</summary>
    public int MaxChangesPerOperation { get; set; } = 50;

    /// <summary>작업마다 아웃박스에 <see cref="LedgerOperationApplied"/> 를 넣는다 (DbContext 에 AddNeoOutbox() 필요). 기본 false.</summary>
    public bool PublishOperationEvents { get; set; }

    /// <summary>관리자 API 역할. 기본 "Admin".</summary>
    public string AdminRole { get; set; } = "Admin";
}

/// <summary>원장 작업 하나 — 변화들은 모두 함께 반영되거나 하나도 반영되지 않는다.</summary>
public sealed class LedgerOperation
{
    public LedgerOperation(string ownerId, string reason, string referenceId, IEnumerable<AssetChange> changes)
    {
        OwnerId = ownerId;
        Reason = reason;
        ReferenceId = referenceId;
        Changes = changes.ToList();
    }

    public string OwnerId { get; }

    /// <summary>사유 코드 (예: "shop.purchase", "quest.reward"). 1~64자 <c>[A-Za-z0-9._:-]</c>.</summary>
    public string Reason { get; }

    /// <summary>
    /// 참조 ID — 같은 사유 안에서 이 작업을 가리키는 값 (주문 번호, 퀘스트 완료 ID, 요청의 Idempotency-Key 등).
    /// 같은 (소유자, 사유, 참조 ID) 는 한 번만 반영된다: 같은 변화로 다시 오면 처음 결과(Replayed), 다른 변화면 409.
    /// </summary>
    public string ReferenceId { get; }

    public IReadOnlyList<AssetChange> Changes { get; }

    /// <summary>
    /// 같은 작업으로 함께 바꿀 다른 소유자의 자산 (예: 플레이어 간 거래의 상대편 차감 · 지급). <see cref="Changes"/> 와 모두 함께 반영되거나 하나도 반영되지 않는다.
    /// 멱등 키는 그대로 작업 소유자(<see cref="OwnerId"/>) · 사유 · 참조 ID 이고, 원장 줄은 소유자마다 같은 사유 · 참조 ID 로 남는다.
    /// </summary>
    public IList<OwnedAssetChange> OtherOwnerChanges { get; } = new List<OwnedAssetChange>();

    public string? Note { get; init; }

    public string? ActorId { get; init; }

    /// <summary>같은 저장으로 아웃박스에 넣을 통합 이벤트 (작업이 저장될 때만 발행된다 — 다시 온 작업이면 넣지 않는다).</summary>
    public IList<IIntegrationEvent> Events { get; } = new List<IIntegrationEvent>();

    /// <summary>
    /// 같은 저장(트랜잭션)에 더할 변경 — 원장이 쓰는 DbContext 를 받는다 (예: 산 물건의 게임 상태). 동시 변경으로 다시 시도하면 새 DbContext 로 다시 불린다.
    /// </summary>
    public Func<DbContext, CancellationToken, Task>? AlsoSave { get; init; }
}

/// <summary>다른 소유자의 자산 변화 (<see cref="LedgerOperation.OtherOwnerChanges"/>).</summary>
public sealed record OwnedAssetChange(string OwnerId, AssetChange Change);

/// <summary>재화 · 아이템 원장 (DbContext 하나 위에서 — <c>AddNeoEconomy&lt;TContext&gt;()</c>).</summary>
public interface ILedgerService
{
    /// <summary>작업을 반영한다. 잔액이 모자라면 409 economy.insufficient_balance, 같은 참조 ID 로 다른 변화면 409 economy.reference_conflict.</summary>
    Task<Result<LedgerReceiptDto>> ApplyAsync(LedgerOperation operation, CancellationToken cancellationToken = default);

    Task<WalletDto> GetWalletAsync(string ownerId, CancellationToken cancellationToken = default);

    Task<long> GetBalanceAsync(string ownerId, string kind, string code, CancellationToken cancellationToken = default);

    /// <summary>원장 기록 (최근 것부터). before 를 주면 그 ID 보다 오래된 것.</summary>
    Task<LedgerPageDto> GetLedgerAsync(string ownerId, long? before = null, int take = 50, CancellationToken cancellationToken = default);
}

/// <summary>
/// 원장 작업이 저장될 때 아웃박스로 나가는 이벤트 (<see cref="EconomyOptions.PublishOperationEvents"/>).
/// 다른 서비스 · 실시간 알림이 잔액 변화를 받는다.
/// </summary>
[IntegrationEventName("neo.economy.operation_applied")]
public sealed record LedgerOperationApplied : IntegrationEvent
{
    public Guid OperationId { get; init; }

    public string OwnerId { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;

    public string ReferenceId { get; init; } = string.Empty;

    public IReadOnlyList<BalanceChange> Changes { get; init; } = [];

    public sealed record BalanceChange(string Kind, string Code, long Delta, long BalanceAfter);
}

internal sealed partial class LedgerService<TContext> : ILedgerService where TContext : DbContext
{
    private readonly IServiceScopeFactory _scopes;
    private readonly EconomyOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    public LedgerService(IServiceScopeFactory scopes, EconomyOptions options, TimeProvider clock, ILogger<LedgerService<TContext>> logger)
    {
        _scopes = scopes;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    public async Task<Result<LedgerReceiptDto>> ApplyAsync(LedgerOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (Validate(operation) is { } invalid) return invalid;
        var fingerprint = Fingerprint(operation);

        for (var attempt = 0; ; attempt++)
        {
            // 시도마다 새 DbContext — 실패한 시도의 추적 상태가 남지 않게, 호출한 쪽의 DbContext 와도 섞이지 않게.
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TContext>();

            var existing = await FindOperationAsync(db, operation, cancellationToken).ConfigureAwait(false);
            if (existing is not null) return await ReplayAsync(db, existing, fingerprint, cancellationToken).ConfigureAwait(false);

            var result = await TryApplyAsync(db, operation, fingerprint, cancellationToken).ConfigureAwait(false);
            if (result is not null) return result;

            if (attempt >= _options.MaxConcurrencyRetries)
            {
                _logger.LogWarning("원장 작업 {Reason}/{ReferenceId} ({Owner}) 를 동시 변경 때문에 {Attempts}번 시도하고도 반영하지 못했습니다", operation.Reason, operation.ReferenceId, operation.OwnerId, attempt + 1);
                return Error.Conflict(EconomyErrorCodes.Busy, NeoText.Get("economy.busy"));
            }
            // 경합 — 조금 기다렸다 다시 읽는다 (시도가 늘수록 조금 더, 서로 엇갈리게).
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(1, 10 + (attempt * 10))), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>한 번 시도한다. 저장 경합이면 null (다시 시도).</summary>
    private async Task<Result<LedgerReceiptDto>?> TryApplyAsync(TContext db, LedgerOperation operation, string fingerprint, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var owner = operation.OwnerId;
        var balances = db.Set<NeoAssetBalance>();
        var all = AllChanges(operation);
        var keys = all.Select(c => c.OwnerId + "\n" + c.Change.Kind + "\n" + c.Change.Code).ToHashSet(StringComparer.Ordinal);
        var codes = all.Select(c => c.Change.Code).Distinct().ToList();
        var owners = all.Select(c => c.OwnerId).Distinct().ToList();
        var current = (await (owners.Count == 1
                ? balances.Where(b => b.OwnerId == owner && codes.Contains(b.Code))
                : balances.Where(b => owners.Contains(b.OwnerId) && codes.Contains(b.Code))).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Where(b => keys.Contains(b.OwnerId + "\n" + b.Kind + "\n" + b.Code))
            .ToDictionary(b => b.OwnerId + "\n" + b.Kind + "\n" + b.Code, StringComparer.Ordinal);

        var record = new NeoLedgerOperation
        {
            Id = Guid.NewGuid(),
            OwnerId = owner,
            Reason = operation.Reason,
            ReferenceId = operation.ReferenceId,
            Fingerprint = fingerprint,
            Note = operation.Note,
            ActorId = operation.ActorId,
            CreatedAtUtc = now,
        };
        db.Set<NeoLedgerOperation>().Add(record);

        var entries = new List<NeoLedgerEntry>(all.Count);
        foreach (var (changeOwner, change) in all)
        {
            var key = changeOwner + "\n" + change.Kind + "\n" + change.Code;
            current.TryGetValue(key, out var balance);
            var before = balance?.Amount ?? 0;
            long after;
            try
            {
                after = checked(before + change.Delta);
            }
            catch (OverflowException)
            {
                return Error.Validation(NeoText.Get("economy.overflow", change.Code)) with { Code = EconomyErrorCodes.Overflow };
            }
            if (after < 0) return Insufficient(change, before, changeOwner == owner ? null : changeOwner);

            if (balance is null)
            {
                balances.Add(new NeoAssetBalance { OwnerId = changeOwner, Kind = change.Kind, Code = change.Code, Amount = after, Version = 1, UpdatedAtUtc = now });
            }
            else
            {
                balance.Amount = after;
                balance.Version++;
                balance.UpdatedAtUtc = now;
            }
            entries.Add(new NeoLedgerEntry
            {
                OperationId = record.Id,
                OwnerId = changeOwner,
                Kind = change.Kind,
                Code = change.Code,
                Delta = change.Delta,
                BalanceAfter = after,
                Reason = operation.Reason,
                ReferenceId = operation.ReferenceId,
                CreatedAtUtc = now,
            });
        }
        db.Set<NeoLedgerEntry>().AddRange(entries);

        if (operation.AlsoSave is not null) await operation.AlsoSave(db, cancellationToken).ConfigureAwait(false);
        foreach (var integrationEvent in operation.Events) db.AddOutboxEvent(integrationEvent, now);
        if (_options.PublishOperationEvents)
        {
            db.AddOutboxEvent(new LedgerOperationApplied
            {
                OperationId = record.Id,
                OwnerId = owner,
                Reason = operation.Reason,
                ReferenceId = operation.ReferenceId,
                Changes = entries.Where(e => e.OwnerId == owner).Select(e => new LedgerOperationApplied.BalanceChange(e.Kind, e.Code, e.Delta, e.BalanceAfter)).ToList(),
                OccurredAtUtc = now,
            }, now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;   // 읽은 뒤 다른 요청이 잔액을 바꿨다
        }
        catch (DbUpdateException ex) when (EfStore.IsDuplicateKey(ex))
        {
            return null;   // 같은 잔액 행을 동시에 처음 만들었거나, 같은 작업이 동시에 왔다 — 다시 읽으면 갈린다
        }
        catch (DbUpdateException ex) when (EfStore.IsCheckViolation(ex))
        {
            // 잔액 0 이상 CHECK 제약 — 앞의 검사를 비켜 간 쓰기(AlsoSave 가 다른 잔액을 바꾸는 등)가 음수를 만들었다. 아무것도 저장되지 않았다.
            return NegativeBalance(db);
        }

        return Result.Success(new LedgerReceiptDto(record.Id, false, entries.Select(e => e.ToDto()).ToList()));
    }

    private static Task<NeoLedgerOperation?> FindOperationAsync(TContext db, LedgerOperation operation, CancellationToken cancellationToken)
        => db.Set<NeoLedgerOperation>().AsNoTracking()
            .FirstOrDefaultAsync(o => o.OwnerId == operation.OwnerId && o.Reason == operation.Reason && o.ReferenceId == operation.ReferenceId, cancellationToken);

    private static async Task<Result<LedgerReceiptDto>> ReplayAsync(TContext db, NeoLedgerOperation existing, string fingerprint, CancellationToken cancellationToken)
    {
        if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
            return Error.Conflict(EconomyErrorCodes.ReferenceConflict, NeoText.Get("economy.reference_conflict"));
        var entries = await db.Set<NeoLedgerEntry>().AsNoTracking()
            .Where(e => e.OperationId == existing.Id).OrderBy(e => e.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success(new LedgerReceiptDto(existing.Id, true, entries.Select(e => e.ToDto()).ToList()));
    }

    public async Task<WalletDto> GetWalletAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var rows = await db.Set<NeoAssetBalance>().AsNoTracking()
            .Where(b => b.OwnerId == ownerId && b.Amount != 0)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        List<BalanceDto> Of(string kind) => rows.Where(r => r.Kind == kind).OrderBy(r => r.Code, StringComparer.Ordinal).Select(r => new BalanceDto(r.Kind, r.Code, r.Amount)).ToList();
        return new WalletDto(ownerId, Of(AssetKinds.Currency), Of(AssetKinds.Item));
    }

    public async Task<long> GetBalanceAsync(string ownerId, string kind, string code, CancellationToken cancellationToken = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        return await db.Set<NeoAssetBalance>().AsNoTracking()
            .Where(b => b.OwnerId == ownerId && b.Kind == kind && b.Code == code)
            .Select(b => b.Amount).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<LedgerPageDto> GetLedgerAsync(string ownerId, long? before = null, int take = 50, CancellationToken cancellationToken = default)
    {
        take = Math.Clamp(take, 1, 200);
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var query = db.Set<NeoLedgerEntry>().AsNoTracking().Where(e => e.OwnerId == ownerId);
        if (before is { } b) query = query.Where(e => e.Id < b);
        var rows = await query.OrderByDescending(e => e.Id).Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var more = rows.Count > take;
        var page = rows.Take(take).Select(e => e.ToDto()).ToList();
        return new LedgerPageDto(page, more ? page[^1].Id : null);
    }

    private Error? Validate(LedgerOperation operation)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string field, string message) => errors[field] = [message];

        if (string.IsNullOrWhiteSpace(operation.OwnerId) || operation.OwnerId.Length > EconomyModel.OwnerMaxLength)
            Add("ownerId", NeoText.Get("economy.owner_required"));
        if (!IsCode(operation.Reason, EconomyModel.ReasonMaxLength))
            Add("reason", NeoText.Get("economy.reason_invalid"));
        if (string.IsNullOrWhiteSpace(operation.ReferenceId) || operation.ReferenceId.Length > EconomyModel.ReferenceMaxLength)
            Add("referenceId", NeoText.Get("economy.reference_invalid"));
        if (operation.Note is { Length: > EconomyModel.NoteMaxLength })
            Add("note", NeoText.Get("economy.note_too_long", EconomyModel.NoteMaxLength));

        if (operation.Changes.Count == 0 || operation.Changes.Count > _options.MaxChangesPerOperation)
        {
            Add("changes", NeoText.Get("economy.changes_required", _options.MaxChangesPerOperation));
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < operation.Changes.Count; i++)
            {
                var change = operation.Changes[i];
                if (change is not null && !seen.Add(operation.OwnerId + "\n" + change.Kind + "\n" + change.Code))
                {
                    Add($"changes[{i}]", NeoText.Get("economy.change_duplicate", change.Kind + ":" + change.Code));
                    continue;
                }
                if (change is null)
                    Add($"changes[{i}]", NeoText.Get("economy.code_invalid"));
                else if (!AssetKinds.IsValid(change.Kind))
                    Add($"changes[{i}].kind", NeoText.Get("economy.kind_invalid"));
                else if (!IsCode(change.Code, EconomyModel.CodeMaxLength))
                    Add($"changes[{i}].code", NeoText.Get("economy.code_invalid"));
                else if (change.Delta == 0)
                    Add($"changes[{i}].delta", NeoText.Get("economy.delta_invalid"));
            }

            if (operation.Changes.Count + operation.OtherOwnerChanges.Count > _options.MaxChangesPerOperation)
                Add("otherOwnerChanges", NeoText.Get("economy.changes_required", _options.MaxChangesPerOperation));
            for (var i = 0; i < operation.OtherOwnerChanges.Count; i++)
            {
                var other = operation.OtherOwnerChanges[i];
                var change = other?.Change;
                if (other is null || change is null)
                    Add($"otherOwnerChanges[{i}]", NeoText.Get("economy.code_invalid"));
                else if (string.IsNullOrWhiteSpace(other.OwnerId) || other.OwnerId.Length > EconomyModel.OwnerMaxLength)
                    Add($"otherOwnerChanges[{i}].ownerId", NeoText.Get("economy.owner_required"));
                else if (!AssetKinds.IsValid(change.Kind))
                    Add($"otherOwnerChanges[{i}].kind", NeoText.Get("economy.kind_invalid"));
                else if (!IsCode(change.Code, EconomyModel.CodeMaxLength))
                    Add($"otherOwnerChanges[{i}].code", NeoText.Get("economy.code_invalid"));
                else if (change.Delta == 0)
                    Add($"otherOwnerChanges[{i}].delta", NeoText.Get("economy.delta_invalid"));
                else if (!seen.Add(other.OwnerId + "\n" + change.Kind + "\n" + change.Code))
                    Add($"otherOwnerChanges[{i}]", NeoText.Get("economy.change_duplicate", other.OwnerId + ":" + change.Kind + ":" + change.Code));
            }
        }
        return errors.Count == 0 ? null : Error.Validation(NeoText.Get("neo.error.validation"), errors);
    }

    private static bool IsCode(string? value, int maxLength)
        => !string.IsNullOrEmpty(value) && value.Length <= maxLength && CodePattern().IsMatch(value);

    [GeneratedRegex("^[A-Za-z0-9._:-]+$")]
    private static partial Regex CodePattern();

    internal static string Fingerprint(IEnumerable<AssetChange> changes)
    {
        var text = string.Join("\n", changes.Select(c => $"{c.Kind}|{c.Code}|{c.Delta}").Order(StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>작업 소유자만 바꾸면 예전과 같은 값 (이미 저장된 작업과 비교), 다른 소유자가 있으면 그 변화도 넣는다.</summary>
    internal static string Fingerprint(LedgerOperation operation)
    {
        if (operation.OtherOwnerChanges.Count == 0) return Fingerprint(operation.Changes);
        var text = string.Join("\n", operation.Changes.Select(c => $"{c.Kind}|{c.Code}|{c.Delta}")
            .Concat(operation.OtherOwnerChanges.Select(o => $"@{o.OwnerId}|{o.Change.Kind}|{o.Change.Code}|{o.Change.Delta}"))
            .Order(StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static List<(string OwnerId, AssetChange Change)> AllChanges(LedgerOperation operation)
        => operation.Changes.Select(c => (operation.OwnerId, c)).Concat(operation.OtherOwnerChanges.Select(o => (o.OwnerId, o.Change))).ToList();

    /// <summary>CHECK 제약 위반 → 잔액 부족 오류 (추적 중인 잔액 가운데 음수가 된 첫 행으로).</summary>
    private Error NegativeBalance(TContext db)
    {
        var negative = db.ChangeTracker.Entries<NeoAssetBalance>().FirstOrDefault(e => e.Entity.Amount < 0);
        if (negative is null)
        {
            _logger.LogWarning("원장 저장이 잔액 CHECK 제약에 걸렸지만 음수 잔액 행을 찾지 못했습니다");
            return new Error(EconomyErrorCodes.InsufficientBalance, NeoText.Get("economy.insufficient_balance", "?", 0, 0), ErrorType.Conflict);
        }

        var available = negative.State == EntityState.Added ? 0 : negative.Property(b => b.Amount).OriginalValue;
        var balance = negative.Entity;
        _logger.LogWarning("원장 저장이 잔액 CHECK 제약에 걸렸습니다: {Owner} {Kind}/{Code} {Before} → {After}", balance.OwnerId, balance.Kind, balance.Code, available, balance.Amount);
        return Insufficient(new AssetChange(balance.Kind, balance.Code, balance.Amount - available), available, null);
    }

    private static Error Insufficient(AssetChange change, long available, string? otherOwner)
    {
        var extensions = new Dictionary<string, object?>
        {
            [EconomyProblemFields.Kind] = change.Kind,
            [EconomyProblemFields.Code] = change.Code,
            [EconomyProblemFields.Required] = -change.Delta,
            [EconomyProblemFields.Available] = available,
        };
        if (otherOwner is not null) extensions[EconomyProblemFields.Owner] = otherOwner;
        return new Error(EconomyErrorCodes.InsufficientBalance, NeoText.Get("economy.insufficient_balance", change.Code, -change.Delta, available), ErrorType.Conflict)
        {
            Extensions = extensions,
        };
    }
}
