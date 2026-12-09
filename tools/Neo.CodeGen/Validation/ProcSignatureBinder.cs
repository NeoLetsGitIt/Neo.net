using Neo.CodeGen.Emit;
using Neo.CodeGen.Loading;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Validation;

/// <summary>
/// 손으로 쓴 SP 연결(&lt;Proc&gt;) ↔ .sql 시그니처 대조 (docs/ENTITY_CODEGEN.md §6.3).
/// XML 에는 연결 정보만 있고 파라미터 · 타입 · OUTPUT 은 .sql 에서 읽으므로, SP 를 고치면 여기서 어긋남이 드러난다.
/// </summary>
public static class ProcSignatureBinder
{
    /// <summary>Proc ref(대소문자 무시) → 시그니처. 찾지 못했거나 어긋난 Proc 은 빠진다 (오류로 보고).</summary>
    public static IReadOnlyDictionary<string, ProcSignature> Bind(EntityModel model, string? sourceDirectory, DiagnosticBag d)
    {
        var bound = new Dictionary<string, ProcSignature>(StringComparer.OrdinalIgnoreCase);
        var procs = model.Domains.SelectMany(domain => domain.Procs.Select(proc => (Domain: domain, Proc: proc))).ToList();
        if (procs.Count == 0) return bound;

        if (sourceDirectory is null)
        {
            foreach (var (_, proc) in procs)
                d.Warning(Codes.ProcSignature, $"Proc '{proc.Ref}': SQL 원본 위치(neo-codegen.json 의 sqlserverProject 또는 sqlserverSource)가 없어 시그니처를 읽지 못했습니다. C# 을 만들지 않습니다.", proc.Location);
            return bound;
        }

        var (found, parseErrors) = SqlServerProcedureReader.Read(sourceDirectory, [.. procs.Select(p => p.Proc.Ref)]);
        foreach (var (file, line, message) in parseErrors)
            d.Error(Codes.ProcSignature, $"SQL 을 파싱할 수 없습니다: {message}", new SourceLocation(file, line));

        foreach (var (domain, proc) in procs)
        {
            if (!found.TryGetValue(proc.Ref, out var signature))
            {
                d.Error(Codes.ProcSignature, $"Proc '{proc.Ref}' 의 CREATE PROCEDURE 를 {sourceDirectory} 아래 .sql 에서 찾지 못했습니다.", proc.Location);
                continue;
            }

            var before = d.Items.Count(x => x.Severity == Severity.Error);
            Check(model, domain, proc, signature, d);
            if (d.Items.Count(x => x.Severity == Severity.Error) == before)
                bound[proc.Ref] = signature;
        }
        return bound;
    }

    private static void Check(EntityModel model, DomainDef domain, ProcDef proc, ProcSignature sp, DiagnosticBag d)
    {
        var where = $"Proc '{proc.Ref}'";

        if (!string.Equals(sp.Schema, domain.Schema, StringComparison.OrdinalIgnoreCase))
            d.Error(Codes.ProcSignature, $"{where} 의 스키마 '{sp.Schema}' 가 도메인 스키마 '{domain.Schema}' 와 다릅니다 ({sp.Location}).", proc.Location);

        foreach (var p in sp.Parameters)
        {
            if (p.Type is null)
                d.Error(Codes.ProcSignature, $"{where} 파라미터 @{p.Name} 의 타입 {p.SqlType} 은 지원하지 않습니다.", p.Location);
            if (!Naming.PascalCase().IsMatch(p.Name) || Naming.ToPascal(Naming.ToSnake(p.Name)) != p.Name)
                d.Error(Codes.ProcSignature, $"{where} 파라미터 @{p.Name} 은 PascalCase 여야 합니다 (dialect 가 snake_case ↔ @PascalCase 로 잇는다).", p.Location);
        }

        // Bind ↔ 파라미터
        foreach (var b in proc.Binds)
        {
            var p = sp.Find(b.Param);
            if (p is null)
                d.Error(Codes.ProcSignature, $"{where} Bind '{b.Param}' 에 맞는 파라미터가 SP 에 없습니다 ({sp.Location}).", b.Location);
            else if (p.Name != b.Param)
                d.Error(Codes.ProcSignature, $"{where} Bind '{b.Param}' 의 대소문자가 SP 파라미터 @{p.Name} 과 다릅니다.", b.Location);
            else if (p.Output)
                d.Error(Codes.ProcSignature, $"{where} Bind '{b.Param}' 는 OUTPUT 파라미터라 요청에서 받을 수 없습니다.", b.Location);
        }

        foreach (var name in proc.Exclude)
        {
            var p = sp.Find(name);
            if (p is null || p.Name != name)
                d.Error(Codes.ProcSignature, $"{where} exclude '{name}' 에 맞는 파라미터가 SP 에 없습니다.", proc.Location);
            else if (p.Output || !p.HasDefault)
                d.Error(Codes.ProcSignature, $"{where} exclude '{name}' 는 기본값이 있는 입력 파라미터여야 합니다 (보내지 않으면 기본값이 쓰인다).", proc.Location);
            else if (proc.Binds.Any(b => b.Param == name))
                d.Error(Codes.ProcSignature, $"{where} exclude '{name}' 에 Bind 가 있습니다.", proc.Location);
        }

        if (proc.ApiMethod is not null)
        {
            var bound = proc.Binds.Select(b => b.Param).ToHashSet(StringComparer.Ordinal);
            foreach (var p in sp.Parameters.Where(p => !p.Output && !p.HasDefault && !bound.Contains(p.Name)))
                d.Error(Codes.ProcSignature, $"{where} 기본값이 없는 파라미터 @{p.Name} 에 Bind 가 없어 엔드포인트에서 부를 수 없습니다.", proc.Location);
        }

        // 결과 행 ↔ 결과를 돌려주는 SELECT
        var columns = proc.Result switch
        {
            { Entity: { } entity } when model.Entities.FirstOrDefault(e => e.Name == entity) is { } e => CrudShape.ReadFields(e).Select(f => f.Name).ToList(),
            { Columns.Count: > 0 } result => result.Columns.Select(c => c.Name).ToList(),
            _ => null,
        };
        var known = sp.ResultSets.OfType<IReadOnlyList<string>>().ToList();
        if (columns is not null)
        {
            if (known.Count == 0)
            {
                d.Warning(Codes.ProcSignature, $"{where} 결과 열을 확인할 SELECT 를 찾지 못했습니다 (동적 SQL · 이름 없는 열). 실행 때 열이 없으면 500 이 됩니다.", proc.Result!.Location);
            }
            else if (!known.Any(set => columns.All(c => set.Contains(c, StringComparer.OrdinalIgnoreCase))))
            {
                var best = known.OrderBy(set => columns.Count(c => !set.Contains(c, StringComparer.OrdinalIgnoreCase))).First();
                var missing = columns.Where(c => !best.Contains(c, StringComparer.OrdinalIgnoreCase));
                d.Error(Codes.ProcSignature, $"{where} Result 열 {string.Join(", ", missing)} 이(가) SP 의 SELECT 결과({string.Join(", ", best)})에 없습니다.", proc.Result!.Location);
            }
        }
        else if (sp.ResultSets.Count > 0)
        {
            d.Warning(Codes.ProcSignature, $"{where} SP 가 결과 행을 돌려주지만 Result 가 없어 읽지 않습니다.", proc.Location);
        }

        // 반환 코드: SP 가 쓰는 코드(@ERROR_* · RETURN n) ↔ Returns
        var returns = proc.Returns.ToHashSet();
        var spCodes = sp.ReturnCodes.Where(c => c >= 3).ToHashSet();
        var unlisted = spCodes.Where(c => !returns.Contains(c)).Order().ToList();
        if (unlisted.Count > 0)
            d.Warning(Codes.ProcSignature, $"{where} SP 가 돌려주는 코드 {string.Join(", ", unlisted)} 이(가) Returns 에 없습니다 (OpenAPI 에 빠진다).", proc.Location);
        var unused = returns.Where(c => !spCodes.Contains(c)).Order().ToList();
        if (unused.Count > 0)
            d.Warning(Codes.ProcSignature, $"{where} Returns 의 코드 {string.Join(", ", unused)} 을(를) SP 에서 찾지 못했습니다.", proc.Location);
    }
}
