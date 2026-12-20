using System.Globalization;
using System.Text.RegularExpressions;
using Neo.CodeGen.Emit;
using Neo.CodeGen.Emit.CSharp;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Validation;

/// <summary>
/// XSD 로는 잡을 수 없는 의미 검사 (이름 · id 중복, 참조, 타입 · 기본값 규칙, API 규칙, operationId 중복 …).
/// </summary>
public static partial class ModelValidator
{
    /// <summary>모든 도메인이 공통으로 쓰는 오류 코드 (0 성공, 1 예외, 2 잘못된 인자, 3 데이터 없음, 409 참조 위반, 412 버전 불일치).</summary>
    public static readonly IReadOnlyDictionary<int, ErrorKind?> CommonErrorCodes = new Dictionary<int, ErrorKind?>
    {
        [0] = null,
        [1] = ErrorKind.Failure,
        [2] = ErrorKind.Validation,
        [3] = ErrorKind.NotFound,
        [ReferenceViolationCode] = ErrorKind.Conflict,
        [VersionMismatchCode] = ErrorKind.PreconditionFailed,
    };

    public const int MaxErrorCode = 999;   // SQLSTATE 는 접두어 2 글자 + 숫자 3 자리

    /// <summary>동시성 토큰 불일치 (rowversion 필드가 있는 엔티티의 Update · Delete). HTTP 412 와 같은 수.</summary>
    public const int VersionMismatchCode = 412;

    /// <summary>참조 위반 — 소유자 필드가 있는 엔티티가 남의 부모를 가리킬 때 (외래 키 위반과 같은 응답). HTTP 409 와 같은 수.</summary>
    public const int ReferenceViolationCode = 409;

    [GeneratedRegex(@"\{([a-z][a-z0-9_]*)\}")]
    private static partial Regex FieldPlaceholder();

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9]*)\}")]
    private static partial Regex RoutePlaceholder();

    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$")]
    private static partial Regex MessageKey();

    public static void Validate(EntityModel model, DiagnosticBag d)
    {
        var enums = new Dictionary<string, EnumDef>();
        var entityNames = new Dictionary<string, EntityDef>();
        var entityIds = new Dictionary<int, EntityDef>();
        var tables = new Dictionary<string, EntityDef>(StringComparer.OrdinalIgnoreCase);
        var dbObjects = new Dictionary<string, SourceLocation>(StringComparer.OrdinalIgnoreCase);
        var operationIds = new Dictionary<string, SourceLocation>();
        var procRefs = new Dictionary<string, SourceLocation>(StringComparer.OrdinalIgnoreCase);

        // 모델 전체에서 이름이 겹치면 안 되는 것부터 모은다 (엔티티 검사에서 enum 참조를 풀어야 하므로)
        foreach (var domain in model.Domains)
        {
            foreach (var e in domain.Enums)
            {
                if (!enums.TryAdd(e.Name, e))
                    d.Error(Codes.DuplicateName, $"enum '{e.Name}' 이 이미 정의되어 있습니다 ({enums[e.Name].Location}).", e.Location);
            }
        }

        foreach (var domain in model.Domains)
        {
            ValidateErrors(domain, d);
            foreach (var e in domain.Enums) ValidateEnum(e, d);

            foreach (var entity in domain.Entities)
            {
                if (!entityNames.TryAdd(entity.Name, entity))
                    d.Error(Codes.DuplicateName, $"엔티티 '{entity.Name}' 이 이미 있습니다 ({entityNames[entity.Name].Location}).", entity.Location);
                if (!entityIds.TryAdd(entity.Id, entity))
                    d.Error(Codes.DuplicateId, $"엔티티 id {entity.Id} 를 '{entityIds[entity.Id].Name}' 이 이미 씁니다.", entity.Location);

                var qualifiedTable = $"{domain.Schema}.{entity.TableName}";
                if (!tables.TryAdd(qualifiedTable, entity) && !ReferenceEquals(tables[qualifiedTable], entity))
                    d.Error(Codes.DuplicateName, $"테이블 '{qualifiedTable}' 을 '{tables[qualifiedTable].Name}' 이 이미 씁니다.", entity.Location);

                ValidateEntity(domain, entity, enums, d);

                // 이 엔티티가 만드는 DB 객체 이름 (제약 이름은 스키마 안에서 유일해야 한다)
                AddDbObject($"{domain.Schema}.PK_{entity.TableName}", entity.Location);
                foreach (var u in entity.Uniques) AddDbObject($"{domain.Schema}.{u.Name}", u.Location);
                foreach (var c in entity.Checks) AddDbObject($"{domain.Schema}.{c.Name}", c.Location);
                foreach (var r in entity.References) AddDbObject($"{domain.Schema}.{r.Name}", r.Location);
                foreach (var i in entity.AllIndexes) AddDbObject($"{domain.Schema}.{entity.TableName}.{i.Name}", i.Location);   // 외래 키 자동 인덱스 포함
                foreach (var op in entity.Crud?.Ops ?? new HashSet<CrudOp>())
                    AddDbObject($"{domain.Schema}.{Naming.CrudProcedure(domain, entity, op)}", entity.Crud!.Location);
                foreach (var u in entity.Uniques.Where(u => u.Lookup))
                    AddDbObject($"{domain.Schema}.{Naming.LookupProcedure(domain, entity, u)}", u.Location);

                foreach (var op in Naming.OperationIds(entity)) AddOperation(op, entity.Api!.Location);
            }

            foreach (var entity in domain.Entities)
                ValidateReferences(model, domain, entity, d);
            ValidateCascadePaths(domain, d);

            foreach (var proc in domain.Procs)
            {
                if (!procRefs.TryAdd(proc.Ref, proc.Location))
                    d.Error(Codes.DuplicateName, $"프로시저 '{proc.Ref}' 연결이 이미 있습니다 ({procRefs[proc.Ref]}).", proc.Location);
                if (dbObjects.ContainsKey($"{domain.Schema}.{proc.Ref}"))
                    d.Error(Codes.DuplicateDbObject, $"'{proc.Ref}' 는 생성되는 CRUD 프로시저 이름과 겹칩니다.", proc.Location);

                ValidateProc(domain, proc, entityNames, d);
                if (proc.ApiMethod is not null && proc.Name is not null) AddOperation(proc.Name, proc.Location);
            }

            ValidateActions(domain, enums, d);
            foreach (var action in domain.Actions) AddOperation(action.Name, action.Location);
        }

        void AddDbObject(string name, SourceLocation location)
        {
            if (!dbObjects.TryAdd(name, location))
                d.Error(Codes.DuplicateDbObject, $"DB 객체 이름 '{name}' 이 겹칩니다 ({dbObjects[name]}).", location);
        }

        void AddOperation(string id, SourceLocation location)
        {
            if (!operationIds.TryAdd(id, location))
                d.Error(Codes.DuplicateOperationId, $"operationId '{id}' 가 겹칩니다 ({operationIds[id]}). orval 훅 이름이 충돌합니다.", location);
        }
    }

    private static void ValidateErrors(DomainDef domain, DiagnosticBag d)
    {
        var codes = new Dictionary<int, ErrorDef>();
        foreach (var e in domain.Errors)
        {
            if (CommonErrorCodes.ContainsKey(e.Code))
                d.Error(Codes.ErrorCodeRule, $"오류 코드 {e.Code} 는 공통 코드(0 ~ 3, 409, 412)라 다시 정의할 수 없습니다.", e.Location);
            else if (e.Code < 0 || e.Code > MaxErrorCode)
                d.Error(Codes.ErrorCodeRule, $"오류 코드는 4 ~ {MaxErrorCode} 여야 합니다: {e.Code}", e.Location);

            if (!codes.TryAdd(e.Code, e))
                d.Error(Codes.ErrorCodeRule, $"오류 코드 {e.Code} 가 이미 정의되어 있습니다 ({codes[e.Code].Location}).", e.Location);

            if (!MessageKey().IsMatch(e.Key))
                d.Error(Codes.ErrorCodeRule, $"메시지 키는 '도메인.이름' 꼴의 소문자여야 합니다 (예: config.ambiguous_channel): '{e.Key}'", e.Location);
        }
    }

    private static void ValidateEnum(EnumDef e, DiagnosticBag d)
    {
        if (e.BaseType.IntegerRange is not { } range)
        {
            d.Error(Codes.EnumRule, $"enum '{e.Name}' 의 기반 타입은 정수형(uint8 · int16 · int32 · int64)이어야 합니다: {e.BaseType}", e.Location);
            return;
        }

        var names = new HashSet<string>();
        var values = new Dictionary<long, string>();
        foreach (var v in e.Values)
        {
            if (!names.Add(v.Name))
                d.Error(Codes.DuplicateName, $"enum '{e.Name}' 에 값 이름 '{v.Name}' 이 두 번 있습니다.", v.Location);
            if (!values.TryAdd(v.Value, v.Name))
                d.Error(Codes.EnumRule, $"enum '{e.Name}' 의 값 {v.Value} 를 '{values[v.Value]}' 이 이미 씁니다.", v.Location);
            if (v.Value < range.Min || v.Value > range.Max)
                d.Error(Codes.EnumRule, $"enum '{e.Name}' 의 값 {v.Value} 가 {e.BaseType} 범위({range.Min} ~ {range.Max})를 벗어납니다.", v.Location);
            if (e.Flags && v.Value != 0 && (v.Value & (v.Value - 1)) != 0)
                d.Warning(Codes.EnumRule, $"flags enum '{e.Name}' 의 값 {v.Name}={v.Value} 가 2 의 거듭제곱이 아닙니다 (조합 값이라면 무시).", v.Location);
        }
    }

    private static void ValidateEntity(DomainDef domain, EntityDef entity, Dictionary<string, EnumDef> enums, DiagnosticBag d)
    {
        var fieldNames = new HashSet<string>();
        var fieldIds = new Dictionary<int, FieldDef>();
        var csNames = new Dictionary<string, FieldDef>();
        var apiNames = new Dictionary<string, FieldDef>();

        foreach (var f in entity.Fields)
        {
            if (!fieldNames.Add(f.Name))
                d.Error(Codes.DuplicateName, $"'{entity.Name}' 에 필드 '{f.Name}' 이 두 번 있습니다.", f.Location);
            if (!fieldIds.TryAdd(f.Id, f))
                d.Error(Codes.DuplicateId, $"'{entity.Name}' 의 필드 id {f.Id} 를 '{fieldIds[f.Id].Name}' 이 이미 씁니다.", f.Location);

            var cs = Naming.CsName(f);
            if (!csNames.TryAdd(cs, f))
                d.Error(Codes.DuplicateName, $"'{entity.Name}' 의 C# 속성 이름 '{cs}' 이 '{csNames[cs].Name}' 과 겹칩니다.", f.Location);
            if (f.Api != ApiAccess.None)
            {
                var api = Naming.ApiName(f);
                if (!apiNames.TryAdd(api, f))
                    d.Error(Codes.DuplicateName, $"'{entity.Name}' 의 API 이름 '{api}' 이 '{apiNames[api].Name}' 과 겹칩니다.", f.Location);
            }

            ValidateField(entity, f, enums, d);
        }

        foreach (var extra in entity.Fields.Where(f => f.IsRowVersion).Skip(1))
            d.Error(Codes.RowVersionRule, $"'{entity.Name}' 에 rowversion 필드는 하나만 둘 수 있습니다 ('{extra.Name}').", extra.Location);
        foreach (var extra in entity.Fields.Where(f => f.Owner).Skip(1))
            d.Error(Codes.OwnerRule, $"'{entity.Name}' 에 소유자 필드는 하나만 둘 수 있습니다 ('{extra.Name}').", extra.Location);
        if (entity.Owner is not null && entity.Api is { Mode: not ApiMode.None } ownedApi && (ownedApi.Read == AccessRule.Public || ownedApi.Write == AccessRule.Public))
            d.Error(Codes.OwnerRule, $"'{entity.Name}' 에 소유자 필드가 있으면 API 에 로그인이 필요합니다 (read · write 에 public 을 쓸 수 없습니다).", ownedApi.Location);
        if (entity.Owner is { } ownerField)
        {
            foreach (var u in entity.Uniques.Where(u => u.Lookup && u.Fields.Contains(ownerField.Name)))
                d.Error(Codes.OwnerRule, $"Unique '{u.Name}': lookup 조회에 소유자 필드 '{ownerField.Name}' 를 넣을 수 없습니다 (조회는 이미 로그인 사용자의 행만 본다) — lookup 을 빼거나 소유자 필드 없는 유니크로 조회하세요.", u.Location);
        }
        else
        {
            // 부모만 사용자별이면 자식 목록 · 조회는 모두에게 보이고, 남의 부모에 자식을 붙일 수 있다
            foreach (var r in entity.References.Where(r => domain.Entities.FirstOrDefault(x => x.Name == r.Entity)?.Owner is not null))
                d.Warning(Codes.OwnerRule, $"'{entity.Name}' 이(가) 소유자 필드가 있는 '{r.Entity}' 를 가리키지만 자신에게는 소유자 필드가 없습니다 — 자식도 owner 필드를 두어야 사용자별로 걸러집니다.", r.Location);
        }

        // 키 · identity
        var keys = entity.KeyFields.ToList();
        if (keys.Count == 0)
            d.Error(Codes.KeyRule, $"'{entity.Name}' 에 key 필드가 없습니다.", entity.Location);
        var identities = entity.Fields.Where(f => f.Identity).ToList();
        if (identities.Count > 1)
            d.Error(Codes.IdentityRule, $"'{entity.Name}' 에 identity 필드가 둘 이상입니다: {string.Join(", ", identities.Select(f => f.Name))}", identities[1].Location);

        // 유니크 · 인덱스 · CHECK
        foreach (var u in entity.Uniques)
        {
            CheckFieldRefs(entity, u.Fields, $"Unique '{u.Name}'", u.Location, d);
            if (u.Fields.Distinct().Count() != u.Fields.Count)
                d.Error(Codes.DuplicateName, $"Unique '{u.Name}' 에 같은 필드가 두 번 있습니다.", u.Location);
            if (u.Fields.Select(entity.FindField).Any(f => f?.IsComputed == true))
                d.Warning(Codes.ComputedRule, $"Unique '{u.Name}' 에 계산 컬럼이 있습니다 (엔진에 따라 저장 계산 컬럼이어야 합니다).", u.Location);
        }

        foreach (var i in entity.Indexes)
        {
            var columns = i.Columns.Select(c => c.Field).ToList();
            CheckFieldRefs(entity, columns, $"Index '{i.Name}'", i.Location, d);
            CheckFieldRefs(entity, i.Include, $"Index '{i.Name}' include", i.Location, d);
            foreach (var dup in i.Include.Intersect(columns))
                d.Error(Codes.UnknownField, $"Index '{i.Name}' 의 include 필드 '{dup}' 가 키 컬럼에도 있습니다.", i.Location);
        }

        foreach (var c in entity.Checks)
        {
            if (c.Expression.Generic is null && c.Expression.PerEngine.Count == 0)
                d.Error(Codes.ComputedRule, $"Check '{c.Name}' 에 식이 없습니다.", c.Location);
            CheckPlaceholders(entity, c.Expression, $"Check '{c.Name}'", c.Location, d);
        }

        // CRUD · 목록
        var ops = entity.Crud?.Ops ?? new HashSet<CrudOp>();
        if (ops.Contains(CrudOp.Update) && !entity.Fields.Any(f => !f.Key && f.Api.HasFlag(ApiAccess.Write)))
            d.Warning(Codes.ApiRule, $"'{entity.Name}' 에 Update 가 있지만 쓸 수 있는(api=write) 필드가 없습니다.", entity.Crud!.Location);
        if ((ops.Contains(CrudOp.Get) || ops.Contains(CrudOp.Update) || ops.Contains(CrudOp.Delete)) && keys.Any(k => !IsRoutableKey(k)))
            d.Error(Codes.KeyRule, $"'{entity.Name}' 의 Get / Update / Delete 키 타입은 int16 · int32 · int64 · guid · string 이어야 합니다 ({string.Join(", ", keys.Where(k => !IsRoutableKey(k)).Select(k => $"{k.Name} {k.Type}"))}).", entity.Crud!.Location);

        if (entity.List is { } list)
        {
            if (!ops.Contains(CrudOp.List))
                d.Error(Codes.ListRule, $"'{entity.Name}' 에 <List> 가 있지만 Crud ops 에 List 가 없습니다.", list.Location);
            CheckFieldRefs(entity, list.Search, "List search", list.Location, d);
            CheckFieldRefs(entity, list.Sort.Select(s => s.Field).ToList(), "List sort", list.Location, d);
            foreach (var name in list.Search)
            {
                if (entity.FindField(name) is { } f && !f.Type.IsText)
                    d.Error(Codes.ListRule, $"List search 필드 '{name}' 는 문자열 타입이어야 합니다 ({f.Type}).", list.Location);
            }
            foreach (var s in list.Sort.Where(s => s.NullsFirst is not null))
            {
                if (entity.FindField(s.Field) is { Nullable: false })
                    d.Warning(Codes.ListRule, $"List sort '{s.Field}' 는 null 을 허용하지 않으므로 nulls {(s.NullsFirst == true ? "first" : "last")} 는 뜻이 없습니다.", list.Location);
            }
            ValidateFilters(domain, entity, list, d);

            if (list.Options is { } optionsName)
            {
                if (entity.FindField(optionsName) is not { } label)
                    d.Error(Codes.UnknownField, $"List options 필드 '{optionsName}' 가 '{entity.Name}' 에 없습니다.", list.Location);
                else if (!label.Api.HasFlag(ApiAccess.Read))
                    d.Error(Codes.ListRule, $"List options 필드 '{optionsName}' 는 api 에 read 가 있어야 합니다 (응답에 나간다).", list.Location);
                if (keys.Count != 1)
                    d.Error(Codes.ListRule, $"List options 는 단일 컬럼 key 엔티티만 쓸 수 있습니다 (드롭다운 값, 지금 {keys.Count}개).", list.Location);
            }
        }

        if (ops.Contains(CrudOp.List) && entity.Plural is null)
            d.Error(Codes.ApiRule, $"'{entity.Name}' 에 List 가 있으면 plural 이 필요합니다 (SP · operationId 이름에 쓴다).", entity.Location);

        // API
        if (entity.Api is { Mode: not ApiMode.None } apiDef)
        {
            if (entity.Crud is null || ops.Count == 0)
                d.Error(Codes.ApiRule, $"'{entity.Name}' 의 Api 에는 <Procedures><Crud> 가 필요합니다.", apiDef.Location);
            if (apiDef.Route is null)
                d.Error(Codes.ApiRule, $"'{entity.Name}' 의 Api 에 route 가 필요합니다.", apiDef.Location);
            foreach (var k in keys.Where(k => !IsRoutableKey(k)))
                d.Error(Codes.KeyRule, $"API 경로 키 '{k.Name}' 의 타입 {k.Type} 은 라우트에 쓸 수 없습니다 (int16 · int32 · int64 · guid · string).", apiDef.Location);
            if (apiDef.Mode == ApiMode.Crud && !ops.Overlaps([CrudOp.Insert, CrudOp.Update, CrudOp.Delete]))
                d.Warning(Codes.ApiRule, $"'{entity.Name}' 의 Api mode=crud 인데 Insert / Update / Delete 가 없습니다 (readonly 를 쓰세요).", apiDef.Location);
            if (apiDef.IfMatchRequired && entity.RowVersion is null)
                d.Error(Codes.ApiRule, $"'{entity.Name}' 의 Api ifMatch=\"required\" 는 rowversion 필드가 있어야 합니다.", apiDef.Location);
            if (apiDef.IfMatchRequired && !ops.Overlaps([CrudOp.Update, CrudOp.Delete]))
                d.Warning(Codes.ApiRule, $"'{entity.Name}' 의 Api ifMatch=\"required\" 인데 Update / Delete 가 없습니다.", apiDef.Location);
        }
    }

    /// <summary>경로 · 키 매개변수로 쓸 수 있는 키 타입.</summary>
    private static bool IsRoutableKey(FieldDef k)
        => k.Type.Kind is TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64 or TypeKind.Guid or TypeKind.String;

    /// <summary>List filter: 필드 · 연산 (eq · in · range · null · exists) 규칙과 생성되는 매개변수 이름.</summary>
    private static void ValidateFilters(DomainDef domain, EntityDef entity, ListDef list, DiagnosticBag d)
    {
        var names = list.Filters.Select(f => f.Field).ToList();
        CheckFieldRefs(entity, names, "List filter", list.Location, d);
        if (names.Distinct().Count() != names.Count)
            d.Error(Codes.ListRule, "List filter 에 같은 필드가 두 번 있습니다.", list.Location);

        var generated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var filter in list.Filters)
        {
            if (entity.FindField(filter.Field) is not { } f) continue;
            var name = filter.Field;
            var kind = f.Type.Kind;
            var filterable = kind is TypeKind.Bool or TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64
                or TypeKind.Enum or TypeKind.Guid or TypeKind.Date or TypeKind.String or TypeKind.SysName
                or TypeKind.DateTime or TypeKind.DateTimeOffset or TypeKind.Decimal;
            if (!filterable || f.Type.Length == LogicalType.Max || f.IsComputed)
                d.Error(Codes.ListRule, $"List filter 필드 '{name}' 는 정수 · bool · enum · guid · 날짜 · 시각 · decimal · 길이가 정해진 문자열이어야 합니다 (계산 컬럼 불가, 지금 {f.Type}).", list.Location);
            if (f.Owner)
                d.Error(Codes.ListRule, $"List filter 에 소유자 필드 '{name}' 를 넣을 수 없습니다 (목록은 이미 지금 범위의 행만 본다).", list.Location);

            var ops = filter.Ops;
            if (ops.HasFlag(FilterOp.Eq) && kind is TypeKind.DateTime or TypeKind.DateTimeOffset or TypeKind.Decimal)
                d.Error(Codes.ListRule, $"List filter '{name}': 시각 · decimal 은 같은 값(eq) 대신 range 로 거르세요.", list.Location);
            if (ops.HasFlag(FilterOp.In))
            {
                if (kind is not (TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64 or TypeKind.Enum or TypeKind.Guid or TypeKind.String or TypeKind.SysName))
                    d.Error(Codes.ListRule, $"List filter '{name}:in' 은 정수 · enum · guid · 문자열 필드에만 쓸 수 있습니다 ({f.Type}).", list.Location);
                if (filter.HasEquals)
                    d.Error(Codes.ListRule, $"List filter '{name}': in 은 같은 값(eq · exists)과 함께 쓸 수 없습니다 (같은 쿼리 매개변수 이름) — in 하나로 한 값도 거를 수 있습니다.", list.Location);
            }
            if (ops.HasFlag(FilterOp.Range) && kind is not (TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64
                    or TypeKind.Date or TypeKind.DateTime or TypeKind.DateTimeOffset or TypeKind.Decimal))
                d.Error(Codes.ListRule, $"List filter '{name}:range' 는 정수 · 날짜 · 시각 · decimal 필드에만 쓸 수 있습니다 ({f.Type}).", list.Location);
            if (ops.HasFlag(FilterOp.Null) && !f.Nullable)
                d.Error(Codes.ListRule, $"List filter '{name}:null' 은 nullable 필드에만 쓸 수 있습니다.", list.Location);
            if (ops.HasFlag(FilterOp.Exists))
            {
                var reference = entity.References.FirstOrDefault(r => r.Fields.Count == 1 && r.Fields[0] == name);
                var parent = reference is null ? null : domain.Entities.FirstOrDefault(x => x.Name == reference.Entity);
                if (reference is null)
                    d.Error(Codes.ListRule, $"List filter '{name}:exists' 는 단일 필드 Reference 의 외래 키여야 합니다 (부모를 조회한다).", list.Location);
                else if (parent is null)
                    d.Error(Codes.ListRule, $"List filter '{name}:exists': 부모 '{reference.Entity}' 가 같은 도메인에 있어야 합니다.", list.Location);
                else if (parent.Crud?.Ops.Contains(CrudOp.Get) != true || parent.KeyFields.Count() != 1)
                    d.Error(Codes.ListRule, $"List filter '{name}:exists': 부모 '{parent.Name}' 에 Crud Get (단일 key) 이 있어야 합니다.", list.Location);
            }

            // 생성 코드의 쿼리 매개변수 · SP 파라미터와 겹치는 이름
            foreach (var p in CrudShape.FilterParams(entity).Where(p => p.Filter == filter))
            {
                var arg = CSharpEmitter.FilterArg(p).TrimStart('@');
                if (ReservedListNames.Contains(arg) || ReservedListNames.Contains(p.Name))
                    d.Error(Codes.ListRule, $"List filter '{name}' 의 매개변수 이름 '{arg}' 가 목록 매개변수와 겹칩니다 ({string.Join(", ", ReservedListNames)}).", list.Location);
                if (!generated.Add(arg))
                    d.Error(Codes.ListRule, $"List filter '{name}' 의 매개변수 이름 '{arg}' 가 다른 거르기 매개변수와 겹칩니다.", list.Location);
            }
        }
    }

    /// <summary>
    /// 저장 프로시저 모드(<c>"data": "ef"</c> 가 아님)에서만 있는 제한. 여러 값(in)은 쉼표로 이은 문자열 파라미터라 정수 · enum 만 받는다.
    /// </summary>
    public static void ValidateProcedureMode(EntityModel model, DiagnosticBag d)
    {
        foreach (var entity in model.Entities)
        {
            foreach (var filter in entity.List?.Filters ?? [])
            {
                if (filter.Ops.HasFlag(FilterOp.In) && entity.FindField(filter.Field) is { } f
                    && f.Type.Kind is not (TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64 or TypeKind.Enum))
                    d.Error(Codes.ListRule, $"List filter '{filter.Field}:in': 저장 프로시저 모드는 정수 · enum 필드만 여러 값으로 거를 수 있습니다 ({f.Type}) — data 'ef' 는 guid · 문자열도 됩니다.", entity.List!.Location);
            }
        }
    }

    /// <summary>목록 API · 저장소 · SP 가 이미 쓰는 매개변수 이름 — filter 필드가 쓸 수 없다.</summary>
    private static readonly string[] ReservedListNames =
        ["q", "search", "page", "size", "offset", "fetch", "total_count", "totalCount", "service", "http", "ct", "transaction", "cancellationToken"];

    private static void ValidateField(EntityDef entity, FieldDef f, Dictionary<string, EnumDef> enums, DiagnosticBag d)
    {
        var where = $"'{entity.Name}.{f.Name}'";

        if (f.Type.Kind == TypeKind.Enum && f.Type.EnumName is { } enumName && !enums.ContainsKey(enumName))
            d.Error(Codes.UnknownEnum, $"{where} 의 enum '{enumName}' 이 정의되어 있지 않습니다.", f.Location);

        if (f.Key && f.Nullable)
            d.Error(Codes.KeyRule, $"{where} key 필드는 nullable 일 수 없습니다.", f.Location);
        if (f.Key && f.Type.Length == LogicalType.Max)
            d.Error(Codes.KeyRule, $"{where} key 필드에 (max) 타입은 쓸 수 없습니다.", f.Location);

        if (f.Identity)
        {
            if (!f.Type.IsInteger)
                d.Error(Codes.IdentityRule, $"{where} identity 는 정수형이어야 합니다 ({f.Type}).", f.Location);
            if (f.Nullable)
                d.Error(Codes.IdentityRule, $"{where} identity 는 nullable 일 수 없습니다.", f.Location);
            if (f.Default is not null || f.DefaultValue is not null)
                d.Error(Codes.IdentityRule, $"{where} identity 에는 기본값을 줄 수 없습니다.", f.Location);
            if (f.Api.HasFlag(ApiAccess.Write))
                d.Error(Codes.ApiRule, $"{where} identity 는 api=write 일 수 없습니다 (DB 가 값을 정한다).", f.Location);
        }

        if (f.Computed is { } computed)
        {
            if (f.Key || f.Identity)
                d.Error(Codes.ComputedRule, $"{where} 계산 컬럼은 key / identity 일 수 없습니다.", f.Location);
            if (f.Default is not null || f.DefaultValue is not null)
                d.Error(Codes.ComputedRule, $"{where} 계산 컬럼에는 기본값을 줄 수 없습니다.", f.Location);
            if (f.Api.HasFlag(ApiAccess.Write))
                d.Error(Codes.ApiRule, $"{where} 계산 컬럼은 api=write 일 수 없습니다.", f.Location);
            if (f.Collation is not null)
                d.Error(Codes.CollationRule, $"{where} 계산 컬럼에는 collation 을 줄 수 없습니다.", f.Location);
            CheckPlaceholders(entity, computed, where, f.Location, d);
            if (computed.AllTexts().Any(t => FieldPlaceholder().Matches(t).Any(m => m.Groups[1].Value == f.Name)))
                d.Error(Codes.ComputedRule, $"{where} 계산 컬럼이 자기 자신을 참조합니다.", f.Location);
        }

        if (f.IsRowVersion)
        {
            // DB 가 값을 정하고 Update 마다 바뀐다 — 다른 속성과 섞지 않는다
            if (f.Key || f.Identity || f.Nullable || f.IsComputed)
                d.Error(Codes.RowVersionRule, $"{where} rowversion 은 key · identity · nullable · 계산 컬럼일 수 없습니다.", f.Location);
            if (f.Default is not null || f.DefaultValue is not null)
                d.Error(Codes.RowVersionRule, $"{where} rowversion 에는 기본값을 줄 수 없습니다.", f.Location);
            if (f.DbTypes.Count > 0)
                d.Error(Codes.RowVersionRule, $"{where} rowversion 의 DB 타입은 바꿀 수 없습니다 (SQL Server ROWVERSION · 그 밖 BIGINT).", f.Location);
            if (f.Api.HasFlag(ApiAccess.Write))
                d.Error(Codes.ApiRule, $"{where} rowversion 은 api=write 일 수 없습니다 (요청에서는 If-Match 헤더로 받는다).", f.Location);
        }

        if (f.NotBlank || f.MinLength is not null)
        {
            if (f.Type.Kind is not (TypeKind.String or TypeKind.SysName))
                d.Error(Codes.ApiRule, $"{where} notBlank · minLength 는 문자열 타입에만 쓸 수 있습니다 ({f.Type}).", f.Location);
            if (f.NotBlank && f.Nullable)
                d.Error(Codes.ApiRule, $"{where} notBlank 는 nullable 이 아닌 필드에만 쓸 수 있습니다 (null 이면 값이 없는 것 — 비어 있지 않아야 하면 nullable 을 빼세요).", f.Location);
            var max = f.Type.Kind == TypeKind.SysName ? LogicalType.SysNameLength : f.Type.Length;
            if (f.MinLength is { } min && max is > 0 && max != LogicalType.Max && min > max)
                d.Error(Codes.ApiRule, $"{where} minLength {min} 가 최대 길이 {max} 보다 깁니다.", f.Location);
            if (!f.Api.HasFlag(ApiAccess.Write))
                d.Warning(Codes.ApiRule, $"{where} notBlank · minLength 는 요청 검증이라 api=write 필드에서만 쓰입니다.", f.Location);
        }

        if (f.Owner)
        {
            // 값은 저장소가 로그인 사용자 ID(ICurrentUser.UserId, 문자열)로 정한다 — 다른 출처와 섞지 않는다
            if (f.Type.Kind is not (TypeKind.String or TypeKind.SysName))
                d.Error(Codes.OwnerRule, $"{where} 소유자 필드는 문자열 타입이어야 합니다 (로그인 사용자 ID, 지금 {f.Type}).", f.Location);
            else if (f.Type.Length == LogicalType.Max)
                d.Error(Codes.OwnerRule, $"{where} 소유자 필드에 (max) 타입은 쓸 수 없습니다 (인덱스를 만든다) — string(450) 처럼 길이를 정하세요.", f.Location);
            if (f.Key || f.Identity || f.Nullable || f.IsComputed || f.IsRowVersion)
                d.Error(Codes.OwnerRule, $"{where} 소유자 필드는 key · identity · nullable · 계산 컬럼 · rowversion 일 수 없습니다.", f.Location);
            if (f.Default is not null || f.DefaultValue is not null)
                d.Error(Codes.OwnerRule, $"{where} 소유자 필드에는 기본값을 줄 수 없습니다 (로그인 사용자 ID 가 들어간다).", f.Location);
            if (f.Api.HasFlag(ApiAccess.Write))
                d.Error(Codes.ApiRule, $"{where} 소유자 필드는 api=write 일 수 없습니다 (요청이 아니라 로그인 사용자가 정한다).", f.Location);
        }

        if (f.Default is not null && f.DefaultValue is not null)
            d.Error(Codes.DefaultRule, $"{where} default 와 defaultValue 를 함께 쓸 수 없습니다.", f.Location);

        if (f.Default is { } keyword)
        {
            var ok = keyword switch
            {
                DefaultKeyword.UtcNow => f.Type.Kind is TypeKind.DateTime or TypeKind.DateTimeOffset or TypeKind.Date,
                DefaultKeyword.CurrentUser or DefaultKeyword.ClientHost => f.Type.Kind is TypeKind.String or TypeKind.SysName,
                DefaultKeyword.NewId => f.Type.Kind == TypeKind.Guid,
                _ => false,
            };
            if (!ok)
                d.Error(Codes.DefaultRule, $"{where} 기본값 '{keyword}' 는 {f.Type} 타입에 쓸 수 없습니다.", f.Location);
        }

        if (f.DefaultValue is { } literal && DefaultValueError(f, literal, enums) is { } error)
            d.Error(Codes.DefaultRule, $"{where} defaultValue '{literal}': {error}", f.Location);

        if (f.Collation is not null && f.Type.Kind is not (TypeKind.String or TypeKind.SysName))
            d.Error(Codes.CollationRule, $"{where} collation 은 문자열 타입에만 쓸 수 있습니다 ({f.Type}).", f.Location);
    }

    /// <summary>고정 기본값이 타입에 맞는지. 맞으면 null.</summary>
    private static string? DefaultValueError(FieldDef f, string literal, Dictionary<string, EnumDef> enums)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (f.Type.Kind)
        {
            case TypeKind.Bool:
                return literal is "true" or "false" ? null : "bool 은 true / false 여야 합니다.";
            case TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64:
                var range = f.Type.IntegerRange!.Value;
                return long.TryParse(literal, NumberStyles.AllowLeadingSign, inv, out var n) && n >= range.Min && n <= range.Max
                    ? null : $"{f.Type} 범위의 정수여야 합니다.";
            case TypeKind.Float32 or TypeKind.Float64 or TypeKind.Decimal:
                return decimal.TryParse(literal, NumberStyles.Float, inv, out _) ? null : "숫자여야 합니다.";
            case TypeKind.Guid:
                return Guid.TryParse(literal, out _) ? null : "GUID 형식이어야 합니다.";
            case TypeKind.Date or TypeKind.DateTime or TypeKind.DateTimeOffset:
                return DateTimeOffset.TryParse(literal, inv, DateTimeStyles.None, out _) ? null : "날짜 · 시각 형식(ISO 8601)이어야 합니다.";
            case TypeKind.String or TypeKind.SysName:
                return f.Type.Length is > 0 and var len && literal.Length > len ? $"길이가 {len} 을 넘습니다." : null;
            case TypeKind.Enum when f.Type.EnumName is { } name && enums.TryGetValue(name, out var e):
                return e.Values.Any(v => v.Name == literal || v.Value.ToString(inv) == literal) ? null : $"enum '{name}' 의 값 이름이나 숫자여야 합니다.";
            default:
                return null;
        }
    }

    private static void ValidateProc(DomainDef domain, ProcDef proc, Dictionary<string, EntityDef> entities, DiagnosticBag d)
    {
        var where = $"Proc '{proc.Ref}'";

        if (proc.ApiMethod is not null && proc.Name is null)
            d.Error(Codes.ProcRule, $"{where} 에 api 가 있으면 name(operationId) 이 필요합니다.", proc.Location);
        if (proc.ApiMethod is null && proc.Binds.Count > 0)
            d.Warning(Codes.ProcRule, $"{where} 에 api 가 없는데 Bind 가 있습니다 (엔드포인트를 만들지 않으면 쓰이지 않음).", proc.Location);

        var binds = new HashSet<string>();
        foreach (var b in proc.Binds)
        {
            if (!binds.Add(b.Param))
                d.Error(Codes.DuplicateName, $"{where} 에 파라미터 '{b.Param}' Bind 가 두 번 있습니다.", b.Location);
        }
        // body Bind 가 여럿이면 요청 본문 하나(SetConfigValueRequest 등)의 속성들로 묶는다

        // 경로의 {자리표시자} ↔ route Bind
        if (proc.ApiPath is { } path)
        {
            var placeholders = RoutePlaceholder().Matches(path).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var b in proc.Binds.Where(b => b.From == BindSource.Route && !placeholders.Contains(b.Param)))
                d.Error(Codes.ProcRule, $"{where} route Bind '{b.Param}' 가 경로 '{path}' 에 없습니다 (예: {{{char.ToLowerInvariant(b.Param[0])}{b.Param[1..]}}}).", b.Location);
            foreach (var p in placeholders.Where(p => !proc.Binds.Any(b => b.From == BindSource.Route && string.Equals(b.Param, p, StringComparison.OrdinalIgnoreCase))))
                d.Error(Codes.ProcRule, $"{where} 경로 자리표시자 '{{{p}}}' 에 맞는 route Bind 가 없습니다.", proc.Location);
        }

        if (proc.Result is { } result)
        {
            if (result.Entity is not null && (result.Columns.Count > 0 || result.Name is not null))
                d.Error(Codes.ProcRule, $"{where} Result 에 entity 와 Column · name 을 함께 쓸 수 없습니다.", result.Location);
            if (result.Entity is null && result.Columns.Count == 0)
                d.Error(Codes.ProcRule, $"{where} Result 에는 entity 나 Column 이 필요합니다 (OUTPUT 결과는 Result 없이 자동).", result.Location);
            if (result.Entity is { } entity)
            {
                if (!entities.TryGetValue(entity, out var e))
                    d.Error(Codes.ProcRule, $"{where} Result entity '{entity}' 가 없습니다.", result.Location);
                else if (e.KeyFields.Count() != 1 || e.Crud is null || e.Crud.Ops.Count == 0)
                    d.Error(Codes.ProcRule, $"{where} Result entity '{entity}' 는 CRUD 를 만드는 엔티티(단일 PK)여야 합니다 (그 Dto · 매퍼를 쓴다).", result.Location);
            }
            var columns = new HashSet<string>();
            foreach (var c in result.Columns.Where(c => !columns.Add(c.Name)))
                d.Error(Codes.DuplicateName, $"{where} Result 열 '{c.Name}' 이 두 번 있습니다.", c.Location);
            foreach (var c in result.Columns.Where(c => c.Type.Kind == TypeKind.Enum && !domain.Enums.Any(x => x.Name == c.Type.EnumName)))
                d.Error(Codes.UnknownEnum, $"{where} Result 열 '{c.Name}' 의 enum '{c.Type.EnumName}' 이 없습니다.", c.Location);
        }

        var domainCodes = domain.Errors.Select(e => e.Code).ToHashSet();
        foreach (var code in proc.Returns.Where(c => !CommonErrorCodes.ContainsKey(c) && !domainCodes.Contains(c)))
            d.Error(Codes.ErrorCodeRule, $"{where} Returns 의 코드 {code} 가 공통 코드(0 ~ 3, 409, 412)도, 도메인 '{domain.Name}' 의 Error 도 아닙니다.", proc.Location);

        var engines = new HashSet<Engine>();
        foreach (var x in proc.Engines.Where(x => !engines.Add(x.Engine)))
            d.Error(Codes.DuplicateName, $"{where} 에 Engine '{x.Engine}' 이 두 번 있습니다.", x.Location);
    }

    /// <summary>외래 키 (docs/ENTITY_CODEGEN.md §3.3): 같은 도메인 엔티티의 키를 같은 타입 · 같은 개수로 가리킨다.</summary>
    /// <summary>액션 (§3.6): 이름 · 경로 · 입력 · 출력 형식 · 검증 속성 · 멱등 키 · 오류 코드.</summary>
    private static void ValidateActions(DomainDef domain, Dictionary<string, EnumDef> enums, DiagnosticBag d)
    {
        // 생성 형식 이름: 엔티티 Dto · 요청 · options 와 겹치면 같은 Contracts 에 두 파일이 생긴다
        var typeNames = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        foreach (var e in domain.Entities)
        {
            typeNames.TryAdd($"{e.Name}Dto", e.Location);
            typeNames.TryAdd($"Save{e.Name}Request", e.Location);
            typeNames.TryAdd($"{e.Name}Option", e.Location);
        }
        foreach (var e in domain.Enums) typeNames.TryAdd(e.Name, e.Location);

        var names = new Dictionary<string, SourceLocation>(StringComparer.Ordinal);
        var routes = new Dictionary<string, SourceLocation>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in domain.Actions)
        {
            var where = $"액션 '{a.Name}'";
            if (!names.TryAdd(a.Name, a.Location))
                d.Error(Codes.DuplicateName, $"{where} 이 이미 있습니다 ({names[a.Name]}).", a.Location);
            if (!routes.TryAdd($"{a.Method} {a.Path}", a.Location))
                d.Error(Codes.ActionRule, $"{where}: '{a.Method} {a.Path}' 를 다른 액션이 이미 씁니다 ({routes[$"{a.Method} {a.Path}"]}).", a.Location);
            if (a.Idempotency != IdempotencyMode.None && a.Method == "GET")
                d.Error(Codes.ActionRule, $"{where}: GET 에는 idempotency 를 쓸 수 없습니다 (읽기는 원래 여러 번 보내도 된다).", a.Location);
            if (a.Output is { Many: true } && a.Output.Fields.Count == 0)
                d.Error(Codes.ActionRule, $"{where}: Output 에 Field 가 필요합니다.", a.Output.Location);
            if (a.Input is { Many: true })
                d.Error(Codes.ActionRule, $"{where}: Input 에는 many 를 쓸 수 없습니다 (목록이 필요하면 출력에).", a.Input.Location);

            foreach (var code in a.Returns)
            {
                if (!CommonErrorCodes.ContainsKey(code) && domain.Errors.All(x => x.Code != code))
                    d.Error(Codes.ErrorCodeRule, $"{where} Returns 의 오류 코드 {code} 가 도메인에 없습니다.", a.Location);
            }

            foreach (var shape in new[] { a.Input, a.Output }.OfType<ActionShapeDef>())
            {
                if (!typeNames.TryAdd(shape.Name, shape.Location))
                    d.Error(Codes.DuplicateName, $"{where}: 형식 이름 '{shape.Name}' 을 이미 씁니다 ({typeNames[shape.Name]}) — 입력 · 출력 형식은 액션마다 따로 이름을 준다.", shape.Location);

                var fields = new HashSet<string>(StringComparer.Ordinal);
                foreach (var f in shape.Fields)
                {
                    var fw = $"{where} {shape.Name}.{f.Name}";
                    if (!fields.Add(f.Name))
                        d.Error(Codes.DuplicateName, $"{fw}: 필드가 두 번 있습니다.", f.Location);
                    if (f.Type.Kind == TypeKind.Enum && f.Type.EnumName is { } enumName && !enums.ContainsKey(enumName))
                        d.Error(Codes.UnknownEnum, $"{fw} 의 enum '{enumName}' 이 정의되어 있지 않습니다.", f.Location);
                    if (f.Type.Kind == TypeKind.RowVersion)
                        d.Error(Codes.ActionRule, $"{fw}: rowversion 은 엔티티에만 쓴다 (int64 로).", f.Location);

                    var input = ReferenceEquals(shape, a.Input);
                    if (!input && (f.NotBlank || f.MinLength is not null || f.Min is not null || f.Max is not null))
                        d.Error(Codes.ActionRule, $"{fw}: notBlank · minLength · min · max 는 입력(Input) 검증에만 쓴다.", f.Location);
                    if ((f.NotBlank || f.MinLength is not null) && !f.Type.IsText)
                        d.Error(Codes.ActionRule, $"{fw}: notBlank · minLength 는 문자열 필드에만 쓴다.", f.Location);
                    if ((f.Min is not null || f.Max is not null) && !IsNumber(f.Type))
                        d.Error(Codes.ActionRule, $"{fw}: min · max 는 숫자 필드에만 쓴다.", f.Location);
                    if (f.Min is { } min && f.Max is { } max && min > max)
                        d.Error(Codes.ActionRule, $"{fw}: min({min}) 이 max({max}) 보다 큽니다.", f.Location);
                    if (input && a.InputFromQuery && f.Type.Kind is TypeKind.Binary or TypeKind.Json)
                        d.Error(Codes.ActionRule, $"{fw}: {a.Method} 의 입력은 쿼리 문자열이라 binary · json 을 쓸 수 없습니다.", f.Location);
                }
            }
        }

        static bool IsNumber(LogicalType t) => t.IsInteger || t.Kind is TypeKind.Float32 or TypeKind.Float64 or TypeKind.Decimal;
    }

    private static void ValidateReferences(EntityModel model, DomainDef domain, EntityDef entity, DiagnosticBag d)
    {
        foreach (var r in entity.References)
        {
            var where = $"{entity.Name} 의 Reference '{r.Name}'";
            CheckFieldRefs(entity, r.Fields, $"Reference '{r.Name}'", r.Location, d);
            if (r.Fields.Distinct().Count() != r.Fields.Count)
                d.Error(Codes.DuplicateName, $"{where} 에 같은 필드가 두 번 있습니다.", r.Location);

            var target = domain.Entities.FirstOrDefault(e => e.Name == r.Entity);
            if (target is null)
            {
                var elsewhere = model.Domains.FirstOrDefault(x => x != domain && x.Entities.Any(e => e.Name == r.Entity));
                d.Error(Codes.ReferenceRule, elsewhere is null
                    ? $"{where}: 엔티티 '{r.Entity}' 이(가) 없습니다."
                    : $"{where}: '{r.Entity}' 는 다른 도메인('{elsewhere.Name}')의 엔티티입니다 — 외래 키는 같은 도메인 안에서만 씁니다.", r.Location);
                continue;
            }

            var keys = target.KeyFields.ToList();
            if (keys.Count != r.Fields.Count)
            {
                d.Error(Codes.ReferenceRule, $"{where}: '{target.Name}' 의 키는 {keys.Count}개({string.Join(", ", keys.Select(k => k.Name))})인데 필드가 {r.Fields.Count}개입니다.", r.Location);
                continue;
            }

            for (var i = 0; i < keys.Count; i++)
            {
                if (entity.FindField(r.Fields[i]) is not { } field) continue;
                if (field.IsComputed || field.IsRowVersion)
                    d.Error(Codes.ReferenceRule, $"{where}: '{field.Name}' 은(는) 계산 컬럼 · rowversion 이라 외래 키가 될 수 없습니다.", r.Location);
                else if (field.Type != keys[i].Type)
                    d.Error(Codes.ReferenceRule, $"{where}: '{field.Name}' ({field.Type}) 과 '{target.Name}.{keys[i].Name}' ({keys[i].Type}) 의 타입이 다릅니다.", r.Location);
                if (r.OnDelete == ReferenceAction.SetNull && (!field.Nullable || field.Key))
                    d.Error(Codes.ReferenceRule, $"{where}: onDelete=\"setNull\" 이면 '{field.Name}' 이(가) nullable 이고 key 가 아니어야 합니다.", r.Location);
            }

            // SQL Server 는 자기 참조 외래 키에 CASCADE / SET NULL 을 허용하지 않는다 (순환 경로, 오류 1785)
            if (target == entity && r.OnDelete != ReferenceAction.Restrict)
                d.Error(Codes.ReferenceRule, $"{where}: 자기 참조 외래 키는 onDelete=\"restrict\" 만 쓸 수 있습니다 (SQL Server 순환 경로 제한). 하위 행은 서비스 훅에서 지우세요.", r.Location);
        }
    }

    /// <summary>
    /// SQL Server 는 한 테이블에서 다른 테이블로 가는 CASCADE · SET NULL 경로가 둘 이상이거나 순환이면 외래 키를 거부한다 (오류 1785).
    /// 다른 엔진은 허용하지만 4개 엔진이 같은 정의를 쓰므로 여기서 막는다.
    /// </summary>
    private static void ValidateCascadePaths(DomainDef domain, DiagnosticBag d)
    {
        var edges = domain.Entities
            .SelectMany(e => e.References.Where(r => r.OnDelete != ReferenceAction.Restrict && r.Entity != e.Name).Select(r => (Parent: r.Entity, Child: e.Name, Reference: r)))
            .ToList();
        if (edges.Count == 0) return;

        var reported = new HashSet<string>();
        foreach (var start in edges.Select(x => x.Parent).Distinct())
        {
            var paths = new Dictionary<string, int>();
            Walk(start, [start]);

            void Walk(string node, HashSet<string> onPath)
            {
                foreach (var edge in edges.Where(x => x.Parent == node))
                {
                    if (onPath.Contains(edge.Child))
                    {
                        if (reported.Add($"cycle:{edge.Reference.Name}"))
                            d.Error(Codes.ReferenceRule, $"Reference '{edge.Reference.Name}': CASCADE · SET NULL 외래 키가 순환합니다 ({start} → … → {edge.Child}). 하나를 onDelete=\"restrict\" 로 바꾸세요.", edge.Reference.Location);
                        continue;
                    }
                    paths[edge.Child] = paths.GetValueOrDefault(edge.Child) + 1;
                    if (paths[edge.Child] == 2 && reported.Add($"{start}>{edge.Child}"))
                        d.Error(Codes.ReferenceRule, $"Reference '{edge.Reference.Name}': '{start}' 를 지울 때 '{edge.Child}' 로 가는 CASCADE · SET NULL 경로가 둘 이상입니다 (SQL Server 오류 1785). 하나를 onDelete=\"restrict\" 로 바꾸세요.", edge.Reference.Location);
                    Walk(edge.Child, [.. onPath, edge.Child]);
                }
            }
        }
    }

    private static void CheckFieldRefs(EntityDef entity, IReadOnlyList<string> names, string what, SourceLocation location, DiagnosticBag d)
    {
        foreach (var name in names.Where(n => entity.FindField(n) is null))
            d.Error(Codes.UnknownField, $"{what} 의 필드 '{name}' 이(가) '{entity.Name}' 에 없습니다.", location);
    }

    private static void CheckPlaceholders(EntityDef entity, ExpressionDef expression, string what, SourceLocation location, DiagnosticBag d)
    {
        foreach (var name in expression.AllTexts().SelectMany(t => FieldPlaceholder().Matches(t)).Select(m => m.Groups[1].Value).Distinct())
        {
            if (entity.FindField(name) is null)
                d.Error(Codes.UnknownField, $"{what} 식의 {{{name}}} 이(가) '{entity.Name}' 의 필드가 아닙니다.", location);
        }
    }
}
