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

    /// <summary>목록 거르기 필드 (List filter) — 쿼리 매개변수 · 저장소 인자 · SP 파라미터 (search 뒤, offset 앞).</summary>
    public static IReadOnlyList<FieldDef> FilterFields(EntityDef entity)
        => [.. (entity.List?.Filters ?? []).Select(n => entity.FindField(n)!)];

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
