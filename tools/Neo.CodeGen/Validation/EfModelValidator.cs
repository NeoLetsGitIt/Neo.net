using Neo.CodeGen.Model;

namespace Neo.CodeGen.Validation;

/// <summary>
/// <c>"data": "ef"</c> 에서 쓸 수 없는 정의 (docs/ENTITY_CODEGEN.md §11.5). 엔진별 SQL 식 · 저장 프로시저에 기대는 기능은
/// EF 모델 하나로 4개 엔진을 표현할 수 없으므로 막는다 — 필요하면 생성 구성의 손코드 훅 ConfigureCustom (엔진: NeoModelConventions.CurrentProvider) 에서 더한다.
/// </summary>
public static class EfModelValidator
{
    public static void Validate(EntityModel model, DiagnosticBag d)
    {
        foreach (var domain in model.Domains)
        {
            foreach (var proc in domain.Procs)
                d.Error(Codes.EfUnsupported, $"Proc '{proc.Ref}': data 'ef' 에서는 손으로 쓴 SP 연결을 쓸 수 없습니다.", proc.Location);

            foreach (var entity in domain.Entities)
            {
                foreach (var check in entity.Checks)
                    d.Error(Codes.EfUnsupported, $"{entity.Name} 의 Check '{check.Name}': data 'ef' 에서는 CHECK 제약을 생성하지 않습니다 (엔진별 SQL 식) — {entity.Name}EntityConfiguration 의 손코드 훅 ConfigureCustom 에서 HasCheckConstraint 로 더하세요 (§11.5).", check.Location);

                foreach (var index in entity.Indexes.Where(i => i.Include.Count > 0))
                    d.Warning(Codes.EfUnsupported, $"{entity.Name} 의 Index '{index.Name}': data 'ef' 에서는 include 열을 만들지 않습니다 (SQL Server 전용).", index.Location);

                foreach (var f in entity.Fields)
                {
                    var where = $"{entity.Name}.{f.Name}";
                    if (f.IsComputed)
                        d.Error(Codes.EfUnsupported, $"{where}: data 'ef' 에서는 계산 컬럼을 쓸 수 없습니다 (엔진별 SQL 식) — XML 에서 빼고 partial 엔티티 속성 + 손코드 훅 ConfigureCustom 의 HasComputedColumnSql 로 더하세요 (§11.5).", f.Location);
                    if (f.DbTypes.Count > 0)
                        d.Error(Codes.EfUnsupported, $"{where}: data 'ef' 에서는 DbType(엔진별 타입 지정)을 쓸 수 없습니다 — 손코드 훅 ConfigureCustom 에서 HasColumnType 으로 (§11.5).", f.Location);
                    if (f.Collation is not null)
                        d.Error(Codes.EfUnsupported, $"{where}: data 'ef' 에서는 collation 을 쓸 수 없습니다 (엔진별 정렬 규칙) — 손코드 훅 ConfigureCustom 에서 UseCollation 으로 (§11.5).", f.Location);
                    if (f.Default is DefaultKeyword.CurrentUser or DefaultKeyword.ClientHost)
                        d.Error(Codes.EfUnsupported, $"{where}: data 'ef' 에서는 기본값 {f.Default} 를 쓸 수 없습니다 (DB 접속 정보 — 저장소가 채울 수 없다). 서비스 훅에서 채우세요.", f.Location);
                }
            }
        }
    }
}
