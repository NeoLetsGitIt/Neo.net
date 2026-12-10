using System.Text;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;
using static Neo.CodeGen.Emit.SnakeSql;

namespace Neo.CodeGen.Emit.MySql;

/// <summary>
/// MySQL · MariaDB 출력 (database/CommonDB.MySql · CommonDB.MariaDB):
///   schema/&lt;테이블&gt;.g.sql          — 테이블 · 제약 · 인덱스 · COMMENT (Atlas 의 비교 기준)
///   programmable/&lt;프로시저&gt;.g.sql   — CRUD 프로시저 (DbUp 이 매번 다시 만든다)
/// 프로시저는 기본값이 없어 <c>CALL usp_…(@p_a, …)</c> 로 모든 입력을 순서대로 받는다 (인자가 없으면 NULL — Neo.Data.MySql 의 dialect).
/// 결과는 행, OUTPUT 은 행의 열, 오류 코드는 <c>SIGNAL SQLSTATE '&lt;접두어&gt;00n'</c> (MYSQL_ERRNO 5000n).
/// 두 엔진의 차이: 기본 정렬(utf8mb4_0900_ai_ci / utf8mb4_uca1400_ai_ci), 프로시저 교체(DROP + CREATE / CREATE OR REPLACE).
/// </summary>
public sealed class MySqlEmitter(EntityModel model, Func<SourceLocation, string> sourceOf, Engine engine)
{
    public const string MySqlOutput = "mysql";
    public const string MariaDbOutput = "mariadb";

    private const string Nl = "\n";

    private bool IsMariaDb => engine == Engine.MariaDb;

    private string OutputName => IsMariaDb ? MariaDbOutput : MySqlOutput;

    private string DefaultCollation => IsMariaDb ? "utf8mb4_uca1400_ai_ci" : "utf8mb4_0900_ai_ci";

    public (IReadOnlyList<GeneratedFile> Schema, IReadOnlyList<GeneratedFile> Programmable) Emit()
    {
        var schema = new List<GeneratedFile>();
        var programmable = new List<GeneratedFile>();
        foreach (var domain in model.Domains)
        {
            foreach (var entity in domain.Entities)
            {
                schema.Add(File(Table(entity), CreateTable(domain, entity)));
                foreach (var op in CrudShape.Ops(entity))
                {
                    var name = Procedure(Naming.CrudProcedure(domain, entity, op));
                    programmable.Add(File(name, Proc(domain, entity, op, name)));
                }
                foreach (var unique in CrudShape.Lookups(entity))
                {
                    var name = Procedure(Naming.LookupProcedure(domain, entity, unique));
                    programmable.Add(File(name, Lookup(domain, entity, unique, name)));
                }
            }
            if (ForeignKeys(domain, Quote, GeneratedText.SqlHeader(sourceOf(domain.Location), $"도메인 {domain.Name} 외래 키")) is { } foreignKeys)
                schema.Add(File(ForeignKeyFile(domain), foreignKeys));
        }
        return (schema, programmable);
    }

    private GeneratedFile File(string name, string content) => new(OutputName, $"{name}.g.sql", GeneratedText.Normalize(content));

    // ───────────────────────── 문법 ─────────────────────────

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "asc", "call", "change", "char", "check", "column", "condition", "constraint", "default", "delete", "desc", "from",
        "group", "index", "insert", "int", "interval", "key", "keys", "leave", "limit", "match", "option", "order", "primary",
        "range", "rank", "read", "references", "release", "replace", "row", "rows", "schema", "select", "show", "signal",
        "status", "table", "type", "unique", "update", "usage", "use", "user", "value", "values", "where", "with",
    };

    public static string Quote(string name) => Reserved.Contains(name) ? $"`{name}`" : name;

    private string Type(FieldDef field)
        => field.DbTypes.TryGetValue(engine, out var overridden) ? overridden : Type(CrudShape.Resolve(field.Type, model));

    public static string Type(LogicalType type) => type.Kind switch
    {
        TypeKind.Bool => "TINYINT(1)",
        TypeKind.UInt8 => "TINYINT UNSIGNED",
        TypeKind.Int16 => "SMALLINT",
        TypeKind.Int32 => "INT",
        TypeKind.Int64 => "BIGINT",
        TypeKind.Float32 => "FLOAT",
        TypeKind.Float64 => "DOUBLE",
        TypeKind.Decimal => $"DECIMAL({type.Precision},{type.Scale})",
        TypeKind.String => type.Length == LogicalType.Max ? "LONGTEXT" : $"VARCHAR({type.Length})",
        TypeKind.SysName => "VARCHAR(288)",   // USER() = 계정(32)@호스트(255)
        TypeKind.DateTime or TypeKind.DateTimeOffset => type.Precision is null or 0 ? "DATETIME" : $"DATETIME({type.Precision})",
        TypeKind.Date => "DATE",
        TypeKind.Guid => "CHAR(36)",
        TypeKind.Binary => type.Length == LogicalType.Max ? "LONGBLOB" : $"VARBINARY({type.Length})",
        TypeKind.Json => "JSON",
        TypeKind.RowVersion => "BIGINT",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>값 식 (INSERT · COALESCE 에 쓴다).</summary>
    private static string ValueExpression(DefaultKeyword keyword, LogicalType type) => keyword switch
    {
        // 세션 시간대와 상관없이 UTC (CURRENT_TIMESTAMP 는 세션 지역 시각)
        DefaultKeyword.UtcNow when type.Kind == TypeKind.Date => "UTC_DATE()",
        DefaultKeyword.UtcNow =>type.Precision is null or 0 ? "UTC_TIMESTAMP()" : $"UTC_TIMESTAMP({type.Precision})",
        DefaultKeyword.CurrentUser => "USER()",
        DefaultKeyword.ClientHost => "SUBSTRING_INDEX(USER(), '@', -1)",
        DefaultKeyword.NewId => "UUID()",
        _ => throw new ArgumentOutOfRangeException(nameof(keyword)),
    };

    /// <summary>
    /// 테이블의 DEFAULT 절. 접속 계정 · 호스트는 기본값 식으로 쓰지 않고 프로시저가 채운다 (손으로 쓴 스크립트와 같은 규칙) → null.
    /// </summary>
    private string? TableDefault(FieldDef f)
    {
        if (f.Default is { } k)
        {
            var type = CrudShape.Resolve(f.Type, model);
            return k switch
            {
                DefaultKeyword.UtcNow or DefaultKeyword.NewId => $"({ValueExpression(k, type)})",
                _ => null,
            };
        }
        return f.DefaultValue is { } v ? Literal(v, f.Type, model, boolKeywords: false) : null;
    }

    // ───────────────────────── 테이블 ─────────────────────────

    public string CreateTable(DomainDef domain, EntityDef entity)
    {
        var sb = new StringBuilder();
        sb.Append(GeneratedText.SqlHeader(sourceOf(entity.Location), $"엔티티 {entity.Name}")).Append(Nl);
        if (entity.Description is not null) sb.Append($"-- [{domain.Name}] {entity.Description}{Nl}");
        sb.Append($"CREATE TABLE {Table(entity)} ({Nl}");

        var nameWidth = entity.Fields.Max(f => Quote(f.Name).Length);
        var typeWidth = entity.Fields.Max(f => Type(f).Length);
        var lines = entity.Fields.Select(f => "  " + Column(f, nameWidth, typeWidth)).ToList();
        lines.AddRange(Constraints(entity).Select(c => "  " + c));
        foreach (var index in entity.AllIndexes)
            lines.Add($"  INDEX {Constraint(index.Name)} ({string.Join(", ", index.Columns.Select(c => Quote(c.Field) + (c.Descending ? " DESC" : "")))})");
        sb.Append(string.Join("," + Nl, lines)).Append(Nl);

        sb.Append($") ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = {DefaultCollation}");
        if (entity.Description is not null) sb.Append($"{Nl}  COMMENT = {SnakeSql.String(entity.Description)}");
        sb.Append($";{Nl}");
        return sb.ToString();
    }

    private string Column(FieldDef f, int nameWidth, int typeWidth)
    {
        var sb = new StringBuilder($"{Quote(f.Name).PadRight(nameWidth)}  {Type(f).PadRight(typeWidth)}");
        if (f.Collation == Collation.Binary) sb.Append(" CHARACTER SET utf8mb4 COLLATE utf8mb4_bin");
        if (f.Computed is { } computed)
        {
            sb.Append($" GENERATED ALWAYS AS ({Expression(computed, engine, Quote)}) VIRTUAL");
        }
        else
        {
            sb.Append(f.Nullable ? " NULL" : " NOT NULL");
            if (f.Identity) sb.Append(" AUTO_INCREMENT");
            if (f.IsRowVersion) sb.Append(" DEFAULT 1");   // 수정할 때마다 + 1
            if (TableDefault(f) is { } expression) sb.Append($" DEFAULT {expression}");
        }
        if (f.Description is not null) sb.Append($" COMMENT {SnakeSql.String(f.Description)}");
        return sb.ToString();
    }

    private IEnumerable<string> Constraints(EntityDef entity)
    {
        yield return $"CONSTRAINT pk_{Table(entity)} PRIMARY KEY ({string.Join(", ", entity.KeyFields.Select(k => Quote(k.Name)))})";

        foreach (var u in entity.Uniques)
            yield return $"CONSTRAINT {Constraint(u.Name)} UNIQUE ({string.Join(", ", u.Fields.Select(Quote))})";

        foreach (var c in entity.Checks)
            yield return $"CONSTRAINT {Constraint(c.Name)} CHECK ({Expression(c.Expression, engine, Quote)})";

        var declared = entity.Checks.Select(c => Constraint(c.Name)).ToHashSet(StringComparer.Ordinal);
        foreach (var f in entity.Fields)
        {
            if (EnumCheck(entity, f, model, declared) is { } e)
                yield return $"CONSTRAINT {e.Name} CHECK ({Quote(f.Name)} IN ({e.Values}))";
        }
    }

    // ───────────────────────── CRUD 프로시저 ─────────────────────────

    private string Proc(DomainDef domain, EntityDef entity, CrudOp op, string name) => op switch
    {
        CrudOp.Get => Get(domain, entity, name),
        CrudOp.List => List(domain, entity, name),
        CrudOp.Insert => Insert(domain, entity, name),
        CrudOp.Update => Update(domain, entity, name),
        CrudOp.Delete => Delete(domain, entity, name),
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    private string SelectRow(EntityDef entity, string where) => $"  SELECT * FROM {Table(entity)} WHERE {where};{Nl}";

    /// <summary>키 조건 (복합 키는 AND) + 소유자 조건 (p_소유자 가 NULL 이면 모든 사용자).</summary>
    private static string KeyWhere(EntityDef entity)
        => string.Join(" AND ", entity.KeyFields.Select(k => $"{Quote(k.Name)} = {SnakeSql.Param(k.Name)}")) + OwnerWhere(entity, " AND ");

    private static string OwnerWhere(EntityDef entity, string separator, string alias = "")
        => entity.Owner is { } owner ? $"{separator}({SnakeSql.Param(owner.Name)} IS NULL OR {alias}{Quote(owner.Name)} = {SnakeSql.Param(owner.Name)})" : "";

    /// <summary>소유자 파라미터 (조회 · 수정 · 삭제 · 목록, 맨 뒤 — C# 기술자와 같은 위치): NULL 이면 모든 사용자 (IOwnerScope.All).</summary>
    private IEnumerable<string> OwnerParam(EntityDef entity)
        => entity.Owner is { } owner ? [Param(owner)] : [];

    /// <summary>남의 부모를 가리키면 {접두어}409 (외래 키 위반과 같은 응답). 소유자 · 외래 키가 NULL 이면 검사하지 않는다.</summary>
    private string OwnedParentChecks(DomainDef domain, EntityDef entity, IEnumerable<FieldDef> written)
    {
        var sb = new StringBuilder();
        foreach (var (reference, parent, fields) in CrudShape.OwnedParents(entity, written, model))
        {
            var ownerParam = SnakeSql.Param(entity.Owner!.Name);
            var keys = parent.KeyFields.ToList();
            var match = string.Join(" AND ", fields.Select((f, n) => $"p.{Quote(keys[n].Name)} = {SnakeSql.Param(f.Name)}"));
            var present = string.Concat(fields.Where(f => f.Nullable).Select(f => $" AND {SnakeSql.Param(f.Name)} IS NOT NULL"));
            sb.Append($"  -- {reference.Name}: 남의 {parent.Name} 를 가리키면 외래 키 위반과 같은 409{Nl}");
            sb.Append($"  IF {ownerParam} IS NOT NULL{present}{Nl}");
            sb.Append($"     AND NOT EXISTS (SELECT 1 FROM {Table(parent)} AS p WHERE {match} AND p.{Quote(parent.Owner!.Name)} = {ownerParam}) THEN{Nl}");
            sb.Append($"    {Signal(domain, ModelValidator.ReferenceViolationCode, $"'{reference.Name}: {parent.Name} 이(가) 없습니다.'")}{Nl}");
            sb.Append($"  END IF;{Nl}{Nl}");
        }
        return sb.ToString();
    }

    private string Get(DomainDef domain, EntityDef entity, string name)
        => Wrap(domain, entity, name, $"{entity.Name} 단건 조회 (PK) — 없으면 0행", [.. entity.KeyFields.Select(Param), .. OwnerParam(entity)],
            SelectRow(entity, KeyWhere(entity)));

    private string Lookup(DomainDef domain, EntityDef entity, UniqueDef unique, string name)
    {
        var fields = unique.Fields.Select(n => entity.FindField(n)!).ToList();
        return Wrap(domain, entity, name, $"{entity.Name} 단건 조회 ({unique.Name}) — 없으면 0행", [.. fields.Select(Param), .. OwnerParam(entity)],
            SelectRow(entity, string.Join(" AND ", fields.Select(f => $"{Quote(f.Name)} = {SnakeSql.Param(f.Name)}")) + OwnerWhere(entity, " AND ")));
    }

    private string List(DomainDef domain, EntityDef entity, string name)
    {
        var search = CrudShape.SearchFields(entity);
        var parameters = new List<string>();
        var sb = new StringBuilder();
        if (search.Count > 0)
        {
            var length = CrudShape.SearchLength(entity, model);
            parameters.Add($"IN p_search  {(length == LogicalType.Max ? "LONGTEXT" : $"VARCHAR({length})")}");
            sb.Append($"  DECLARE v_pattern LONGTEXT;{Nl}{Nl}");
        }
        // 거르기: NULL 이면 거르지 않는다 (C# 기술자와 같은 순서 — 위치로 부른다)
        var conditions = new List<string>();
        if (search.Count > 0)
            conditions.Add($"(p_search IS NULL OR {string.Join(" OR ", search.Select(f => $"t.{Quote(f.Name)} LIKE v_pattern"))})");
        foreach (var f in CrudShape.FilterParams(entity))
        {
            var p = SnakeSql.Param(f.Name);
            var column = $"t.{Quote(f.Field.Name)}";
            switch (f.Kind)
            {
                case FilterParamKind.In:
                    parameters.Add($"IN {p}  VARCHAR({FilterParam.InLength})");
                    conditions.Add($"({p} IS NULL OR FIND_IN_SET({column}, {p}) > 0)");
                    break;
                case FilterParamKind.IsNull:
                    parameters.Add($"IN {p}  BOOLEAN");
                    conditions.Add($"({p} IS NULL OR ({column} IS NULL) = {p})");
                    break;
                default:
                    parameters.Add($"IN {p}  {Type(f.Field)}");
                    var op = f.Kind switch { FilterParamKind.From => ">=", FilterParamKind.To => "<=", _ => "=" };
                    conditions.Add($"({p} IS NULL OR {column} {op} {p})");
                    break;
            }
        }
        if (entity.Owner is not null)
        {
            parameters.AddRange(OwnerParam(entity));
            conditions.Add(OwnerWhere(entity, "", "t."));
        }
        parameters.Add("IN p_offset  INT");
        parameters.Add("IN p_fetch   INT");

        sb.Append($"  IF p_offset IS NULL OR p_fetch IS NULL OR p_offset < 0 OR p_fetch < 1 OR p_fetch > 1000 THEN{Nl}");
        sb.Append($"    {Signal(domain, 2, "'p_offset(0 이상) · p_fetch(1~1000) 가 잘못되었습니다.'")}{Nl}");
        sb.Append($"  END IF;{Nl}{Nl}");
        if (search.Count > 0)
        {
            sb.Append($"  -- LIKE 특수 문자(\\ % _)는 문자 그대로 찾는다{Nl}");
            sb.Append($"  SET v_pattern = CONCAT('%', REPLACE(REPLACE(REPLACE(p_search, '\\\\', '\\\\\\\\'), '%', '\\\\%'), '_', '\\\\_'), '%');{Nl}{Nl}");
        }

        // total_count = OUTPUT @TotalCount 대신 (페이지와 상관없는 전체 건수). nulls first · last: MySQL 은 NULL 이 가장 작다 — (열 IS NULL) 로 먼저 정렬
        var order = new List<string>();
        foreach (var o in CrudShape.Order(entity))
        {
            if (o.NullsFirst is { } first && entity.FindField(o.Field) is { Nullable: true })
                order.Add($"(t.{Quote(o.Field)} IS NULL) {(first ? "DESC" : "ASC")}");
            order.Add($"t.{Quote(o.Field)} {(o.Descending ? "DESC" : "ASC")}");
        }
        sb.Append($"  SELECT t.*, CAST(COUNT(*) OVER () AS SIGNED) AS total_count{Nl}  FROM   {Table(entity)} AS t{Nl}");
        if (conditions.Count > 0)
            sb.Append($"  WHERE  {string.Join($"{Nl}  AND    ", conditions)}{Nl}");
        sb.Append($"  ORDER  BY {string.Join(", ", order)}{Nl}  LIMIT  p_offset, p_fetch;{Nl}");

        return Wrap(domain, entity, name, $"{entity.Name} 목록 (검색 · 페이지)", parameters, sb.ToString());
    }

    private string Insert(DomainDef domain, EntityDef entity, string name)
    {
        var fields = CrudShape.InsertFields(entity).ToList();
        var identity = entity.Fields.FirstOrDefault(f => f.Identity);

        // 파라미터가 아니고 테이블 기본값도 없는 열 (접속 계정 · 호스트) 은 여기서 채운다
        var filled = entity.Fields
            .Where(f => !f.IsComputed && !f.Identity && !fields.Contains(f) && f.Default is { } k && TableDefault(f) is null)
            .ToList();

        var columns = fields.Select(f => Quote(f.Name)).Concat(filled.Select(f => Quote(f.Name))).ToList();
        var values = fields.Select(f => f.Default is { } k && !f.Nullable
                ? $"COALESCE({SnakeSql.Param(f.Name)}, {ValueExpression(k, CrudShape.Resolve(f.Type, model))})"
                : f.DefaultValue is not null && !f.Nullable
                    ? $"COALESCE({SnakeSql.Param(f.Name)}, {Literal(f.DefaultValue, f.Type, model, boolKeywords: false)})"
                    : SnakeSql.Param(f.Name))
            .Concat(filled.Select(f => ValueExpression(f.Default!.Value, CrudShape.Resolve(f.Type, model))))
            .ToList();

        var sb = new StringBuilder();
        if (entity.Owner is { } owner)
        {
            // 소유자: 꼭 있어야 한다 (모든 사용자 범위만으로는 추가할 수 없다) + 남의 부모 확인
            sb.Append($"  IF {SnakeSql.Param(owner.Name)} IS NULL THEN{Nl}    {Signal(domain, 2, $"'{owner.Name} 가 필요합니다.'")}{Nl}  END IF;{Nl}{Nl}");
            sb.Append(OwnedParentChecks(domain, entity, CrudShape.WriteFields(entity)));
        }
        sb.Append(columns.Count == 0
            ? $"  INSERT INTO {Table(entity)} () VALUES ();{Nl}{Nl}"
            : $"  INSERT INTO {Table(entity)} ({string.Join(", ", columns)}){Nl}  VALUES ({string.Join(", ", values)});{Nl}{Nl}");
        var where = identity is not null
            ? $"{Quote(identity.Name)} = LAST_INSERT_ID()"
            : string.Join(" AND ", entity.KeyFields.Select(k => $"{Quote(k.Name)} = {SnakeSql.Param(k.Name)}"));
        sb.Append(SelectRow(entity, where));
        return Wrap(domain, entity, name, $"{entity.Name} 추가 → 추가된 행 (인자가 NULL 이면 기본값)", [.. fields.Select(Param)], sb.ToString());
    }

    private string Update(DomainDef domain, EntityDef entity, string name)
    {
        var fields = CrudShape.UpdateFields(entity).ToList();
        var keyWhere = KeyWhere(entity);
        var version = entity.RowVersion;
        var sets = fields.Select(f => $"{Quote(f.Name)} = {SnakeSql.Param(f.Name)}").ToList();
        if (version is not null) sets.Add($"{Quote(version.Name)} = {Quote(version.Name)} + 1");   // 수정할 때마다 + 1 (ROW_COUNT 가 늘 1 이 된다)
        var body =
            OwnedParentChecks(domain, entity, fields) +
            $"  UPDATE {Table(entity)}{Nl}" +
            $"  SET    {string.Join($",{Nl}         ", sets)}{Nl}" +
            $"  WHERE  {keyWhere}{VersionWhere(version)};{Nl}{Nl}" +
            (version is null ? "" :
                $"  IF ROW_COUNT() = 0 AND EXISTS (SELECT 1 FROM {Table(entity)} WHERE {keyWhere}) THEN{Nl}" +
                $"    {VersionMismatch(domain, entity)}{Nl}" +
                $"  END IF;{Nl}{Nl}") +
            SelectRow(entity, keyWhere);
        return Wrap(domain, entity, name, $"{entity.Name} 수정 (PK) → 수정된 행 — 없으면 0행{(version is null ? "" : $", 버전이 다르면 {domain.ErrorPrefix}412")}",
            [.. entity.KeyFields.Select(Param), .. fields.Select(Param), .. VersionParam(version), .. OwnerParam(entity)], body);
    }

    private string Delete(DomainDef domain, EntityDef entity, string name)
    {
        var keyWhere = KeyWhere(entity);
        var version = entity.RowVersion;
        var body =
            $"  DELETE FROM {Table(entity)} WHERE {keyWhere}{VersionWhere(version)};{Nl}{Nl}" +
            $"  IF ROW_COUNT() = 0 THEN{Nl}" +
            (version is null ? "" :
                $"    IF EXISTS (SELECT 1 FROM {Table(entity)} WHERE {keyWhere}) THEN{Nl}" +
                $"      {VersionMismatch(domain, entity)}{Nl}" +
                $"    END IF;{Nl}") +
            $"    {Signal(domain, 3, $"'{entity.Name} 이(가) 없습니다.'")}{Nl}" +
            $"  END IF;{Nl}";
        return Wrap(domain, entity, name, $"{entity.Name} 삭제 (PK) — 없으면 {domain.ErrorPrefix}003{(version is null ? "" : $", 버전이 다르면 {domain.ErrorPrefix}412")}",
            [.. entity.KeyFields.Select(Param), .. VersionParam(version), .. OwnerParam(entity)], body);
    }

    /// <summary>동시성 토큰 파라미터 (맨 뒤, NULL 이면 검사하지 않는다).</summary>
    private static IEnumerable<string> VersionParam(FieldDef? version)
        => version is null ? [] : [$"IN {SnakeSql.Param(version.Name)}  BIGINT"];

    private static string VersionWhere(FieldDef? version)
        => version is null ? "" : $" AND ({SnakeSql.Param(version.Name)} IS NULL OR {Quote(version.Name)} = {SnakeSql.Param(version.Name)})";

    private static string VersionMismatch(DomainDef domain, EntityDef entity)
        => Signal(domain, ModelValidator.VersionMismatchCode, $"'{entity.Name} 의 버전이 다릅니다.'");

    private static string Signal(DomainDef domain, int code, string message)
        => $"SIGNAL SQLSTATE '{domain.ErrorPrefix}{code:D3}' SET MESSAGE_TEXT = {message}, MYSQL_ERRNO = {50000 + code};";

    private string Param(FieldDef f) => $"IN {SnakeSql.Param(f.Name)}  {Type(f)}";

    private string Wrap(DomainDef domain, EntityDef entity, string name, string summary, IReadOnlyList<string> parameters, string body)
    {
        var sb = new StringBuilder();
        var header = GeneratedText.SqlHeader(sourceOf(entity.Location), $"엔티티 {entity.Name}") + Nl + $"-- [{domain.Name}] {summary}{Nl}";
        var signature = $"PROCEDURE {name}(" +
                        (parameters.Count == 0 ? ")" : $"{Nl}{string.Join($",{Nl}", parameters.Select(p => "  " + p))}{Nl})") + Nl;
        if (IsMariaDb)
        {
            sb.Append($"DELIMITER //{Nl}").Append(header).Append("CREATE OR REPLACE ").Append(signature);
        }
        else
        {
            sb.Append(header).Append($"DROP PROCEDURE IF EXISTS {name};{Nl}{Nl}DELIMITER //{Nl}").Append("CREATE ").Append(signature);
        }
        sb.Append($"BEGIN{Nl}").Append(body).Append($"END //{Nl}DELIMITER ;{Nl}");
        return sb.ToString();
    }
}
