using System.Text;
using Neo.CodeGen.Model;
using static Neo.CodeGen.Emit.SqlServer.SqlServerSyntax;

namespace Neo.CodeGen.Emit.SqlServer;

/// <summary>
/// SQL Server 출력: 엔티티마다 테이블 스크립트 1개 + CRUD · 유니크 조회 SP 1개씩 (SSDT 관례대로 객체 하나 = 파일 하나).
/// SP 는 기존 손코드 템플릿을 따른다 (에러 코드 블록, SET NOCOUNT · XACT_ABORT, TRY/CATCH → uspLogErrorHandle, RETURN 코드).
/// </summary>
public sealed class SqlServerEmitter(EntityModel model, Func<SourceLocation, string> sourceOf)
{
    public const string OutputName = "sqlserver";

    private const string Nl = "\n";

    public IEnumerable<GeneratedFile> Emit()
    {
        foreach (var domain in model.Domains)
        {
            foreach (var entity in domain.Entities)
            {
                yield return File(entity.TableName, Table(domain, entity));
                foreach (var reference in entity.References)
                    yield return File(reference.Name, ForeignKey(domain, entity, reference));

                var ops = entity.Crud?.Ops ?? new HashSet<CrudOp>();
                foreach (var op in Enum.GetValues<CrudOp>().Where(ops.Contains))
                {
                    if (Procedure(domain, entity, op) is { } sql)
                        yield return File(Naming.CrudProcedure(domain, entity, op), sql);
                }
                foreach (var unique in entity.Uniques.Where(u => u.Lookup))
                    yield return File(Naming.LookupProcedure(domain, entity, unique), Lookup(domain, entity, unique));
            }
        }
    }

    private static GeneratedFile File(string objectName, string content)
        => new(OutputName, $"{objectName}.g.sql", GeneratedText.Normalize(content));

    // ───────────────────────── 테이블 ─────────────────────────

    public string Table(DomainDef domain, EntityDef entity)
    {
        var table = Qualified(domain.Schema, entity.TableName);
        var sb = new StringBuilder();
        sb.Append(GeneratedText.SqlHeader(sourceOf(entity.Location), $"엔티티 {entity.Name}")).Append(Nl);
        if (entity.Description is not null) sb.Append($"-- [{domain.Name}] {entity.Description}{Nl}");
        sb.Append($"CREATE TABLE {table} ({Nl}");

        var width = entity.Fields.Max(f => Quote(f.Name).Length);
        var lines = entity.Fields.Select(f => "\t" + Column(entity, f, width)).ToList();
        lines.AddRange(Constraints(entity).Select(c => "\t" + c));
        sb.Append(string.Join("," + Nl, lines)).Append(Nl);

        var lob = entity.Fields.Any(f => !f.IsComputed && IsLob(Resolve(f.Type, model)));
        sb.Append(lob ? $") ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]{Nl}" : $") ON [PRIMARY]{Nl}");
        sb.Append($"GO{Nl}");

        foreach (var index in entity.AllIndexes)
        {
            var columns = string.Join(", ", index.Columns.Select(c => $"{Quote(c.Field)} {(c.Descending ? "DESC" : "ASC")}"));
            sb.Append($"{Nl}CREATE NONCLUSTERED INDEX {Quote(index.Name)}{Nl}\tON {table} ({columns})");
            if (index.Include.Count > 0) sb.Append($"{Nl}\tINCLUDE ({string.Join(", ", index.Include.Select(Quote))})");
            sb.Append($"{Nl}GO{Nl}");
        }

        if (entity.Description is not null)
            sb.Append(Nl).Append(Description(domain.Schema, entity.TableName, null, entity.Description));
        foreach (var field in entity.Fields.Where(f => f.Description is not null))
            sb.Append(Nl).Append(Description(domain.Schema, entity.TableName, field.Name, field.Description!));

        return sb.ToString();
    }

    /// <summary>
    /// 외래 키 하나 = 파일 하나 (SSDT 는 순서를 스스로 정한다). 스크립트로 직접 배포할 때는 테이블 → FK_* → 프로시저 순서.
    /// SQL Server 에는 RESTRICT 가 없다 — NO ACTION 이 같은 동작 (참조가 있으면 삭제 실패).
    /// </summary>
    public string ForeignKey(DomainDef domain, EntityDef entity, ReferenceDef reference)
    {
        var target = domain.Entities.First(e => e.Name == reference.Entity);
        var action = reference.OnDelete switch
        {
            ReferenceAction.Cascade => "CASCADE",
            ReferenceAction.SetNull => "SET NULL",
            _ => "NO ACTION",
        };
        return $"""
            {GeneratedText.SqlHeader(sourceOf(reference.Location), $"엔티티 {entity.Name} 외래 키")}
            -- [{domain.Name}] {entity.Name} → {target.Name} (삭제: {reference.OnDelete.ToString().ToLowerInvariant()})
            ALTER TABLE {Qualified(domain.Schema, entity.TableName)}
            	ADD CONSTRAINT {Quote(reference.Name)} FOREIGN KEY ({string.Join(", ", reference.Fields.Select(Quote))})
            	REFERENCES {Qualified(domain.Schema, target.TableName)} ({string.Join(", ", target.KeyFields.Select(k => Quote(k.Name)))})
            	ON DELETE {action}
            GO
            """;
    }

    private string Column(EntityDef entity, FieldDef f, int width)
    {
        var name = Quote(f.Name).PadRight(width);
        if (f.Computed is { } computed) return $"{name}\tAS ({Expression(computed)})";

        var sb = new StringBuilder($"{name}\t{Type(f, model)}");
        if (f.Collation == Collation.Binary) sb.Append($" COLLATE {BinaryCollation}");
        if (f.Identity) sb.Append(" IDENTITY(1,1)");
        sb.Append(f.Nullable ? " NULL" : " NOT NULL");
        if (Default(f, model) is { } expression)
            sb.Append($" CONSTRAINT {Quote($"DF_{entity.TableName}_{f.Name}")} DEFAULT ({expression})");
        return sb.ToString();
    }

    private IEnumerable<string> Constraints(EntityDef entity)
    {
        var keys = string.Join(", ", entity.KeyFields.Select(k => $"{Quote(k.Name)} ASC"));
        yield return $"CONSTRAINT {Quote($"PK_{entity.TableName}")} PRIMARY KEY CLUSTERED ({keys})";

        foreach (var u in entity.Uniques)
            yield return $"CONSTRAINT {Quote(u.Name)} UNIQUE NONCLUSTERED ({string.Join(", ", u.Fields.Select(f => $"{Quote(f)} ASC"))})";

        foreach (var c in entity.Checks)
            yield return $"CONSTRAINT {Quote(c.Name)} CHECK ({Expression(c.Expression)})";

        var declared = entity.Checks.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in entity.Fields.Where(f => !f.IsComputed))
        {
            // enum (flags 가 아닌) → 정의된 값만 허용. 같은 이름의 Check 를 손으로 적었으면 그것을 쓴다
            if (f.Type.Kind == TypeKind.Enum && FindEnum(f.Type, model) is { Flags: false } e && declared.Add($"CK_{entity.TableName}_{f.Name}"))
                yield return $"CONSTRAINT {Quote($"CK_{entity.TableName}_{f.Name}")} CHECK ({Quote(f.Name)} IN ({string.Join(", ", e.Values.Select(v => v.Value))}))";

            if (f.Type.Kind == TypeKind.Json && declared.Add($"CK_{entity.TableName}_{f.Name}_json"))
                yield return $"CONSTRAINT {Quote($"CK_{entity.TableName}_{f.Name}_json")} CHECK (ISJSON({Quote(f.Name)}) = 1)";
        }
    }

    private static string Description(string schema, string table, string? column, string text)
    {
        var sb = new StringBuilder(
            $"EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = {NString(text)},{Nl}" +
            $"\t@level0type = N'SCHEMA', @level0name = {NString(schema)}, @level1type = N'TABLE', @level1name = {NString(table)}");
        if (column is not null) sb.Append($",{Nl}\t@level2type = N'COLUMN', @level2name = {NString(column)}");
        sb.Append($"{Nl}GO{Nl}");
        return sb.ToString();
    }

    // ───────────────────────── 저장 프로시저 ─────────────────────────

    private string? Procedure(DomainDef domain, EntityDef entity, CrudOp op) => op switch
    {
        CrudOp.Get => Get(domain, entity),
        CrudOp.List => List(domain, entity),
        CrudOp.Insert => Insert(domain, entity),
        CrudOp.Update => CrudShape.UpdateFields(entity).Any() ? Update(domain, entity) : null,   // 검사기가 경고를 냈다
        CrudOp.Delete => Delete(domain, entity),
        _ => null,
    };

    private string Get(DomainDef domain, EntityDef entity)
    {
        var key = entity.KeyFields.Single();
        var body =
            SelectRow(domain, entity, $"{Quote(key.Name)} = @{Naming.SqlServerParam(key.Name)}") +
            $"{Nl}\t\tIF @@ROWCOUNT = 0{Nl}\t\t\tRETURN @ERROR_NOT_FOUND;{Nl}";
        return Proc(domain, entity, CrudOp.Get, $"{entity.Name} 단건 조회 (PK)", [Param(key)], body);
    }

    private string Lookup(DomainDef domain, EntityDef entity, UniqueDef unique)
    {
        var fields = unique.Fields.Select(n => entity.FindField(n)!).ToList();
        var where = string.Join($"{Nl}\t\tAND\t\t", fields.Select(f => $"{Quote(f.Name)} = @{Naming.SqlServerParam(f.Name)}"));
        var body =
            SelectRow(domain, entity, where) +
            $"{Nl}\t\tIF @@ROWCOUNT = 0{Nl}\t\t\tRETURN @ERROR_NOT_FOUND;{Nl}";
        return Proc(domain, entity, Naming.LookupProcedure(domain, entity, unique),
            $"{entity.Name} 단건 조회 ({unique.Name})", [.. fields.Select(Param)], body);
    }

    private string List(DomainDef domain, EntityDef entity)
    {
        var table = Qualified(domain.Schema, entity.TableName);
        var search = CrudShape.SearchFields(entity);
        var parameters = new List<string>();
        var sb = new StringBuilder();

        sb.Append($"\t\tIF @Offset IS NULL OR @Fetch IS NULL OR @Offset < 0 OR @Fetch < 1 OR @Fetch > 1000{Nl}\t\t\tRETURN @ERROR_INVALID_PARAM;{Nl}{Nl}");

        string? where = null;
        if (search.Count > 0)
        {
            var maxLength = CrudShape.SearchLength(entity, model);
            var patternLength = maxLength == LogicalType.Max || maxLength * 3 + 2 > LogicalType.MaxStringLength ? "MAX" : (maxLength * 3 + 2).ToString();
            parameters.Add($"@Search\t\tNVARCHAR({(maxLength == LogicalType.Max ? "MAX" : maxLength.ToString())})\t= NULL");
            sb.Append($"\t\t-- LIKE 특수 문자([ % _)는 문자 그대로 찾는다{Nl}");
            sb.Append($"\t\tDECLARE @Pattern NVARCHAR({patternLength}) = N'%' + REPLACE(REPLACE(REPLACE(@Search, N'[', N'[[]'), N'%', N'[%]'), N'_', N'[_]') + N'%';{Nl}{Nl}");
            where = $"(@Search IS NULL OR {string.Join(" OR ", search.Select(f => $"{Quote(f.Name)} LIKE @Pattern"))})";
        }
        // 거르기 (List filter): NULL 이면 거르지 않는다
        var conditions = where is null ? new List<string>() : [where];
        foreach (var f in CrudShape.FilterFields(entity))
        {
            var p = "@" + Naming.SqlServerParam(f.Name);
            parameters.Add(Param(f) + "\t= NULL");
            conditions.Add($"({p} IS NULL OR {Quote(f.Name)} = {p})");
        }
        where = conditions.Count == 0 ? null : string.Join($"{Nl}\t\tAND\t\t", conditions);
        parameters.Add("@Offset\t\tINT\t\t= 0");
        parameters.Add("@Fetch\t\tINT\t\t= 20");
        parameters.Add("@TotalCount\tINT\t\t= NULL OUTPUT");

        sb.Append($"\t\tSELECT\t@TotalCount = COUNT(*){Nl}\t\tFROM\t{table}");
        if (where is not null) sb.Append($"{Nl}\t\tWHERE\t{where}");
        sb.Append($";{Nl}{Nl}");

        var order = (entity.List?.Sort ?? []).Select(s => $"{Quote(s.Field)} {(s.Descending ? "DESC" : "ASC")}").ToList();
        order.AddRange(entity.KeyFields.Where(k => entity.List?.Sort.All(s => s.Field != k.Name) ?? true).Select(k => $"{Quote(k.Name)} ASC"));

        sb.Append($"\t\tSELECT{Nl}{SelectList(entity)}{Nl}\t\tFROM\t{table}");
        if (where is not null) sb.Append($"{Nl}\t\tWHERE\t{where}");
        sb.Append($"{Nl}\t\tORDER BY {string.Join(", ", order)}");
        sb.Append($"{Nl}\t\tOFFSET @Offset ROWS FETCH NEXT @Fetch ROWS ONLY;{Nl}");

        return Proc(domain, entity, CrudOp.List, $"{entity.Name} 목록 ({(CrudShape.FilterFields(entity).Count > 0 ? "검색 · 거르기 · 페이지" : "검색 · 페이지")})", parameters, sb.ToString());
    }

    private string Insert(DomainDef domain, EntityDef entity)
    {
        var table = Qualified(domain.Schema, entity.TableName);
        var fields = CrudShape.InsertFields(entity).ToList();
        var identity = entity.Fields.FirstOrDefault(f => f.Identity);

        var parameters = fields.Select(f =>
        {
            var p = Param(f);
            if (f.Nullable || f.Default is not null) return p + "\t= NULL";
            if (f.DefaultValue is not null) return p + $"\t= {Literal(f.DefaultValue, f.Type, model)}";
            return p;
        }).ToList();
        if (identity is not null) parameters.Add(Param(identity) + "\t= NULL OUTPUT");

        var sb = new StringBuilder();
        if (fields.Count == 0)
        {
            sb.Append($"\t\tINSERT {table} DEFAULT VALUES;{Nl}");
        }
        else
        {
            var values = fields.Select(f => f.Default is { } k && !f.Nullable
                ? $"ISNULL(@{Naming.SqlServerParam(f.Name)}, {DefaultExpression(k, Resolve(f.Type, model))})"
                : $"@{Naming.SqlServerParam(f.Name)}");
            sb.Append($"\t\tINSERT {table} ({string.Join(", ", fields.Select(f => Quote(f.Name)))}){Nl}");
            sb.Append($"\t\tVALUES ({string.Join(", ", values)});{Nl}");
        }

        string where;
        if (identity is not null)
        {
            sb.Append($"{Nl}\t\tSET @{Naming.SqlServerParam(identity.Name)} = SCOPE_IDENTITY();{Nl}");
            where = $"{Quote(identity.Name)} = @{Naming.SqlServerParam(identity.Name)}";
        }
        else
        {
            where = string.Join(" AND ", entity.KeyFields.Select(k => $"{Quote(k.Name)} = @{Naming.SqlServerParam(k.Name)}"));
        }

        sb.Append(Nl).Append(SelectRow(domain, entity, where));
        return Proc(domain, entity, CrudOp.Insert, $"{entity.Name} 추가 → 추가된 행", parameters, sb.ToString());
    }

    private string Update(DomainDef domain, EntityDef entity)
    {
        var table = Qualified(domain.Schema, entity.TableName);
        var key = entity.KeyFields.Single();
        var fields = CrudShape.UpdateFields(entity).ToList();
        var keyWhere = $"{Quote(key.Name)} = @{Naming.SqlServerParam(key.Name)}";

        var sets = fields.Select(f => $"{Quote(f.Name)} = @{Naming.SqlServerParam(f.Name)}");
        var body =
            $"\t\tUPDATE\t{table}{Nl}" +
            $"\t\tSET\t\t{string.Join($",{Nl}\t\t\t\t", sets)}{Nl}" +
            $"\t\tWHERE\t{keyWhere}{VersionWhere(entity)};{Nl}{Nl}" +
            NoRow(table, entity, keyWhere) + Nl +
            SelectRow(domain, entity, keyWhere);
        return Proc(domain, entity, CrudOp.Update, $"{entity.Name} 수정 (PK) → 수정된 행", [Param(key), .. fields.Select(Param), .. VersionParam(entity)], body);
    }

    private string Delete(DomainDef domain, EntityDef entity)
    {
        var table = Qualified(domain.Schema, entity.TableName);
        var key = entity.KeyFields.Single();
        var keyWhere = $"{Quote(key.Name)} = @{Naming.SqlServerParam(key.Name)}";
        var body =
            $"\t\tDELETE\t{table}{Nl}" +
            $"\t\tWHERE\t{keyWhere}{VersionWhere(entity)};{Nl}{Nl}" +
            NoRow(table, entity, keyWhere);
        return Proc(domain, entity, CrudOp.Delete, $"{entity.Name} 삭제 (PK)", [Param(key), .. VersionParam(entity)], body);
    }

    /// <summary>동시성 토큰 파라미터 (rowversion 필드가 있을 때만, 맨 뒤). NULL 이면 검사하지 않는다.</summary>
    private static IEnumerable<string> VersionParam(EntityDef entity)
        => entity.RowVersion is { } version ? [$"@{Naming.SqlServerParam(version.Name)}\tBIGINT\t= NULL"] : [];

    private static string VersionWhere(EntityDef entity)
    {
        if (entity.RowVersion is not { } version) return "";
        var p = "@" + Naming.SqlServerParam(version.Name);
        return $"{Nl}\t\tAND\t\t({p} IS NULL OR {Quote(version.Name)} = CAST({p} AS BINARY(8)))";
    }

    /// <summary>바뀐 행이 없을 때: 행은 있는데 버전이 다르면 412, 행이 없으면 3.</summary>
    private static string NoRow(string table, EntityDef entity, string keyWhere)
        => entity.RowVersion is null
            ? $"\t\tIF @@ROWCOUNT = 0{Nl}\t\t\tRETURN @ERROR_NOT_FOUND;{Nl}"
            : $"\t\tIF @@ROWCOUNT = 0{Nl}\t\tBEGIN{Nl}" +
              $"\t\t\tIF EXISTS (SELECT 1 FROM {table} WHERE {keyWhere}){Nl}\t\t\t\tRETURN @ERROR_VERSION_MISMATCH;{Nl}" +
              $"\t\t\tRETURN @ERROR_NOT_FOUND;{Nl}\t\tEND{Nl}";

    private string Param(FieldDef f) => $"@{Naming.SqlServerParam(f.Name)}\t{Type(f, model)}";

    /// <summary>rowversion 은 BIGINT 로 읽는다 (C# long · ETag).</summary>
    private static string SelectList(EntityDef entity)
        => string.Join($",{Nl}", entity.Fields.Select(f => f.IsRowVersion
            ? $"\t\t\tCAST({Quote(f.Name)} AS BIGINT) AS {Quote(f.Name)}"
            : $"\t\t\t{Quote(f.Name)}"));

    private static string SelectRow(DomainDef domain, EntityDef entity, string where)
        => $"\t\tSELECT{Nl}{SelectList(entity)}{Nl}\t\tFROM\t{Qualified(domain.Schema, entity.TableName)}{Nl}\t\tWHERE\t{where};{Nl}";

    private string Proc(DomainDef domain, EntityDef entity, CrudOp op, string summary, IReadOnlyList<string> parameters, string body)
        => Proc(domain, entity, Naming.CrudProcedure(domain, entity, op), summary, parameters, body);

    private string Proc(DomainDef domain, EntityDef entity, string name, string summary, IReadOnlyList<string> parameters, string body)
    {
        var sb = new StringBuilder();
        sb.Append(GeneratedText.SqlHeader(sourceOf(entity.Location), $"엔티티 {entity.Name}")).Append(Nl);
        sb.Append($"-- [{domain.Name}] {summary}{Nl}");
        sb.Append($"CREATE PROCEDURE {Qualified(domain.Schema, name)}{Nl}");
        if (parameters.Count > 0) sb.Append(string.Join($",{Nl}", parameters.Select(p => "\t" + p))).Append(Nl);
        sb.Append($$"""
            AS
            BEGIN
            	SET NOCOUNT, XACT_ABORT ON;

            	--################################################
            	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
            	-- Declare Common Error Variable
            			@ERROR_SQL_SUCCESS		INT = 0,
            			@ERROR_SQL_EXCEPTION	INT = 1,
            			@ERROR_INVALID_PARAM	INT = 2,
            			@ERROR_NOT_FOUND		INT = 3
            """.Replace("\r\n", "\n"));
        sb.Append(entity.RowVersion is null ? $";{Nl}" : $",{Nl}\t\t\t@ERROR_VERSION_MISMATCH\tINT = 412;{Nl}");
        sb.Append($$"""
            	--################################################

            	BEGIN TRY

            """.Replace("\r\n", "\n"));
        sb.Append(body);
        // 외래 키에 걸린 엔티티(참조하거나 참조되는)는 547 도 Conflict 로 돌려준다 — 547 은 CHECK 위반과 번호가 같아 메시지로 가른다
        var referenced = entity.References.Count > 0 || domain.Entities.Any(e => e.References.Any(r => r.Entity == entity.Name));
        var rethrow = referenced
            ? """
            		-- 유니크 키 · 외래 키 위반은 오류 로그에 남기지 않고 그대로 던진다 (호출 쪽 dialect 가 Conflict 로 바꾼다). 547 중 CHECK 위반(메시지에 FOREIGN KEY · REFERENCE 가 없음)은 로그에 남긴다
            		IF ERROR_NUMBER() IN (2601, 2627) OR (ERROR_NUMBER() = 547 AND (ERROR_MESSAGE() LIKE N'%FOREIGN KEY%' OR ERROR_MESSAGE() LIKE N'%REFERENCE%'))
            """
            : """
            		-- 유니크 키 위반은 오류 로그에 남기지 않고 그대로 던진다 (호출 쪽 dialect 가 Conflict 로 바꾼다)
            		IF ERROR_NUMBER() IN (2601, 2627)
            """;
        sb.Append($$"""

            		RETURN @ERROR_SQL_SUCCESS;
            	END TRY
            	BEGIN CATCH
            		IF XACT_STATE() <> 0 AND @INIT_TRANCOUNT = 0
            			ROLLBACK;

            {{rethrow}}
            			THROW;

            		DECLARE
            			@ERROR_NUMBER		INT				= ERROR_NUMBER(),
            			@ERROR_SEVERITY		INT				= ERROR_SEVERITY(),
            			@ERROR_STATE		INT				= ERROR_STATE(),
            			@ERROR_PROCEDURE	NVARCHAR(128)	= ERROR_PROCEDURE(),
            			@ERROR_LINE			INT				= ERROR_LINE(),
            			@ERROR_MESSAGE		NVARCHAR(2048)	= ERROR_MESSAGE(),
            			@CALLER				NVARCHAR(MAX)	= OBJECT_NAME(@@PROCID);

            		EXEC	dbo.uspLogErrorHandle
            					@ERROR_NUMBER,
            					@ERROR_SEVERITY,
            					@ERROR_STATE,
            					@ERROR_PROCEDURE,
            					@ERROR_LINE,
            					@ERROR_MESSAGE,
            					@CALLER

            		RETURN @ERROR_SQL_EXCEPTION;
            	END CATCH
            END
            GO
            """.Replace("\r\n", "\n"));
        return sb.ToString();
    }
}
