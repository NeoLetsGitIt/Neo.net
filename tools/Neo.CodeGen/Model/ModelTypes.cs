namespace Neo.CodeGen.Model;

/// <summary>대상 DB 엔진. XML 에서는 sqlserver / postgresql / mysql / mariadb 로 쓴다.</summary>
public enum Engine
{
    SqlServer,
    PostgreSql,
    MySql,
    MariaDb,
}

/// <summary>오류 종류. Neo.Core 의 ErrorType 과 같은 이름.</summary>
public enum ErrorKind
{
    Failure,
    Validation,
    NotFound,
    Conflict,
    Unauthorized,
    Forbidden,

    /// <summary>412 — 동시성 토큰(If-Match)이 맞지 않음. 공통 코드 412 전용 (도메인 Error 에는 쓰지 않는다).</summary>
    PreconditionFailed,
}

/// <summary>필드를 API 의 응답(Read) · 요청(Write) 에 넣을지.</summary>
[Flags]
public enum ApiAccess
{
    None = 0,
    Read = 1,
    Write = 2,
    ReadWrite = Read | Write,
}

/// <summary>엔진마다 다르게 바뀌는 논리 기본값.</summary>
public enum DefaultKeyword
{
    /// <summary>현재 시각 — 언제나 UTC (`now` · `utcnow`): SYSUTCDATETIME() / now() (timestamptz) / UTC_TIMESTAMP(p). 시각은 UTC 로 저장한다.</summary>
    UtcNow,
    /// <summary>접속 계정 (SUSER_SNAME() / session_user / CURRENT_USER()).</summary>
    CurrentUser,
    /// <summary>접속한 클라이언트 (HOST_NAME() / inet_client_addr() …).</summary>
    ClientHost,
    /// <summary>새 GUID (NEWID() / gen_random_uuid() / UUID()).</summary>
    NewId,
}

public enum Collation
{
    /// <summary>대소문자 · 악센트를 구분하는 바이트 비교 (BIN2 / COLLATE "C" / utf8mb4_bin).</summary>
    Binary,
}

public enum CrudOp
{
    Get,
    List,
    Insert,
    Update,
    Delete,
}

public enum ApiMode
{
    None,
    ReadOnly,
    Crud,
}

public enum BindSource
{
    Route,
    Query,
    Body,
}

/// <summary>엔진마다 다른 저장 프로시저 결과 형태.</summary>
public enum ProcResultShape
{
    /// <summary>OUTPUT / OUT 파라미터.</summary>
    Output,
    /// <summary>반환값 하나 (PostgreSQL RETURNS 스칼라).</summary>
    Scalar,
    /// <summary>결과 행 하나.</summary>
    Row,
    /// <summary>결과 행 여러 개.</summary>
    Rows,
}

/// <summary>XML 안의 위치. 진단 메시지에 쓴다.</summary>
public sealed record SourceLocation(string File, int Line)
{
    public static readonly SourceLocation None = new("", 0);

    public override string ToString() => Line > 0 ? $"{File}({Line})" : File;
}

/// <summary>
/// 엔진 중립 식 (계산 컬럼 · CHECK). {필드이름} 자리표시자는 엔진별로 인용된 컬럼 이름으로 바뀐다.
/// 엔진마다 다른 식이 필요하면 <see cref="PerEngine"/> 에 둔다.
/// </summary>
public sealed record ExpressionDef(string? Generic, IReadOnlyDictionary<Engine, string> PerEngine)
{
    public string? For(Engine engine) => PerEngine.TryGetValue(engine, out var e) ? e : Generic;

    public IEnumerable<string> AllTexts() => PerEngine.Values.Prepend(Generic).OfType<string>();
}

public sealed record EntityModel(IReadOnlyList<DomainDef> Domains)
{
    public IEnumerable<EntityDef> Entities => Domains.SelectMany(d => d.Entities);
}

public sealed record DomainDef(
    string Name,
    string Schema,
    string ErrorPrefix,
    string? Description,
    IReadOnlyList<ErrorDef> Errors,
    IReadOnlyList<EnumDef> Enums,
    IReadOnlyList<EntityDef> Entities,
    IReadOnlyList<ProcDef> Procs,
    SourceLocation Location,
    IReadOnlyList<ActionDef>? ActionList = null)
{
    /// <summary>모델 파일의 액션 선언 (§3.6 — 손으로 구현하는 업무 API: 서버 인터페이스 · 엔드포인트 · C# · TS 클라이언트를 만든다).</summary>
    public IReadOnlyList<ActionDef> Actions => ActionList ?? [];
}

public sealed record ErrorDef(int Code, ErrorKind Kind, string Key, string? Description, SourceLocation Location);

public sealed record EnumDef(
    string Name,
    LogicalType BaseType,
    bool Flags,
    IReadOnlyList<EnumValueDef> Values,
    string? Description,
    SourceLocation Location);

public sealed record EnumValueDef(string Name, long Value, string? Description, SourceLocation Location);

public sealed record EntityDef(
    int Id,
    string Name,
    string? Table,
    string? Plural,
    string? Description,
    IReadOnlyList<FieldDef> Fields,
    IReadOnlyList<UniqueDef> Uniques,
    IReadOnlyList<ReferenceDef> References,
    IReadOnlyList<IndexDef> Indexes,
    IReadOnlyList<CheckDef> Checks,
    CrudDef? Crud,
    ListDef? List,
    ApiDef? Api,
    SourceLocation Location)
{
    /// <summary>SQL Server 테이블 이름 (기본값 = 엔티티 이름).</summary>
    public string TableName => Table ?? Name;

    public IEnumerable<FieldDef> KeyFields => Fields.Where(f => f.Key);

    public FieldDef? FindField(string name) => Fields.FirstOrDefault(f => f.Name == name);

    /// <summary>동시성 토큰 필드 (rowversion, 엔티티에 하나까지).</summary>
    public FieldDef? RowVersion => Fields.FirstOrDefault(f => f.IsRowVersion);

    /// <summary>
    /// 소유자 필드 (<c>owner="true"</c>, 엔티티에 하나까지) — 추가할 때 로그인 사용자 ID 를 넣고, 조회 · 수정 · 삭제는 그 사용자의 행만 다룬다.
    /// </summary>
    public FieldDef? Owner => Fields.FirstOrDefault(f => f.Owner);

    /// <summary>
    /// 만들 인덱스 전부: 적은 Index + 외래 키 열의 자동 인덱스 (<c>IX_&lt;테이블&gt;_&lt;필드…&gt;</c>).
    /// 소유자 필드도 같은 규칙으로 자동 인덱스를 만든다. 외래 키 열이 이미 키 · 유니크 · 인덱스의 앞 열이면 만들지 않는다 (SQL Server 는 외래 키에 인덱스를 만들지 않고, 삭제 검사 · 조인이 느려진다).
    /// </summary>
    public IEnumerable<IndexDef> AllIndexes => Indexes.Concat(References.Where(r => !IsCovered(r.Fields)).Select(ReferenceIndex)).Concat(OwnerIndex);

    /// <summary>소유자 필드의 자동 인덱스 (<c>IX_&lt;테이블&gt;_&lt;필드&gt;</c>) — 모든 조회가 소유자로 거른다. 키 · 유니크 · 인덱스의 앞 열이면 만들지 않는다.</summary>
    private IEnumerable<IndexDef> OwnerIndex => Owner is { } owner && !IsCovered([owner.Name])
        ? [new IndexDef($"IX_{TableName}_{owner.Name}", [new IndexColumn(owner.Name, false)], [], owner.Location)]
        : [];

    /// <summary>외래 키의 자동 인덱스 (덮는 인덱스가 있어도 이름 계산용으로 쓴다).</summary>
    public IndexDef ReferenceIndex(ReferenceDef reference)
        => new($"IX_{TableName}_{string.Join("_", reference.Fields)}", [.. reference.Fields.Select(f => new IndexColumn(f, false))], [], reference.Location);

    private bool IsCovered(IReadOnlyList<string> fields)
    {
        bool Leads(IEnumerable<string> columns)
        {
            var lead = columns.Take(fields.Count).ToList();
            return lead.Count == fields.Count && lead.ToHashSet().SetEquals(fields);
        }

        return Leads(KeyFields.Select(k => k.Name))
            || Uniques.Any(u => Leads(u.Fields))
            || Indexes.Any(i => Leads(i.Columns.Select(c => c.Field)));
    }
}

/// <summary>외래 키를 지운 쪽(부모)이 지워질 때.</summary>
public enum ReferenceAction
{
    /// <summary>참조하는 행이 있으면 삭제를 막는다 (409). 기본.</summary>
    Restrict,
    /// <summary>참조하는 행도 함께 지운다.</summary>
    Cascade,
    /// <summary>참조하는 행의 외래 키 열을 NULL 로 (열이 nullable 이어야 한다).</summary>
    SetNull,
}

/// <summary>
/// 외래 키: 이 엔티티의 <see cref="Fields"/> 가 같은 도메인 엔티티 <see cref="Entity"/> 의 키를 (키 순서대로) 가리킨다.
/// </summary>
public sealed record ReferenceDef(string Name, IReadOnlyList<string> Fields, string Entity, ReferenceAction OnDelete, SourceLocation Location);

public sealed record FieldDef(
    int Id,
    string Name,
    LogicalType Type,
    bool Key,
    bool Identity,
    bool Nullable,
    DefaultKeyword? Default,
    string? DefaultValue,
    Collation? Collation,
    ApiAccess Api,
    string? ApiName,
    string? CsName,
    string? Description,
    ExpressionDef? Computed,
    IReadOnlyDictionary<Engine, string> DbTypes,
    SourceLocation Location,
    bool Owner = false,
    bool NotBlank = false,
    int? MinLength = null)
{
    public bool IsComputed => Computed is not null;

    /// <summary>동시성 토큰 (rowversion) — 수정 · 삭제 때 If-Match 로 비교한다.</summary>
    public bool IsRowVersion => Type.Kind == TypeKind.RowVersion;
}

public sealed record UniqueDef(string Name, IReadOnlyList<string> Fields, bool Lookup, SourceLocation Location);

public sealed record IndexColumn(string Field, bool Descending);

public sealed record IndexDef(string Name, IReadOnlyList<IndexColumn> Columns, IReadOnlyList<string> Include, SourceLocation Location);

public sealed record CheckDef(string Name, ExpressionDef Expression, SourceLocation Location);

public sealed record CrudDef(IReadOnlySet<CrudOp> Ops, SourceLocation Location);

/// <param name="NullsFirst">null 값의 위치 (<c>nulls first</c> = true, <c>nulls last</c> = false). null 이면 엔진의 기본 (엔진마다 다르다).</param>
public sealed record SortColumn(string Field, bool Descending, bool? NullsFirst = null);

/// <summary>목록 거르기 연산 (<c>filter="필드:연산:연산"</c>). 연산을 적지 않으면 <see cref="Eq"/>.</summary>
[Flags]
public enum FilterOp
{
    None = 0,
    /// <summary>같은 값 — 쿼리 매개변수 <c>?listId=</c>.</summary>
    Eq = 1,
    /// <summary>여러 값 중 하나 — <c>?priority=1&amp;priority=2</c>.</summary>
    In = 2,
    /// <summary>범위 (양끝 포함) — <c>?dueDateFrom=&amp;dueDateTo=</c>.</summary>
    Range = 4,
    /// <summary>null 인지 — <c>?dueDateIsNull=true</c> (nullable 필드만).</summary>
    Null = 8,
    /// <summary>외래 키 값으로 거를 때 부모가 (로그인 사용자에게) 없으면 404 — 같은 값 거르기를 겸한다.</summary>
    Exists = 16,
}

/// <summary>목록 거르기 필드 하나와 연산.</summary>
public sealed record FilterDef(string Field, FilterOp Ops)
{
    /// <summary>같은 값으로 거르는 매개변수가 있는지 (eq · exists).</summary>
    public bool HasEquals => (Ops & (FilterOp.Eq | FilterOp.Exists)) != 0;
}

/// <param name="FilterDefs">목록을 거르는 필드와 연산 — 쿼리 매개변수 (값이 없으면 거르지 않는다).</param>
/// <param name="Options">드롭다운용 전체 목록(<c>GET {경로}/options</c>)의 표시 필드. null 이면 만들지 않는다.</param>
public sealed record ListDef(IReadOnlyList<string> Search, IReadOnlyList<SortColumn> Sort, SourceLocation Location, IReadOnlyList<FilterDef>? FilterDefs = null, string? Options = null)
{
    public IReadOnlyList<FilterDef> Filters => FilterDefs ?? [];

    public IReadOnlyList<string> FilterNames => [.. Filters.Select(f => f.Field)];
}

/// <summary>접근 규칙: public · authenticated · policy:이름</summary>
public sealed record AccessRule(string Kind, string? Policy)
{
    public static readonly AccessRule Public = new("public", null);
    public static readonly AccessRule Authenticated = new("authenticated", null);

    public override string ToString() => Policy is null ? Kind : $"{Kind}:{Policy}";
}

/// <param name="IfMatchRequired">rowversion 엔티티의 PUT · DELETE 가 If-Match 헤더를 반드시 받는지 (없으면 428). 기본은 선택.</param>
public sealed record ApiDef(ApiMode Mode, string? Route, AccessRule Read, AccessRule Write, SourceLocation Location, bool IfMatchRequired = false);

public sealed record ProcDef(
    string Ref,
    string? Name,
    string? ApiMethod,
    string? ApiPath,
    AccessRule Access,
    string? Description,
    IReadOnlyList<BindDef> Binds,
    IReadOnlyList<string> Exclude,
    ProcResultDef? Result,
    IReadOnlyList<int> Returns,
    IReadOnlyList<ProcEngineDef> Engines,
    SourceLocation Location);

public sealed record BindDef(string Param, BindSource From, SourceLocation Location);

/// <summary>
/// 결과 행 (SQL Server 는 결과 집합). entity 를 쓰면 그 엔티티의 Dto, 아니면 Column 들로 레코드를 만든다.
/// Result 가 없으면 OUTPUT 파라미터가 결과다 (OUTPUT 도 없으면 결과 없음).
/// </summary>
public sealed record ProcResultDef(string? Name, string? Entity, bool Many, IReadOnlyList<ProcColumnDef> Columns, SourceLocation Location);

/// <summary>결과 행의 열. name 은 결과 집합의 열 이름 (snake_case).</summary>
public sealed record ProcColumnDef(string Name, LogicalType Type, bool Nullable, string? Description, SourceLocation Location);

public sealed record ProcEngineDef(Engine Engine, string? Name, ProcResultShape? Result, IReadOnlyDictionary<string, string> Map, SourceLocation Location);

/// <summary>Idempotency-Key 처리 (Neo.Web RequireIdempotency).</summary>
public enum IdempotencyMode
{
    /// <summary>처리하지 않는다 (기본).</summary>
    None,

    /// <summary>키가 오면 같은 키의 재요청에 처음 응답을 돌려준다. 없으면 평소처럼.</summary>
    Optional,

    /// <summary>키가 없으면 400.</summary>
    Required,
}

/// <summary>
/// 액션: 엔티티 CRUD 로 표현되지 않는 업무 API 한 개 (구매 · 보상 수령 · 클릭 반영 …).
/// 모델은 모양(경로 · 입력 · 출력 · 인증 · 멱등 키 · 요청 제한)만 정하고, 동작은 손코드가 생성 인터페이스(I&lt;도메인&gt;Actions)를 구현한다.
/// </summary>
/// <param name="Method">GET · POST · PUT · PATCH · DELETE. GET · DELETE 의 입력은 쿼리, 나머지는 본문(JSON).</param>
/// <param name="Path">도메인 경로(api/&lt;도메인&gt;) 아래 상대 경로. 경로 매개변수는 쓰지 않는다 (입력 레코드에 둔다).</param>
/// <param name="RateLimit">Neo:Web:RateLimit:Policies 의 정책 이름 (.RequireRateLimiting).</param>
/// <param name="Returns">돌려줄 수 있는 오류 코드 (도메인 · 공통 코드) — OpenAPI 문제 응답.</param>
public sealed record ActionDef(
    string Name,
    string Method,
    string Path,
    AccessRule Access,
    string? Description,
    IdempotencyMode Idempotency,
    string? RateLimit,
    ActionShapeDef? Input,
    ActionShapeDef? Output,
    IReadOnlyList<int> Returns,
    SourceLocation Location)
{
    /// <summary>입력을 쿼리 문자열로 받는다 (GET · DELETE).</summary>
    public bool InputFromQuery => Method is "GET" or "DELETE";
}

/// <summary>액션의 입력(요청 클래스) 또는 출력(응답 레코드). Many 는 출력만 — 목록으로 돌려준다.</summary>
public sealed record ActionShapeDef(string Name, bool Many, IReadOnlyList<ActionFieldDef> Fields, SourceLocation Location);

/// <summary>입력 · 출력 필드. name 은 snake_case (C# 은 PascalCase, JSON 은 camelCase). Min · Max · MinLength · NotBlank 는 입력 검증.</summary>
public sealed record ActionFieldDef(
    string Name,
    LogicalType Type,
    bool Nullable,
    string? Description,
    bool NotBlank,
    int? MinLength,
    decimal? Min,
    decimal? Max,
    SourceLocation Location);
