using System.Text;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;
using static Neo.CodeGen.Emit.SnakeSql;

namespace Neo.CodeGen.Emit.PostgreSql;

/// <summary>
/// PostgreSQL 출력 (database/CommonDB.PostgreSQL):
///   schema/&lt;테이블&gt;.g.sql        — 테이블 · 제약 · 인덱스 · COMMENT (Atlas 의 비교 기준, migrations/ 는 사람이 atlas migrate diff 로 만든다)
///   programmable/&lt;함수&gt;.g.sql    — CRUD 함수 (DbUp 이 매번 다시 만든다)
/// 함수는 <c>SELECT * FROM usp_…(p_x =&gt; …)</c> 로 부른다 (Neo.Data.PostgreSql 의 dialect). 결과는 행, OUTPUT 은 행의 열,
/// 오류 코드는 <c>RAISE … USING ERRCODE = '&lt;접두어&gt;00n'</c>.
/// </summary>
public sealed class PostgreSqlEmitter(EntityModel model, Func<SourceLocation, string> sourceOf)
{
    public const string OutputName = "postgresql";

    private const string Nl = "\n";
    private const Engine Pg = Engine.PostgreSql;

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
                    programmable.Add(File(name, Function(domain, entity, op, name)));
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

    private static GeneratedFile File(string name, string content) => new(OutputName, $"{name}.g.sql", GeneratedText.Normalize(content));

    // ───────────────────────── 문법 ─────────────────────────

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "all", "analyse", "analyze", "and", "any", "array", "as", "asc", "both", "case", "cast", "check", "collate", "column",
        "constraint", "create", "current_date", "current_time", "current_timestamp", "current_user", "default", "desc",
        "distinct", "do", "else", "end", "except", "false", "fetch", "for", "foreign", "from", "grant", "group", "having",
        "in", "initially", "intersect", "into", "lateral", "leading", "limit", "localtime", "localtimestamp", "not", "null",
        "offset", "on", "only", "or", "order", "placing", "primary", "references", "returning", "select", "session_user",
        "some", "symmetric", "table", "then", "to", "trailing", "true", "union", "unique", "user", "using", "variadic",
        "when", "where", "window", "with",
    };

    public static string Quote(string name) => Reserved.Contains(name) ? $"\"{name}\"" : name;

    public static string Type(FieldDef field, EntityModel model)
        => field.DbTypes.TryGetValue(Pg, out var overridden) ? overridden : Type(CrudShape.Resolve(field.Type, model));

    public static string Type(LogicalType type) => type.Kind switch
    {
        TypeKind.Bool => "boolean",
        TypeKind.UInt8 => "smallint",
        TypeKind.Int16 => "smallint",
        TypeKind.Int32 => "integer",
        TypeKind.Int64 => "bigint",
        TypeKind.Float32 => "real",
        TypeKind.Float64 => "double precision",
        TypeKind.Decimal => $"numeric({type.Precision},{type.Scale})",
        TypeKind.String => type.Length == LogicalType.Max ? "text" : $"varchar({type.Length})",
        TypeKind.SysName => "varchar(128)",
        TypeKind.DateTime or TypeKind.DateTimeOffset => $"timestamptz({type.Precision})",
        TypeKind.Date => "date",
        TypeKind.Guid => "uuid",
        TypeKind.Binary => "bytea",
        TypeKind.Json => "jsonb",
        TypeKind.RowVersion => "bigint",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static string DefaultExpression(DefaultKeyword keyword, TypeKind kind) => keyword switch
    {
        // timestamptz 는 시점 그대로 (UTC 로 읽힌다). date 는 세션 시간대가 아니라 UTC 날짜
        DefaultKeyword.UtcNow => kind == TypeKind.Date ? "(now() AT TIME ZONE 'utc')::date" : "now()",
        DefaultKeyword.CurrentUser => "session_user",
        DefaultKeyword.ClientHost => "host(inet_client_addr())",
        DefaultKeyword.NewId => "gen_random_uuid()",
        _ => throw new ArgumentOutOfRangeException(nameof(keyword)),
    };

    private string? Default(FieldDef f)
        => f.Default is { } k ? DefaultExpression(k, CrudShape.Resolve(f.Type, model).Kind)
           : f.DefaultValue is { } v ? Literal(v, f.Type, model, boolKeywords: true)
           : null;

    // ───────────────────────── 테이블 ─────────────────────────

    public string CreateTable(DomainDef domain, EntityDef entity)
    {
        var table = Table(entity);
        var sb = new StringBuilder();
        sb.Append(GeneratedText.SqlHeader(sourceOf(entity.Location), $"엔티티 {entity.Name}")).Append(Nl);
        if (entity.Description is not null) sb.Append($"-- [{domain.Name}] {entity.Description}{Nl}");
        sb.Append($"CREATE TABLE {table} ({Nl}");

        var nameWidth = entity.Fields.Max(f => Quote(f.Name).Length);
        var typeWidth = entity.Fields.Max(f => Type(f, model).Length);
        var lines = entity.Fields.Select(f => "  " + Column(f, nameWidth, typeWidth)).ToList();
        lines.AddRange(Constraints(entity).Select(c => "  " + c));
        sb.Append(string.Join("," + Nl, lines)).Append(Nl).Append($");{Nl}");

        foreach (var index in entity.AllIndexes)
        {
            var columns = string.Join(", ", index.Columns.Select(c => Quote(c.Field) + (c.Descending ? " DESC" : "")));
            sb.Append($"{Nl}CREATE INDEX {Constraint(index.Name)}{Nl}  ON {table} ({columns})");
            if (index.Include.Count > 0) sb.Append($" INCLUDE ({string.Join(", ", index.Include.Select(Quote))})");
            sb.Append($";{Nl}");
        }

        if (entity.Description is not null || entity.Fields.Any(f => f.Description is not null)) sb.Append(Nl);
        if (entity.Description is not null) sb.Append($"COMMENT ON TABLE {table} IS {SnakeSql.String(entity.Description)};{Nl}");
        foreach (var f in entity.Fields.Where(f => f.Description is not null))
            sb.Append($"COMMENT ON COLUMN {table}.{Quote(f.Name)} IS {SnakeSql.String(f.Description!)};{Nl}");
        return sb.ToString();
    }

    private string Column(FieldDef f, int nameWidth, int typeWidth)
    {
        var sb = new StringBuilder($"{Quote(f.Name).PadRight(nameWidth)}  {Type(f, model).PadRight(typeWidth)}");
        if (f.Collation == Collation.Binary) sb.Append(" COLLATE \"C\"");
        if (f.Computed is { } computed)
            return sb.Append($" GENERATED ALWAYS AS ({Expression(computed, Pg, Quote)}) STORED").ToString();
        if (f.Identity) return sb.Append(" GENERATED BY DEFAULT AS IDENTITY").ToString();
        if (f.IsRowVersion) return sb.Append(" NOT NULL DEFAULT 1").ToString();   // 수정할 때마다 + 1
        sb.Append(f.Nullable ? " NULL" : " NOT NULL");
        if (Default(f) is { } expression) sb.Append($" DEFAULT {expression}");
        return sb.ToString();
    }

    private IEnumerable<string> Constraints(EntityDef entity)
    {
        var table = Table(entity);
        yield return $"CONSTRAINT pk_{table} PRIMARY KEY ({string.Join(", ", entity.KeyFields.Select(k => Quote(k.Name)))})";

        foreach (var u in entity.Uniques)
            yield return $"CONSTRAINT {Constraint(u.Name)} UNIQUE ({string.Join(", ", u.Fields.Select(Quote))})";

        foreach (var c in entity.Checks)
            yield return $"CONSTRAINT {Constraint(c.Name)} CHECK ({Expression(c.Expression, Pg, Quote)})";

        var declared = entity.Checks.Select(c => Constraint(c.Name)).ToHashSet(StringComparer.Ordinal);
        foreach (var f in entity.Fields.Where(f => !f.IsComputed))
        {
            if (EnumCheck(entity, f, model, declared) is { } e)
                yield return $"CONSTRAINT {e.Name} CHECK ({Quote(f.Name)} IN ({e.Values}))";
            // uint8 → smallint 이라 범위를 검사로 막는다 (enum 은 위 검사가 더 좁다)
            else if (f.Type.Kind == TypeKind.UInt8 && !f.DbTypes.ContainsKey(Pg) && declared.Add(Constraint($"CK_{entity.TableName}_{f.Name}")))
                yield return $"CONSTRAINT {Constraint($"CK_{entity.TableName}_{f.Name}")} CHECK ({Quote(f.Name)} BETWEEN 0 AND 255)";
        }
    }

    // ───────────────────────── CRUD 함수 ─────────────────────────

    private string Function(DomainDef domain, EntityDef entity, CrudOp op, string name) => op switch
    {
        CrudOp.Get => Get(domain, entity, name),
        CrudOp.List => List(domain, entity, name),
        CrudOp.Insert => Insert(domain, entity, name),
        CrudOp.Update => Update(domain, entity, name),
        CrudOp.Delete => Delete(domain, entity, name),
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    /// <summary>키 조건 (복합 키는 AND) + 소유자 조건 (p_소유자 가 NULL 이면 모든 사용자).</summary>
    private static string KeyWhere(EntityDef entity, string alias = "")
        => string.Join(" AND ", entity.KeyFields.Select(k => $"{alias}{Quote(k.Name)} = {SnakeSql.Param(k.Name)}")) + OwnerWhere(entity, " AND ", alias);

    private static string OwnerWhere(EntityDef entity, string separator, string alias = "")
        => entity.Owner is { } owner ? $"{separator}({SnakeSql.Param(owner.Name)} IS NULL OR {alias}{Quote(owner.Name)} = {SnakeSql.Param(owner.Name)})" : "";

    /// <summary>소유자 파라미터 (조회 · 수정 · 삭제 · 목록, 맨 뒤): NULL 이면 모든 사용자 (IOwnerScope.All).</summary>
    private IEnumerable<string> OwnerParam(EntityDef entity)
        => entity.Owner is { } owner ? [Param(owner) + " DEFAULT NULL"] : [];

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
            sb.Append($"    RAISE EXCEPTION '{reference.Name}: {parent.Name} 이(가) 없습니다.' USING ERRCODE = '{domain.ErrorPrefix}{ModelValidator.ReferenceViolationCode}';{Nl}");
            sb.Append($"  END IF;{Nl}{Nl}");
        }
        return sb.ToString();
    }

    private string Get(DomainDef domain, EntityDef entity, string name)
        => SqlFunction(domain, entity, name, $"{entity.Name} 단건 조회 (PK) — 없으면 0행", [.. entity.KeyFields.Select(Param), .. OwnerParam(entity)], "STABLE",
            $"  SELECT * FROM {Table(entity)} WHERE {KeyWhere(entity)};{Nl}");

    private string Lookup(DomainDef domain, EntityDef entity, UniqueDef unique, string name)
    {
        var fields = unique.Fields.Select(n => entity.FindField(n)!).ToList();
        var where = string.Join(" AND ", fields.Select(f => $"{Quote(f.Name)} = {SnakeSql.Param(f.Name)}")) + OwnerWhere(entity, " AND ");
        return SqlFunction(domain, entity, name, $"{entity.Name} 단건 조회 ({unique.Name}) — 없으면 0행", [.. fields.Select(Param), .. OwnerParam(entity)], "STABLE",
            $"  SELECT * FROM {Table(entity)} WHERE {where};{Nl}");
    }

    private string List(DomainDef domain, EntityDef entity, string name)
    {
        var table = Table(entity);
        var search = CrudShape.SearchFields(entity);
        var parameters = new List<string>();
        if (search.Count > 0)
        {
            var length = CrudShape.SearchLength(entity, model);
            parameters.Add($"p_search  {(length == LogicalType.Max ? "text" : $"varchar({length})")} DEFAULT NULL");
        }
        // 거르기: NULL 이면 거르지 않는다 (C# 기술자와 같은 순서)
        var conditions = new List<string>();
        if (search.Count > 0)
            conditions.Add($"(p_search IS NULL OR {string.Join(" OR ", search.Select(f => $"t.{Quote(f.Name)} ILIKE v_pattern"))})");
        foreach (var f in CrudShape.FilterParams(entity))
        {
            var p = SnakeSql.Param(f.Name);
            var column = $"t.{Quote(f.Field.Name)}";
            switch (f.Kind)
            {
                case FilterParamKind.In:
                    parameters.Add($"{p}  varchar({FilterParam.InLength}) DEFAULT NULL");
                    conditions.Add($"({p} IS NULL OR {column} = ANY (string_to_array({p}, ',')::{BaseType(f.Field)}[]))");
                    break;
                case FilterParamKind.IsNull:
                    parameters.Add($"{p}  boolean DEFAULT NULL");
                    conditions.Add($"({p} IS NULL OR ({column} IS NULL) = {p})");
                    break;
                default:
                    parameters.Add($"{p}  {BaseType(f.Field)} DEFAULT NULL");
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
        parameters.Add("p_offset  integer DEFAULT 0");
        parameters.Add("p_fetch   integer DEFAULT 20");

        // 결과 열 = 테이블 열 + total_count (OUTPUT @TotalCount 대신, 페이지와 상관없는 전체 건수)
        var columns = entity.Fields.Select(f => $"{Quote(f.Name)} {BaseType(f)}").Append("total_count integer");
        var order = string.Join(", ", CrudShape.Order(entity).Select(o =>
            $"t.{Quote(o.Field)}{(o.Descending ? " DESC" : "")}{(o.NullsFirst is { } first ? (first ? " NULLS FIRST" : " NULLS LAST") : "")}"));

        var sb = new StringBuilder();
        sb.Append($"#variable_conflict use_column{Nl}");
        if (search.Count > 0)
            sb.Append($"DECLARE{Nl}  -- LIKE 특수 문자(\\ % _)는 문자 그대로 찾는다{Nl}  v_pattern text := '%' || replace(replace(replace(p_search, '\\', '\\\\'), '%', '\\%'), '_', '\\_') || '%';{Nl}");
        sb.Append($"BEGIN{Nl}");
        sb.Append($"  IF p_offset IS NULL OR p_fetch IS NULL OR p_offset < 0 OR p_fetch < 1 OR p_fetch > 1000 THEN{Nl}");
        sb.Append($"    RAISE EXCEPTION 'p_offset(0 이상) · p_fetch(1~1000) 가 잘못되었습니다.' USING ERRCODE = '{domain.ErrorPrefix}002';{Nl}");
        sb.Append($"  END IF;{Nl}{Nl}");
        sb.Append($"  RETURN QUERY{Nl}  SELECT t.*, (count(*) OVER ())::integer{Nl}  FROM   {table} AS t{Nl}");
        if (conditions.Count > 0)
            sb.Append($"  WHERE  {string.Join($"{Nl}  AND    ", conditions)}{Nl}");
        sb.Append($"  ORDER  BY {order}{Nl}  OFFSET p_offset LIMIT p_fetch;{Nl}END;{Nl}");

        return PlpgsqlFunction(domain, entity, name, $"{entity.Name} 목록 (검색 · 페이지)", parameters,
            $"TABLE ({Nl}{string.Join($",{Nl}", columns.Select(c => "  " + c))}{Nl})", "STABLE", sb.ToString());
    }

    private string Insert(DomainDef domain, EntityDef entity, string name)
    {
        var fields = CrudShape.InsertFields(entity).ToList();
        // DEFAULT 가 있는 파라미터는 뒤에 둔다 (PostgreSQL 규칙 — 호출은 이름으로 하므로 순서는 상관없다)
        var parameters = fields.Where(f => !HasParamDefault(f)).Select(Param)
            .Concat(fields.Where(HasParamDefault).Select(f => Param(f) + " DEFAULT " + (f.Nullable || f.Default is not null ? "NULL" : Default(f))))
            .ToList();

        string insert;
        if (fields.Count == 0)
        {
            insert = $"  INSERT INTO {Table(entity)} DEFAULT VALUES{Nl}  RETURNING *;{Nl}";
        }
        else
        {
            var values = fields.Select(f => f.Default is { } k && !f.Nullable
                ? $"COALESCE({SnakeSql.Param(f.Name)}, {DefaultExpression(k, CrudShape.Resolve(f.Type, model).Kind)})"
                : SnakeSql.Param(f.Name));
            insert = $"  INSERT INTO {Table(entity)} ({string.Join(", ", fields.Select(f => Quote(f.Name)))}){Nl}" +
                     $"  VALUES ({string.Join(", ", values)}){Nl}  RETURNING *;{Nl}";
        }
        if (entity.Owner is not { } owner)
            return SqlFunction(domain, entity, name, $"{entity.Name} 추가 → 추가된 행", parameters, "", insert);

        // 소유자: 꼭 있어야 한다 (모든 사용자 범위만으로는 추가할 수 없다) + 남의 부모 확인
        var body =
            $"BEGIN{Nl}" +
            $"  IF {SnakeSql.Param(owner.Name)} IS NULL THEN{Nl}" +
            $"    RAISE EXCEPTION '{owner.Name} 가 필요합니다.' USING ERRCODE = '{domain.ErrorPrefix}002';{Nl}" +
            $"  END IF;{Nl}{Nl}" +
            OwnedParentChecks(domain, entity, CrudShape.WriteFields(entity)) +
            $"  RETURN QUERY{Nl}" + insert +
            $"END;{Nl}";
        return PlpgsqlFunction(domain, entity, name, $"{entity.Name} 추가 → 추가된 행", parameters, $"SETOF {Table(entity)}", "", body);
    }

    private static bool HasParamDefault(FieldDef f) => f.Nullable || f.Default is not null || f.DefaultValue is not null;

    private string Update(DomainDef domain, EntityDef entity, string name)
    {
        var fields = CrudShape.UpdateFields(entity).ToList();
        var keyWhere = KeyWhere(entity);
        var setList = fields.Select(f => $"{Quote(f.Name)} = {SnakeSql.Param(f.Name)}").ToList();
        var version = entity.RowVersion;
        var parameters = new List<string>([.. entity.KeyFields.Select(Param), .. fields.Select(Param)]);
        if (version is not null) parameters.Add(VersionParam(version));
        parameters.AddRange(OwnerParam(entity));
        var checks = OwnedParentChecks(domain, entity, fields);

        if (version is null && checks.Length == 0)
        {
            var body =
                $"  UPDATE {Table(entity)}{Nl}" +
                $"  SET    {string.Join($",{Nl}         ", setList)}{Nl}" +
                $"  WHERE  {keyWhere}{Nl}" +
                $"  RETURNING *;{Nl}";
            return SqlFunction(domain, entity, name, $"{entity.Name} 수정 (PK) → 수정된 행 — 없으면 0행", parameters, "", body);
        }

        // 동시성 토큰: 바꿀 때마다 1 씩 올린다. 버전이 다르면 {prefix}412, 행이 없으면 0행
        if (version is not null) setList.Add($"{Quote(version.Name)} = {Quote(version.Name)} + 1");
        var versioned =
            $"BEGIN{Nl}" +
            checks +
            $"  RETURN QUERY{Nl}" +
            $"  UPDATE {Table(entity)}{Nl}" +
            $"  SET    {string.Join($",{Nl}         ", setList)}{Nl}" +
            $"  WHERE  {keyWhere}{(version is null ? "" : VersionWhere(version))}{Nl}" +
            $"  RETURNING *;{Nl}" +
            (version is null ? "" :
                $"{Nl}  IF NOT FOUND AND EXISTS (SELECT 1 FROM {Table(entity)} WHERE {keyWhere}) THEN{Nl}" +
                VersionMismatch(domain, entity, version) +
                $"  END IF;{Nl}") +
            $"END;{Nl}";
        return PlpgsqlFunction(domain, entity, name, $"{entity.Name} 수정 (PK) → 수정된 행 — 없으면 0행{(version is null ? "" : $", 버전이 다르면 {domain.ErrorPrefix}412")}",
            parameters, $"SETOF {Table(entity)}", "", versioned);
    }

    private string Delete(DomainDef domain, EntityDef entity, string name)
    {
        var keyWhere = KeyWhere(entity);
        var version = entity.RowVersion;
        var keys = entity.KeyFields.ToList();
        var body =
            $"BEGIN{Nl}" +
            $"  DELETE FROM {Table(entity)} WHERE {keyWhere}{(version is null ? "" : VersionWhere(version))};{Nl}" +
            $"  IF NOT FOUND THEN{Nl}" +
            (version is null ? "" :
                $"    IF EXISTS (SELECT 1 FROM {Table(entity)} WHERE {keyWhere}) THEN{Nl}" +
                "  " + VersionMismatch(domain, entity, version) +
                $"    END IF;{Nl}") +
            $"    RAISE EXCEPTION '{entity.Name} 이(가) 없습니다: {string.Join(", ", keys.Select(_ => "%"))}', {string.Join(", ", keys.Select(k => SnakeSql.Param(k.Name)))} USING ERRCODE = '{domain.ErrorPrefix}003';{Nl}" +
            $"  END IF;{Nl}" +
            $"END;{Nl}";
        return PlpgsqlFunction(domain, entity, name, $"{entity.Name} 삭제 (PK) — 없으면 {domain.ErrorPrefix}003{(version is null ? "" : $", 버전이 다르면 {domain.ErrorPrefix}412")}",
            [.. keys.Select(Param), .. version is null ? Array.Empty<string>() : [VersionParam(version)], .. OwnerParam(entity)], "void", "", body);
    }

    /// <summary>동시성 토큰 파라미터 (맨 뒤, NULL 이면 검사하지 않는다).</summary>
    private static string VersionParam(FieldDef version) => $"{SnakeSql.Param(version.Name)}  bigint DEFAULT NULL";

    private static string VersionWhere(FieldDef version)
        => $" AND ({SnakeSql.Param(version.Name)} IS NULL OR {Quote(version.Name)} = {SnakeSql.Param(version.Name)})";

    private static string VersionMismatch(DomainDef domain, EntityDef entity, FieldDef version)
        => $"    RAISE EXCEPTION '{entity.Name} 의 버전이 다릅니다 (요청 %).', {SnakeSql.Param(version.Name)} USING ERRCODE = '{domain.ErrorPrefix}{ModelValidator.VersionMismatchCode}';{Nl}";

    private string Param(FieldDef f) => $"{SnakeSql.Param(f.Name)}  {BaseType(f)}";

    /// <summary>함수 파라미터 · 결과 열 타입 (길이 등은 테이블과 같게 적는다 — PostgreSQL 은 파라미터의 길이를 보지 않는다).</summary>
    private string BaseType(FieldDef f) => Type(f, model);

    private string SqlFunction(DomainDef domain, EntityDef entity, string name, string summary, IReadOnlyList<string> parameters, string volatility, string body)
        => Wrap(domain, entity, name, summary, parameters, $"SETOF {Table(entity)}", "sql", volatility, body);

    private string PlpgsqlFunction(DomainDef domain, EntityDef entity, string name, string summary, IReadOnlyList<string> parameters, string returns, string volatility, string body)
        => Wrap(domain, entity, name, summary, parameters, returns, "plpgsql", volatility, body);

    private string Wrap(DomainDef domain, EntityDef entity, string name, string summary, IReadOnlyList<string> parameters,
        string returns, string language, string volatility, string body)
    {
        var sb = new StringBuilder();
        sb.Append(GeneratedText.SqlHeader(sourceOf(entity.Location), $"엔티티 {entity.Name}")).Append(Nl);
        sb.Append($"-- [{domain.Name}] {summary}{Nl}");
        // 반환 형태가 바뀌면 CREATE OR REPLACE 로는 바꿀 수 없어 지우고 다시 만든다
        sb.Append($"DROP FUNCTION IF EXISTS {name};{Nl}{Nl}");
        sb.Append($"CREATE FUNCTION {name}(");
        sb.Append(parameters.Count == 0 ? ")" : $"{Nl}{string.Join($",{Nl}", parameters.Select(p => "  " + p))}{Nl})");
        sb.Append($"{Nl}RETURNS {returns}{Nl}LANGUAGE {language}{(volatility.Length > 0 ? " " + volatility : "")}{Nl}AS $${Nl}");
        sb.Append(body);
        sb.Append($"$$;{Nl}");
        return sb.ToString();
    }
}
