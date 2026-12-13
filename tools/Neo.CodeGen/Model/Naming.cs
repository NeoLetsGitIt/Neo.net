using System.Text;
using System.Text.RegularExpressions;

namespace Neo.CodeGen.Model;

/// <summary>
/// 논리 이름 → 대상별 이름 규칙 (docs/ENTITY_CODEGEN.md §4).
/// 필드 논리 이름은 snake_case(= SQL Server 컬럼 이름), 엔티티 · 도메인 이름은 PascalCase.
/// </summary>
public static partial class Naming
{
    [GeneratedRegex("^[a-z][a-z0-9]*(_[a-z0-9]+)*$")]
    public static partial Regex SnakeCase();

    [GeneratedRegex("^[A-Z][A-Za-z0-9]*$")]
    public static partial Regex PascalCase();

    /// <summary>host_name → HostName</summary>
    public static string ToPascal(string snake)
    {
        var sb = new StringBuilder(snake.Length);
        foreach (var part in snake.Split('_', StringSplitOptions.RemoveEmptyEntries))
            sb.Append(char.ToUpperInvariant(part[0])).Append(part.AsSpan(1));
        return sb.ToString();
    }

    /// <summary>host_name → hostName</summary>
    public static string ToCamel(string snake)
    {
        var pascal = ToPascal(snake);
        return pascal.Length == 0 ? pascal : char.ToLowerInvariant(pascal[0]) + pascal[1..];
    }

    /// <summary>ConfigServer → config_server, LogConfigRequest → log_config_request</summary>
    public static string ToSnake(string pascal)
    {
        var sb = new StringBuilder(pascal.Length + 4);
        for (var i = 0; i < pascal.Length; i++)
        {
            var c = pascal[i];
            if (char.IsUpper(c))
            {
                // 약어 연속(ABCDef → abc_def)도 자연스럽게 나눈다
                var prevLower = i > 0 && (char.IsLower(pascal[i - 1]) || char.IsDigit(pascal[i - 1]));
                var nextLower = i + 1 < pascal.Length && char.IsLower(pascal[i + 1]);
                if (i > 0 && (prevLower || (nextLower && char.IsUpper(pascal[i - 1]))))
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// CRUD SP 이름의 명사 = 엔티티 이름에서 도메인 접두어를 뺀 것.
    /// ConfigServer (도메인 Config) → Server, LogConfigRequest → LogConfigRequest
    /// </summary>
    public static string Noun(string domain, string entity)
        => entity.Length > domain.Length && entity.StartsWith(domain, StringComparison.Ordinal) && char.IsUpper(entity[domain.Length])
            ? entity[domain.Length..]
            : entity;

    /// <summary>C# 속성 이름 (csName 이 있으면 그것).</summary>
    public static string CsName(FieldDef field) => field.CsName ?? ToPascal(field.Name);

    /// <summary>JSON / OpenAPI 이름의 기준이 되는 C# 속성 이름 (apiName 이 있으면 그것).</summary>
    public static string ApiName(FieldDef field) => field.ApiName ?? CsName(field);

    /// <summary>SQL Server SP 파라미터 이름 (@ 제외): host_name → HostName</summary>
    public static string SqlServerParam(string field) => ToPascal(field);

    /// <summary>CRUD 작업별 SQL Server SP 이름: usp + 도메인 + 동사 + 명사 (List 는 복수 명사)</summary>
    public static string CrudProcedure(DomainDef domain, EntityDef entity, CrudOp op)
    {
        var noun = Noun(domain.Name, entity.Name);
        var pluralNoun = entity.Plural is null ? noun + "s" : Noun(domain.Name, entity.Plural);
        return op switch
        {
            CrudOp.Get => $"usp{domain.Name}Get{noun}",
            CrudOp.List => $"usp{domain.Name}List{pluralNoun}",
            CrudOp.Insert => $"usp{domain.Name}Insert{noun}",
            CrudOp.Update => $"usp{domain.Name}Update{noun}",
            CrudOp.Delete => $"usp{domain.Name}Delete{noun}",
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        };
    }

    /// <summary>유니크 키 조회 SP: uspConfigGetServerByHostNameServerType</summary>
    public static string LookupProcedure(DomainDef domain, EntityDef entity, UniqueDef unique)
        => $"usp{domain.Name}Get{Noun(domain.Name, entity.Name)}By{string.Concat(unique.Fields.Select(ToPascal))}";

    /// <summary>
    /// 엔드포인트 operationId 목록 (orval 훅 이름의 근거). API 를 만들지 않으면 빈 목록.
    /// </summary>
    public static IEnumerable<string> OperationIds(EntityDef entity)
    {
        if (entity.Api is null || entity.Api.Mode == ApiMode.None) yield break;

        var ops = entity.Crud?.Ops ?? new HashSet<CrudOp>();
        if (ops.Contains(CrudOp.List)) yield return $"Get{entity.Plural}";
        if (ops.Contains(CrudOp.List) && entity.List?.Options is not null) yield return $"Get{entity.Name}Options";
        if (ops.Contains(CrudOp.Get)) yield return $"Get{entity.Name}";
        foreach (var u in entity.Uniques.Where(u => u.Lookup))
            yield return $"Get{entity.Name}By{string.Concat(u.Fields.Select(ToPascal))}";

        if (entity.Api.Mode != ApiMode.Crud) yield break;
        if (ops.Contains(CrudOp.Insert)) yield return $"Create{entity.Name}";
        if (ops.Contains(CrudOp.Update)) yield return $"Update{entity.Name}";
        if (ops.Contains(CrudOp.Delete)) yield return $"Delete{entity.Name}";
    }
}
