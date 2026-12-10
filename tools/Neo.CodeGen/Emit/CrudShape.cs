using Neo.CodeGen.Model;

namespace Neo.CodeGen.Emit;

/// <summary>
/// CRUD 작업별 파라미터 · 결과 모양. SQL(SP 정의)과 C#(ProcedureCall · Repository)이 같은 규칙을 쓰도록 한곳에 둔다.
/// </summary>
public static class CrudShape
{
    /// <summary>Insert 파라미터: identity · 계산 컬럼 · rowversion 제외. 기본값이 있고 API 로 쓰지 않는 필드도 빼서 DB 기본값을 쓴다.</summary>
    public static IEnumerable<FieldDef> InsertFields(EntityDef entity)
        => entity.Fields.Where(f => !f.Identity && !f.IsComputed && !f.IsRowVersion
            && (f.Api.HasFlag(ApiAccess.Write) || (f.Default is null && f.DefaultValue is null)));

    /// <summary>Update 대상: key · identity · 계산 컬럼 · rowversion · 소유자가 아니고 api=write 인 필드.</summary>
    public static IEnumerable<FieldDef> UpdateFields(EntityDef entity)
        => entity.Fields.Where(f => !f.Key && !f.Identity && !f.IsComputed && !f.IsRowVersion && !f.Owner && f.Api.HasFlag(ApiAccess.Write));

    /// <summary>응답(Dto) 필드: api 에 read 가 있는 필드.</summary>
    public static IEnumerable<FieldDef> ReadFields(EntityDef entity)
        => entity.Fields.Where(f => f.Api.HasFlag(ApiAccess.Read));

    /// <summary>요청(Save…Request) 필드: identity · 계산 컬럼 · rowversion · 소유자가 아니고 api 에 write 가 있는 필드.</summary>
    public static IEnumerable<FieldDef> WriteFields(EntityDef entity)
        => entity.Fields.Where(f => !f.Identity && !f.IsComputed && !f.IsRowVersion && !f.Owner && f.Api.HasFlag(ApiAccess.Write));

    /// <summary>목록 검색 대상 필드.</summary>
    public static IReadOnlyList<FieldDef> SearchFields(EntityDef entity)
        => [.. (entity.List?.Search ?? []).Select(n => entity.FindField(n)!)];

    /// <summary>목록 거르기 필드 (List filter).</summary>
    public static IReadOnlyList<FieldDef> FilterFields(EntityDef entity)
        => [.. (entity.List?.Filters ?? []).Select(f => entity.FindField(f.Field)!)];

    /// <summary>
    /// 목록 거르기 매개변수 — 쿼리 매개변수 · 서비스 · 저장소 인자 · SP 파라미터가 모두 이 순서다 (SP 는 search 뒤, offset 앞 — MySQL 은 위치로 부른다).
    /// 필드마다 선언 순서로: 같은 값(eq · exists) · 여러 값(in) · 범위(from, to) · null 여부.
    /// </summary>
    public static IReadOnlyList<FilterParam> FilterParams(EntityDef entity)
    {
        var result = new List<FilterParam>();
        foreach (var filter in entity.List?.Filters ?? [])
        {
            var field = entity.FindField(filter.Field)!;
            if (filter.HasEquals) result.Add(new(field, FilterParamKind.Equals, filter));
            if (filter.Ops.HasFlag(FilterOp.In)) result.Add(new(field, FilterParamKind.In, filter));
            if (filter.Ops.HasFlag(FilterOp.Range))
            {
                result.Add(new(field, FilterParamKind.From, filter));
                result.Add(new(field, FilterParamKind.To, filter));
            }
            if (filter.Ops.HasFlag(FilterOp.Null)) result.Add(new(field, FilterParamKind.IsNull, filter));
        }
        return result;
    }

    /// <summary>부모가 있는지 확인하는 거르기 (<c>필드:exists</c>) — 그 필드의 외래 키와 부모 엔티티.</summary>
    public static IReadOnlyList<(FieldDef Field, EntityDef Parent)> ExistsFilters(EntityDef entity, EntityModel model)
        => [.. (entity.List?.Filters ?? [])
            .Where(f => f.Ops.HasFlag(FilterOp.Exists))
            .Select(f => (Field: entity.FindField(f.Field)!, Reference: entity.References.First(r => r.Fields.Count == 1 && r.Fields[0] == f.Field)))
            .Select(x => (x.Field, model.Entities.First(e => e.Name == x.Reference.Entity)))];

    /// <summary>
    /// 정렬할 열: List sort 순서, 마지막에 (sort 에 없는) 키 — 페이지가 흔들리지 않게.
    /// </summary>
    public static IReadOnlyList<SortColumn> Order(EntityDef entity)
    {
        var sort = entity.List?.Sort ?? [];
        return [.. sort, .. entity.KeyFields.Where(k => sort.All(s => s.Field != k.Name)).Select(k => new SortColumn(k.Name, false))];
    }

    /// <summary>
    /// 소유자 필드가 있는 엔티티가 쓰는(written) 외래 키 중 부모에도 소유자 필드가 있는 것 — 저장소 · SP 가 같은 사용자의 부모인지 확인한다 (아니면 409).
    /// </summary>
    public static IReadOnlyList<(ReferenceDef Reference, EntityDef Parent, IReadOnlyList<FieldDef> Fields)> OwnedParents(EntityDef entity, IEnumerable<FieldDef> written, EntityModel model)
    {
        if (entity.Owner is null) return [];
        var names = written.Select(f => f.Name).ToHashSet();
        return [.. entity.References
            .Where(r => r.Fields.All(names.Contains))
            .Select(r => (Reference: r, Parent: model.Entities.First(e => e.Name == r.Entity)))
            .Where(x => x.Parent.Owner is not null)
            .Select(x => (x.Reference, x.Parent, (IReadOnlyList<FieldDef>)[.. x.Reference.Fields.Select(n => entity.FindField(n)!)]))];
    }

    /// <summary>드롭다운 목록(<c>options</c>)의 표시 필드 — 없으면 null.</summary>
    public static FieldDef? OptionsField(EntityDef entity)
        => entity.List?.Options is { } name ? entity.FindField(name) : null;

    /// <summary>드롭다운 목록이 한 번에 돌려주는 최대 건수 (Neo.Core PageRequest.MaxSize 와 같다).</summary>
    public const int MaxOptions = 500;

    /// <summary>검색어 최대 길이 = 검색 필드 중 가장 긴 길이 (<see cref="LogicalType.Max"/> 면 무제한).</summary>
    public static int SearchLength(EntityDef entity, EntityModel model)
        => SearchFields(entity)
            .Select(f => Resolve(f.Type, model).Length ?? LogicalType.SysNameLength)
            .Aggregate((a, b) => a == LogicalType.Max || b == LogicalType.Max ? LogicalType.Max : Math.Max(a, b));

    /// <summary>만들 CRUD 작업 (Update 는 갱신할 필드가 있을 때만).</summary>
    public static IEnumerable<CrudOp> Ops(EntityDef entity)
    {
        var ops = entity.Crud?.Ops ?? new HashSet<CrudOp>();
        return Enum.GetValues<CrudOp>().Where(op => ops.Contains(op) && (op != CrudOp.Update || UpdateFields(entity).Any()));
    }

    public static IEnumerable<UniqueDef> Lookups(EntityDef entity) => entity.Uniques.Where(u => u.Lookup);

    /// <summary>enum 은 기반 타입으로 바꾼다.</summary>
    public static LogicalType Resolve(LogicalType type, EntityModel model)
        => type.Kind == TypeKind.Enum ? FindEnum(type, model).BaseType : type;

    public static EnumDef FindEnum(LogicalType type, EntityModel model)
        => model.Domains.SelectMany(d => d.Enums).First(e => e.Name == type.EnumName);
}

/// <summary>목록 거르기 매개변수의 종류.</summary>
public enum FilterParamKind
{
    /// <summary>같은 값 (eq · exists).</summary>
    Equals,
    /// <summary>여러 값 중 하나 (in) — C# 배열, SP 는 쉼표로 이은 문자열.</summary>
    In,
    /// <summary>범위의 아래 끝 (포함).</summary>
    From,
    /// <summary>범위의 위 끝 (포함).</summary>
    To,
    /// <summary>null 인지 (true) · 아닌지 (false).</summary>
    IsNull,
}

/// <summary>목록 거르기 매개변수 하나. <see cref="Name"/> 은 SP 파라미터의 논리 이름 (snake_case).</summary>
public sealed record FilterParam(FieldDef Field, FilterParamKind Kind, FilterDef Filter)
{
    public string Name => Kind switch
    {
        FilterParamKind.In => Field.Name + "_in",
        FilterParamKind.From => Field.Name + "_from",
        FilterParamKind.To => Field.Name + "_to",
        FilterParamKind.IsNull => Field.Name + "_is_null",
        _ => Field.Name,
    };

    /// <summary>SP 의 in 매개변수 최대 길이 (쉼표로 이은 정수).</summary>
    public const int InLength = 4000;
}
