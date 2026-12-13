using System.Globalization;
using System.Text;
using Neo.CodeGen.Model;
using static Neo.CodeGen.Emit.CSharp.CSharpSyntax;

namespace Neo.CodeGen.Emit.CSharp;

/// <summary>
/// EF 모드 (<c>"data": "ef"</c>, docs/ENTITY_CODEGEN.md §11.5) — Infrastructure 에:
/// <list type="bullet">
/// <item>&lt;엔티티&gt;Entity (partial) + &lt;엔티티&gt;EntityConfiguration — 테이블 · 열 이름은 SQL Server 프로시저 모드와 같다 (엔티티 이름 · 필드 이름)</item>
/// <item>&lt;엔티티&gt;Repository — I&lt;엔티티&gt;Repository 의 EF 구현. 오류는 프로시저 저장소와 같다 (NotFound · Conflict · 412)</item>
/// </list>
/// 동시성 토큰(rowversion)은 모든 엔진에서 BIGINT 이고 저장소가 수정할 때 1 씩 올린다 (SQLite 에서도 같게 — EF 의 ConcurrencyToken).
/// </summary>
public sealed partial class CSharpEmitter
{
    /// <summary>저장소 멤버: 시그니처 · 프로시저 본문, 그리고 EF 본문을 만들 작업 (Op 또는 유니크 조회).</summary>
    private sealed record RepoMember(CrudOp? Op, UniqueDef? Lookup, string Signature, string Body);

    private static string EfEntity(EntityDef e) => $"{e.Name}Entity";

    private bool UsesEnum(EntityDef e) => e.Fields.Any(f => f.Type.Kind == TypeKind.Enum);

    // ───────────────────────── 엔티티 · 구성 ─────────────────────────

    private string EfEntityFile(EntityDef e)
    {
        var entity = EfEntity(e);
        var sb = new StringBuilder(Header(e.Location));
        sb.Append(Usings([
            "Microsoft.EntityFrameworkCore", "Microsoft.EntityFrameworkCore.Metadata.Builders",
            .. UsesEnum(e) ? new[] { ContractsNs } : []]));
        sb.Append($"{Nl}namespace {InfraNs};{Nl}{Nl}");

        sb.Append($"/// <summary>{Doc(e.Description ?? e.Name)} — EF 엔티티 (테이블 {Doc(e.TableName)}). 동작을 더하려면 partial 클래스를 쓴다.</summary>{Nl}");
        sb.Append($"public sealed partial class {entity}{Nl}{{{Nl}");
        sb.Append(string.Join(Nl, e.Fields.Select(f =>
            Summary(f.Description, "    ") + $"    public {Type(f, model)} {Prop(f)} {{ get; set; }}{(f.IsRowVersion ? "" : Initializer(f))}{Nl}")));
        sb.Append($"}}{Nl}{Nl}");

        sb.Append($"/// <summary>{entity} 매핑 — DbContext(NeoDbContext · NeoIdentityDbContext)가 이 어셈블리에서 찾아 적용한다.</summary>{Nl}");
        sb.Append($"internal sealed partial class {entity}Configuration : IEntityTypeConfiguration<{entity}>{Nl}{{{Nl}");
        sb.Append($"    public void Configure(EntityTypeBuilder<{entity}> b){Nl}    {{{Nl}");
        sb.Append(e.Description is null
            ? $"        b.ToTable({String(e.TableName)});{Nl}"
            : $"        b.ToTable({String(e.TableName)}, t => t.HasComment({String(e.Description)}));{Nl}");
        sb.Append($"        b.HasKey({Selector(e.KeyFields.ToList())});{Nl}");

        foreach (var f in e.Fields)
            sb.Append($"        b.Property(x => x.{Prop(f)}){PropertyConfig(f)};{Nl}");

        foreach (var u in e.Uniques)
            sb.Append($"        b.HasIndex({Selector([.. u.Fields.Select(n => e.FindField(n)!)])}).IsUnique().HasDatabaseName({String(u.Name)});{Nl}");
        // 외래 키: 탐색 속성 없이 (Dto 와 같은 평평한 엔티티) 키만 잇는다. 이름 · 삭제 규칙은 프로시저 모드 SQL 과 같다
        foreach (var r in e.References)
        {
            var target = model.Domains.SelectMany(x => x.Entities).First(x => x.Name == r.Entity);
            var behavior = r.OnDelete switch
            {
                ReferenceAction.Cascade => "Cascade",
                ReferenceAction.SetNull => "SetNull",
                _ => "Restrict",
            };
            sb.Append($"        b.HasOne<{EfEntity(target)}>().WithMany().HasForeignKey({Selector([.. r.Fields.Select(n => e.FindField(n)!)])}){Nl}");
            sb.Append($"            .HasConstraintName({String(r.Name)}).OnDelete(DeleteBehavior.{behavior});{Nl}");
        }

        foreach (var i in e.AllIndexes)   // 외래 키 자동 인덱스 포함 — EF 관례 인덱스 대신 같은 이름으로
        {
            var descending = i.Columns.Any(c => c.Descending)
                ? $".IsDescending({string.Join(", ", i.Columns.Select(c => c.Descending ? "true" : "false"))})"
                : "";
            sb.Append($"        b.HasIndex({Selector([.. i.Columns.Select(c => e.FindField(c.Field)!)])}).HasDatabaseName({String(i.Name)}){descending};{Nl}");
        }

        sb.Append($"{Nl}        ConfigureCustom(b);{Nl}");
        sb.Append($"    }}{Nl}{Nl}");
        sb.Append($"    /// <summary>{Nl}");
        sb.Append($"    /// 손코드 확장 (선택): 같은 네임스페이스에 partial class {entity}Configuration 을 두고 구현한다 —{Nl}");
        sb.Append($"    /// CHECK 제약 · 계산 컬럼 · 엔진별 타입처럼 XML 로 쓸 수 없는 것 (NEO2022). 엔진은 NeoModelConventions.CurrentProvider.{Nl}");
        sb.Append($"    /// 바꾼 뒤에는 ./scripts/add-migration.ps1 로 4개 엔진 마이그레이션을 만든다 (docs/ENTITY_CODEGEN.md §11.5).{Nl}");
        sb.Append($"    /// </summary>{Nl}");
        sb.Append($"    partial void ConfigureCustom(EntityTypeBuilder<{entity}> b);{Nl}");
        sb.Append($"}}{Nl}");
        return sb.ToString();
    }

    private static string Selector(IReadOnlyList<FieldDef> fields)
        => fields.Count == 1 ? $"x => x.{Prop(fields[0])}" : $"x => new {{ {string.Join(", ", fields.Select(f => "x." + Prop(f)))} }}";

    private string PropertyConfig(FieldDef f)
    {
        var resolved = CrudShape.Resolve(f.Type, model);
        var sb = new StringBuilder($".HasColumnName({String(f.Name)})");

        // 키 값 생성: identity 는 DB 가, 아니면 앱이 정한다 (EF 는 정수 · Guid 키를 기본으로 DB 생성으로 보므로 명시)
        if (f.Identity) sb.Append(".ValueGeneratedOnAdd()");
        else if (f.Key) sb.Append(".ValueGeneratedNever()");

        if (IsReference(resolved) && !f.Nullable) sb.Append(".IsRequired()");
        switch (resolved.Kind)
        {
            case TypeKind.String or TypeKind.Binary when resolved.Length is > 0 and var length:
                sb.Append(CultureInfo.InvariantCulture, $".HasMaxLength({length})");
                break;
            case TypeKind.SysName:
                sb.Append(CultureInfo.InvariantCulture, $".HasMaxLength({LogicalType.SysNameLength})");
                break;
            case TypeKind.Decimal:
                sb.Append(CultureInfo.InvariantCulture, $".HasPrecision({resolved.Precision}, {resolved.Scale})");
                break;
            // 정밀도 7 은 엔진 기본값 그대로 (SQL Server datetime2(7), MySQL · PostgreSQL 은 최대 6)
            case TypeKind.DateTime or TypeKind.DateTimeOffset when resolved.Precision is < 7 and var precision:
                sb.Append(CultureInfo.InvariantCulture, $".HasPrecision({precision})");
                break;
        }

        if (f.IsRowVersion) sb.Append(".IsConcurrencyToken()");
        if (f.Description is not null) sb.Append($".HasComment({String(f.Description)})");
        return sb.ToString();
    }

    // ───────────────────────── 저장소 ─────────────────────────

    private string EfRepositoryClass(EntityDef e, IReadOnlyList<RepoMember> members)
    {
        var entity = EfEntity(e);
        var dto = Dto(e);
        var sb = new StringBuilder();
        sb.Append(e.Owner is { } owner
            ? $"/// <summary>{Nl}/// {Doc(e.Name)} EF 저장소. 쓰기는 바로 저장한다 (SaveChanges) — 프로시저 저장소와 같은 동작.{Nl}" +
              $"/// 소유자 필드 {Doc(owner.Name)}: 지금 범위(IOwnerScope — 기본은 로그인 사용자)의 행만 다룬다 (남의 행은 없는 행과 같게 404). 추가하면 범위의 사용자 ID 가 들어간다.{Nl}/// </summary>{Nl}"
            : $"/// <summary>{Doc(e.Name)} EF 저장소. 쓰기는 바로 저장한다 (SaveChanges) — 프로시저 저장소와 같은 동작.</summary>{Nl}");
        sb.Append(e.Owner is null
            ? $"internal sealed partial class {e.Name}Repository(DbContext db) : I{e.Name}Repository{Nl}{{{Nl}"
            : $"internal sealed partial class {e.Name}Repository(DbContext db, IOwnerScope owners) : I{e.Name}Repository{Nl}{{{Nl}");
        sb.Append($"    private DbSet<{entity}> Rows => db.Set<{entity}>();{Nl}{Nl}");

        foreach (var m in members)
            sb.Append($"    public async {m.Signature}{Nl}    {{{Nl}{EfBody(e, m)}    }}{Nl}{Nl}");

        if (e.Owner is { } o)
        {
            sb.Append($"    /// <summary>지금 범위의 행만 (모든 사용자 범위면 거르지 않는다).</summary>{Nl}");
            sb.Append($"    private static IQueryable<{entity}> Owned(IQueryable<{entity}> rows, DataOwner owner){Nl}");
            sb.Append($"    {{{Nl}        if (owner.All) return rows;{Nl}        var userId = owner.UserId;{Nl}");
            sb.Append($"        return rows.Where(x => x.{Prop(o)} == userId);{Nl}    }}{Nl}{Nl}");
        }

        var read = CrudShape.ReadFields(e).ToList();
        sb.Append($"    internal static {dto} Map({entity} x) => new({Nl}");
        sb.Append(string.Join($",{Nl}", read.Select(f => $"        {MapValue(f)}")));
        sb.Append($");{Nl}}}{Nl}");
        return sb.ToString();
    }

    /// <summary>시각은 UTC 로 저장한다 — SQL Server · MySQL · SQLite 는 Unspecified 로 읽으므로 Utc 로 표시 (프로시저 저장소와 같게).</summary>
    private string MapValue(FieldDef f)
    {
        var value = $"x.{Prop(f)}";
        if (CrudShape.Resolve(f.Type, model).Kind != TypeKind.DateTime) return value;
        return f.Nullable
            ? $"{value} is {{ }} {Arg(f).TrimStart('@')}Value ? DateTime.SpecifyKind({Arg(f).TrimStart('@')}Value, DateTimeKind.Utc) : null"
            : $"DateTime.SpecifyKind({value}, DateTimeKind.Utc)";
    }

    private string EfBody(EntityDef e, RepoMember m)
    {
        const string i = "        ";
        const string cfg = ".ConfigureAwait(false)";
        var dto = Dto(e);
        var version = e.RowVersion;
        var notFound = $"EfStore.NotFound(\"{e.Name}\", {KeyArgs(e)})";
        var owner = e.Owner;
        var findByKey = "x => " + string.Join(" && ", e.KeyFields.Select(k => $"x.{Prop(k)} == {Arg(k)}"));
        string Source(bool tracking)
        {
            var rows = tracking ? "Rows" : "Rows.AsNoTracking()";
            return owner is null ? rows : $"Owned({rows}, {DataOwnerVar})";
        }

        var sb = new StringBuilder();
        if (owner is not null)
        {
            // 로그인하지 않았고 범위도 없는 호출 — API 는 로그인을 요구하므로 HTTP 로는 오지 않는다
            var resultType = m.Op switch
            {
                CrudOp.List => $"PagedResult<{dto}>",
                CrudOp.Delete => null,
                _ => dto,
            };
            sb.Append(OwnerPrelude(e, resultType, insert: m.Op == CrudOp.Insert && m.Lookup is null));
        }
        sb.Append($"{i}await db.UseTransactionAsync(transaction, cancellationToken){cfg};{Nl}");

        if (m.Lookup is { } u)
        {
            var predicate = string.Join(" && ", u.Fields.Select(n => e.FindField(n)!).Select(f => $"x.{Prop(f)} == {Arg(f)}"));
            sb.Append($"{i}var row = await {Source(false)}.FirstOrDefaultAsync(x => {predicate}, cancellationToken){cfg};{Nl}");
            sb.Append($"{i}return row is null{Nl}");
            sb.Append($"{i}    ? Result.Failure<{dto}>(EfStore.NotFound(\"{e.Name}\", {string.Join(", ", u.Fields.Select(n => Arg(e.FindField(n)!)))})){Nl}");
            sb.Append($"{i}    : Result.Success(Map(row));{Nl}");
            return sb.ToString();
        }

        switch (m.Op)
        {
            case CrudOp.Get:
                sb.Append($"{i}var row = await {Source(false)}.FirstOrDefaultAsync({findByKey}, cancellationToken){cfg};{Nl}");
                sb.Append($"{i}return row is null ? Result.Failure<{dto}>({notFound}) : Result.Success(Map(row));{Nl}");
                break;

            case CrudOp.List:
            {
                sb.Append($"{i}var query = {Source(false)};{Nl}");
                var search = CrudShape.SearchFields(e);
                if (search.Count > 0)
                {
                    // DB 마다 대소문자 규칙이 다르므로 소문자로 맞춰 비교한다
                    var terms = search.Select(f => f.Nullable
                        ? $"(x.{Prop(f)} != null && x.{Prop(f)}.ToLower().Contains(term))"
                        : $"x.{Prop(f)}.ToLower().Contains(term)");
                    sb.Append($"{i}if (!string.IsNullOrWhiteSpace(search)){Nl}{i}{{{Nl}");
                    sb.Append($"{i}    var term = search.Trim().ToLower();{Nl}");
                    sb.Append($"{i}    query = query.Where(x => {string.Join(" || ", terms)});{Nl}{i}}}{Nl}");
                }
                foreach (var p in CrudShape.FilterParams(e))
                    sb.Append(EfFilter(p));
                sb.Append($"{i}var total = await query.CountAsync(cancellationToken){cfg};{Nl}");
                sb.Append($"{i}var rows = await query{Order(e)}.Skip(page.Skip).Take(page.Size).ToListAsync(cancellationToken){cfg};{Nl}");
                sb.Append($"{i}return Result.Success(new PagedResult<{dto}>(rows.ConvertAll(Map), page.Page, page.Size, total));{Nl}");
                break;
            }

            case CrudOp.Insert:
            {
                sb.Append(OwnedParentChecks(e, CrudShape.WriteFields(e), dto));
                sb.Append($"{i}var row = new {EfEntity(e)}{Nl}{i}{{{Nl}");
                foreach (var (field, value) in InsertValues(e))
                    sb.Append($"{i}    {Prop(field)} = {value},{Nl}");
                sb.Append($"{i}}};{Nl}");
                sb.Append($"{i}Rows.Add(row);{Nl}");
                sb.Append($"{i}if (await db.TrySaveChangesAsync(cancellationToken){cfg} is {{ }} error) return Result.Failure<{dto}>(error);{Nl}");
                sb.Append($"{i}await db.Entry(row).ReloadAsync(cancellationToken){cfg};   // DB 가 바꾼 값 (identity · 시각 정밀도){Nl}");
                sb.Append($"{i}return Result.Success(Map(row));{Nl}");
                break;
            }

            case CrudOp.Update:
                sb.Append($"{i}var row = await {Source(true)}.FirstOrDefaultAsync({findByKey}, cancellationToken){cfg};{Nl}");
                sb.Append($"{i}if (row is null) return Result.Failure<{dto}>({notFound});{Nl}");
                if (version is not null)
                    sb.Append($"{i}if ({Arg(version)} is not null && row.{Prop(version)} != {Arg(version)}) return Result.Failure<{dto}>(Error.VersionMismatch());{Nl}");
                sb.Append(OwnedParentChecks(e, CrudShape.UpdateFields(e), dto));
                foreach (var f in CrudShape.UpdateFields(e))
                    sb.Append($"{i}row.{Prop(f)} = request.{Prop(f)};{Nl}");
                if (version is not null)
                    sb.Append($"{i}row.{Prop(version)}++;{Nl}");
                sb.Append($"{i}if (await db.TrySaveChangesAsync(cancellationToken){cfg} is {{ }} error) return Result.Failure<{dto}>(error);{Nl}");
                sb.Append($"{i}await db.Entry(row).ReloadAsync(cancellationToken){cfg};{Nl}");
                sb.Append($"{i}return Result.Success(Map(row));{Nl}");
                break;

            case CrudOp.Delete:
                sb.Append($"{i}var row = await {Source(true)}.FirstOrDefaultAsync({findByKey}, cancellationToken){cfg};{Nl}");
                sb.Append($"{i}if (row is null) return Result.Failure({notFound});{Nl}");
                if (version is not null)
                    sb.Append($"{i}if ({Arg(version)} is not null && row.{Prop(version)} != {Arg(version)}) return Result.Failure(Error.VersionMismatch());{Nl}");
                sb.Append($"{i}Rows.Remove(row);{Nl}");
                sb.Append($"{i}return await db.TrySaveChangesAsync(cancellationToken){cfg} is {{ }} error ? Result.Failure(error) : Result.Success();{Nl}");
                break;
        }
        return sb.ToString();
    }

    /// <summary>목록 거르기 한 매개변수 → Where. null (여러 값은 비어도) 이면 거르지 않는다.</summary>
    private string EfFilter(FilterParam p)
    {
        const string i = "        ";
        var arg = FilterArg(p);
        var column = $"x.{Prop(p.Field)}";
        var value = IsReference(CrudShape.Resolve(p.Field.Type, model)) ? arg : $"{arg}.Value";
        return p.Kind switch
        {
            FilterParamKind.Equals => $"{i}if ({arg} is not null) query = query.Where(x => {column} == {arg});{Nl}",
            // 배열 Contains — EF 가 IN (…) 또는 JSON 배열 비교로 옮긴다. null 허용 열은 값으로 비교
            FilterParamKind.In => p.Field.Nullable
                ? $"{i}if ({arg} is {{ Length: > 0 }}) query = query.Where(x => {column} != null && {arg}.Contains({column}.Value));{Nl}"
                : $"{i}if ({arg} is {{ Length: > 0 }}) query = query.Where(x => {arg}.Contains({column}));{Nl}",
            FilterParamKind.From => $"{i}if ({arg} is not null) query = query.Where(x => {column} >= {value});{Nl}",
            FilterParamKind.To => $"{i}if ({arg} is not null) query = query.Where(x => {column} <= {value});{Nl}",
            FilterParamKind.IsNull => $"{i}if ({arg} is not null) query = {arg}.Value ? query.Where(x => {column} == null) : query.Where(x => {column} != null);{Nl}",
            _ => "",
        };
    }

    /// <summary>소유자 필드가 있는 저장소에서 범위의 사용자 ID 를 담는 지역 변수 (추가할 때 — 필드 인자 이름과 겹치지 않게).</summary>
    private const string CurrentUserId = "currentUserId";

    /// <summary>
    /// 소유자 필드가 있는 엔티티가 요청으로 받은 외래 키로 부모를 가리킬 때, 부모에도 소유자 필드가 있으면 범위의 사용자 행인지 확인한다 (모든 사용자 범위면 건너뛴다).
    /// 아니면 외래 키 위반과 같은 409 (남의 행이 있는지 알려 주지 않는다). 외래 키 열이 null 이면 검사하지 않는다.
    /// </summary>
    private string OwnedParentChecks(EntityDef e, IEnumerable<FieldDef> written, string dto)
    {
        if (e.Owner is null) return "";
        const string i = "        ";
        var names = written.Select(f => f.Name).ToHashSet();
        var sb = new StringBuilder();
        foreach (var r in e.References.Where(r => r.Fields.All(names.Contains)))
        {
            var target = model.Domains.SelectMany(x => x.Entities).First(x => x.Name == r.Entity);
            if (target.Owner is not { } parentOwner) continue;

            var fields = r.Fields.Select(n => e.FindField(n)!).ToList();
            var keys = target.KeyFields.ToList();
            var present = string.Concat(fields.Where(f => f.Nullable).Select(f => $"request.{Prop(f)} != null && "));
            var match = string.Join(" && ", fields.Select((f, n) => $"p.{Prop(keys[n])} == request.{Prop(f)}").Append($"p.{Prop(parentOwner)} == {DataOwnerVar}.UserId"));
            sb.Append($"{i}if (!{DataOwnerVar}.All && {present}!await db.Set<{EfEntity(target)}>().AnyAsync(p => {match}, cancellationToken).ConfigureAwait(false)){Nl}");
            sb.Append($"{i}    return Result.Failure<{dto}>(EfStore.ReferenceViolation());   // {Doc(r.Name)}: 남의 {Doc(target.Name)}{Nl}");
        }
        return sb.ToString();
    }

    /// <summary>
    /// 목록 정렬: List sort 순서, 마지막에 키 (페이지가 흔들리지 않게). sort 가 없으면 키.
    /// nulls first · last 는 엔진마다 다른 기본값 대신 (열 == null) 로 먼저 정렬한다.
    /// </summary>
    private static string Order(EntityDef e)
    {
        var sb = new StringBuilder();
        var n = 0;
        foreach (var c in CrudShape.Order(e))
        {
            var field = e.FindField(c.Field)!;
            if (c.NullsFirst is { } first && field.Nullable)
                sb.Append($".{(n++ == 0 ? "OrderBy" : "ThenBy")}{(first ? "Descending" : "")}(x => x.{Prop(field)} == null)");
            sb.Append($".{(n++ == 0 ? "OrderBy" : "ThenBy")}{(c.Descending ? "Descending" : "")}(x => x.{Prop(field)})");
        }
        return sb.ToString();
    }

    /// <summary>
    /// 추가할 때 채우는 값: 요청 필드, 기본값 now · newid (DB 기본값 대신 앱이 넣는다), 동시성 토큰 1, 소유자 = 로그인 사용자 ID.
    /// 고정 기본값(defaultValue)은 엔티티 초기값이 채운다. identity · 계산 컬럼은 DB 가 만든다.
    /// </summary>
    private IEnumerable<(FieldDef Field, string Value)> InsertValues(EntityDef e)
    {
        var write = CrudShape.WriteFields(e).Select(f => f.Name).ToHashSet();
        foreach (var f in e.Fields.Where(f => !f.Identity && !f.IsComputed))
        {
            if (f.IsRowVersion)
            {
                yield return (f, "1");
                continue;
            }
            if (f.Owner)
            {
                yield return (f, CurrentUserId);
                continue;
            }
            if (write.Contains(f.Name))
            {
                yield return (f, $"request.{Prop(f)}");
                continue;
            }
            var generated = (f.Default, CrudShape.Resolve(f.Type, model).Kind) switch
            {
                (DefaultKeyword.UtcNow, TypeKind.DateTime) => "DateTime.UtcNow",
                (DefaultKeyword.UtcNow, TypeKind.DateTimeOffset) => "DateTimeOffset.UtcNow",
                (DefaultKeyword.UtcNow, TypeKind.Date) => "DateOnly.FromDateTime(DateTime.UtcNow)",
                (DefaultKeyword.NewId, TypeKind.Guid) => "Guid.NewGuid()",
                _ => null,
            };
            if (generated is not null) yield return (f, generated);
        }
    }
}
