using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Data.Sql;

namespace Neo.Data.EntityFramework;

/// <summary>
/// 생성한 EF 저장소(neo-codegen, <c>"data": "ef"</c> — docs/ENTITY_CODEGEN.md §11.5)가 쓰는 공통 동작.
/// 저장 프로시저 저장소와 같은 오류를 돌려준다: 없음 → NotFound, 유니크 위반 → Conflict(duplicate), 외래 키 위반 → Conflict(reference), CHECK 위반 → Validation(check, 400), 동시성 토큰 불일치 → PreconditionFailed(412).
/// </summary>
public static class EfStore
{
    /// <summary>
    /// 호출한 쪽의 트랜잭션에 참여한다 (null 이면 아무것도 하지 않는다). DbContext 와 같은 연결의 트랜잭션이어야 한다.
    /// </summary>
    public static async Task UseTransactionAsync(this DbContext db, DbTransaction? transaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (transaction is null || db.Database.CurrentTransaction?.GetDbTransaction() == transaction) return;
        await db.Database.UseTransactionAsync(transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 변경을 저장한다. 예상된 실패(유니크 · 외래 키 위반, 동시성 충돌)는 오류로 돌려주고 그 항목을 추적에서 뗀다 — 같은 범위의 다음 저장이 다시 실패하지 않게.
    /// 모르는 예외는 그대로 던진다.
    /// </summary>
    public static async Task<Error?> TrySaveChangesAsync(this DbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            Detach(ex);
            return Error.VersionMismatch();
        }
        catch (DbUpdateException ex) when (DbErrors.Translate(ex) is { } error)
        {
            Detach(ex);
            return error;
        }
    }

    /// <summary>
    /// CHECK 제약 위반과 같은 오류 (Validation, <c>check</c>, 400) — 입력이 DB 규칙에 맞지 않는다.
    /// 어느 필드가 왜 틀렸는지 알려 주려면 서비스 훅 OnValidate 에서 먼저 막는다.
    /// </summary>
    public static Error CheckViolation() => DbErrors.Check();

    /// <summary>
    /// 외래 키 위반과 같은 오류 (Conflict, <c>reference</c>) — 참조할 행이 없을 때. 소유자 필드가 있는 부모를 다른 사용자가 가리키면
    /// 생성 저장소가 이 오류를 돌려준다 (남의 행이 있는지 알려 주지 않도록 없는 행과 같게).
    /// </summary>
    public static Error ReferenceViolation() => DbErrors.Reference();

    /// <summary>행이 없을 때의 오류 — 저장 프로시저 저장소와 같은 문구 (<c>neo.error.not_found</c>: 대상, 키 값).</summary>
    public static Error NotFound(string subject, params object?[] keys)
        => Error.NotFound("not_found", NeoText.Get("neo.error.not_found", subject,
            string.Join(", ", keys.Where(k => k is not null).Select(k => Convert.ToString(k, CultureInfo.InvariantCulture)))));

    /// <summary>유니크(기본 키 포함) 위반인지 (<see cref="DbErrors"/>).</summary>
    public static bool IsDuplicateKey(Exception? exception) => DbErrors.Classify(exception) == DbErrorKind.Duplicate;

    /// <summary>외래 키 위반인지 — 참조 대상 없음 · 참조하는 행이 있어 삭제 불가 (<see cref="DbErrors"/>).</summary>
    public static bool IsReferenceViolation(Exception? exception) => DbErrors.Classify(exception) == DbErrorKind.Reference;

    /// <summary>CHECK 제약 위반인지 (<see cref="DbErrors"/>).</summary>
    public static bool IsCheckViolation(Exception? exception) => DbErrors.Classify(exception) == DbErrorKind.Check;

    private static void Detach(DbUpdateException exception)
    {
        foreach (var entry in exception.Entries)
            entry.State = EntityState.Detached;
    }
}
