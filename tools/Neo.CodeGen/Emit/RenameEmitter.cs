using System.Globalization;
using System.Security.Cryptography;
using System.Security;
using System.Text;
using Neo.CodeGen.Emit.MySql;
using Neo.CodeGen.Emit.PostgreSql;
using Neo.CodeGen.Locking;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Emit;

/// <summary>
/// 데이터를 보존하는 이름 변경 하나 (docs/ENTITY_CODEGEN.md §10.1). 잠금 파일과 비교해 id 가 같고 이름이 다른 테이블 · 컬럼.
/// OldColumn 이 null 이면 테이블 이름 변경 (OldTable → 현재 테이블), 아니면 현재 테이블의 컬럼 이름 변경 (OldColumn → Field).
/// </summary>
public sealed record RenameOp(DomainDef Domain, EntityDef Entity, string? OldTable, string? OldColumn, FieldDef? Field)
{
    public bool IsTable => OldColumn is null;
}

/// <summary>
/// 이름 변경을 엔진별로 기록한다 — SSDT 와 Atlas 는 이름이 바뀐 컬럼을 삭제 + 추가로 보므로 (데이터 손실) 생성기가 미리 알려 준다.
/// <list type="bullet">
/// <item>SQL Server: <c>.refactorlog</c> 에 Rename Refactor 항목 (SSDT 배포가 sp_rename 으로 바꾸고 대상 DB 의 __RefactorLog 에 기록)</item>
/// <item>PostgreSQL · MySQL · MariaDB: <c>migrations/&lt;시각&gt;_neo_rename.sql</c> 의 ALTER … RENAME + <c>atlas.sum</c> 갱신</item>
/// </list>
/// 잠금 파일이 같은 실행에서 갱신되므로 한 번만 기록된다. 되돌리는 rename 은 새 항목이다.
/// </summary>
public static class RenameEmitter
{
    public static IReadOnlyList<RenameOp> From(EntityModel model, IReadOnlyList<LockChange> changes)
    {
        var owners = model.Domains.SelectMany(d => d.Entities.Select(e => (Domain: d, Entity: e))).ToDictionary(x => x.Entity.Id);
        var ops = new List<RenameOp>();

        // 테이블 먼저 — 컬럼 변경은 새 테이블 이름으로 가리킨다
        foreach (var change in changes.Where(c => c.Kind == ChangeKind.EntityRenamed && c.OldName != c.NewName))
        {
            var (domain, entity) = owners[change.EntityId];
            ops.Add(new RenameOp(domain, entity, change.OldName, null, null));
        }
        foreach (var change in changes.Where(c => c.Kind == ChangeKind.FieldRenamed))
        {
            var (domain, entity) = owners[change.EntityId];
            ops.Add(new RenameOp(domain, entity, null, change.OldName, entity.Fields.Single(f => f.Id == change.FieldId)));
        }
        return ops;
    }

    // ───────────────────────── SQL Server (.refactorlog) ─────────────────────────

    private const string RefactorNamespace = "http://schemas.microsoft.com/sqlserver/dac/Serialization/2012/02";

    /// <summary>
    /// .refactorlog 에 Rename Refactor 항목을 더한다 (기존 내용 · 줄 끝은 그대로). Key 는 직전 잠금 파일 + 변경으로 정한다 —
    /// 같은 rename 을 다시 써도 한 번만 들어가고, 나중에 같은 이름으로 다시 바꾸면 다른 Key 가 된다.
    /// </summary>
    public static string RefactorLog(string? existing, IReadOnlyList<RenameOp> ops, string seed, DateTime now)
    {
        var nl = existing?.Contains("\r\n") != false ? "\r\n" : "\n";
        var text = existing ?? $"<?xml version=\"1.0\" encoding=\"utf-8\"?>{nl}<Operations Version=\"1.0\" xmlns=\"{RefactorNamespace}\">{nl}</Operations>";
        var close = text.LastIndexOf("</Operations>", StringComparison.Ordinal);
        if (close < 0) throw new InvalidOperationException(".refactorlog 에 </Operations> 가 없습니다.");

        var added = new StringBuilder();
        foreach (var op in ops)
        {
            var schema = SqlServer.SqlServerSyntax.Quote(op.Domain.Schema);
            var table = SqlServer.SqlServerSyntax.Quote(op.Entity.TableName);
            var (element, type, parent, parentType, newName) = op.IsTable
                ? ($"{schema}.{SqlServer.SqlServerSyntax.Quote(op.OldTable!)}", "SqlTable", schema, "SqlSchema", op.Entity.TableName)
                : ($"{schema}.{table}.{SqlServer.SqlServerSyntax.Quote(op.OldColumn!)}", op.Field!.IsComputed ? "SqlComputedColumn" : "SqlSimpleColumn",
                   $"{schema}.{table}", "SqlTable", op.Field.Name);

            var key = Key(seed, element, newName);
            if (text.Contains($"Key=\"{key}\"", StringComparison.OrdinalIgnoreCase)) continue;

            added.Append($"  <Operation Name=\"Rename Refactor\" Key=\"{key}\" ChangeDateTime=\"{now.ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture)}\">{nl}");
            added.Append($"    <Property Name=\"ElementName\" Value=\"{Xml(element)}\" />{nl}");
            added.Append($"    <Property Name=\"ElementType\" Value=\"{type}\" />{nl}");
            added.Append($"    <Property Name=\"ParentElementName\" Value=\"{Xml(parent)}\" />{nl}");
            added.Append($"    <Property Name=\"ParentElementType\" Value=\"{parentType}\" />{nl}");
            added.Append($"    <Property Name=\"NewName\" Value=\"{Xml(newName)}\" />{nl}");
            added.Append($"  </Operation>{nl}");
        }
        if (added.Length == 0) return text;

        // </Operations> 앞 줄 시작에 넣는다
        var lineStart = text.LastIndexOf('\n', close - 1) + 1;
        var before = text[..lineStart];
        if (lineStart == 0 || text[lineStart..close].Trim().Length > 0) before = text[..close] + nl;   // 같은 줄에 다른 내용이 있으면 줄을 바꾼다
        return before + added + text[close..];
    }

    private static string Xml(string value) => SecurityElement.Escape(value);

    private static Guid Key(string seed, string element, string newName)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"neo-codegen|{seed}|{element}|{newName}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    // ───────────────────────── PostgreSQL · MySQL · MariaDB (migrations/) ─────────────────────────

    /// <summary>Atlas 이름 규칙의 마이그레이션 파일 이름: &lt;yyyyMMddHHmmss&gt;_neo_rename.sql</summary>
    public static string MigrationName(DateTime now) => $"{now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}_neo_rename.sql";

    public static string Migration(Engine engine, IReadOnlyList<RenameOp> ops, string source)
    {
        var sb = new StringBuilder();
        sb.Append($"-- neo-codegen: 이름 변경 (모델 {source} 와 model.lock.json 의 비교 — docs/ENTITY_CODEGEN.md §10.1){'\n'}");
        sb.Append($"-- 데이터를 보존하도록 RENAME 으로 바꾼다. 남은 차이(제약 · 인덱스 이름 등)는 verify.ps1 -NewMigration 이 다음 마이그레이션으로 만든다.{'\n'}");
        Func<string, string> quote = engine == Engine.PostgreSql ? PostgreSqlEmitter.Quote : MySqlEmitter.Quote;
        foreach (var op in ops)
        {
            var table = quote(SnakeSql.Table(op.Entity));
            if (op.IsTable)
            {
                var old = quote(Naming.ToSnake(op.OldTable!));
                sb.Append(engine == Engine.PostgreSql ? $"ALTER TABLE {old} RENAME TO {table};\n" : $"RENAME TABLE {old} TO {table};\n");
            }
            else
            {
                sb.Append($"ALTER TABLE {table} RENAME COLUMN {quote(op.OldColumn!)} TO {quote(op.Field!.Name)};\n");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Atlas 의 atlas.sum (migrations/ 무결성 파일): 파일 이름 순서로 이름 + 내용을 이어 해시한 누적값과, 그 (이름, 해시) 목록의 해시.
    /// <c>atlas migrate hash</c> 와 같은 결과다.
    /// </summary>
    public static string AtlasSum(IEnumerable<(string Name, byte[] Content)> files)
    {
        using var running = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var entries = new List<(string Name, string Hash)>();
        foreach (var (name, content) in files.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            running.AppendData(Encoding.UTF8.GetBytes(name));
            running.AppendData(content);
            entries.Add((name, Convert.ToBase64String(running.GetCurrentHash())));
        }

        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, hash) in entries)
        {
            total.AppendData(Encoding.UTF8.GetBytes(name));
            total.AppendData(Encoding.UTF8.GetBytes(hash));
        }

        var sb = new StringBuilder($"h1:{Convert.ToBase64String(total.GetHashAndReset())}\n");
        foreach (var (name, hash) in entries) sb.Append($"{name} h1:{hash}\n");
        return sb.ToString();
    }
}
