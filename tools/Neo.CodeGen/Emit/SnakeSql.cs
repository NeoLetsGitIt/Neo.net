using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Emit;

/// <summary>
/// PostgreSQL · MySQL · MariaDB 공통 규칙 (docs/ENTITY_CODEGEN.md §4): 테이블 · 제약 · 프로시저 이름은 전부 snake_case, 파라미터는 p_.
/// </summary>
public static partial class SnakeSql
{
    /// <summary>테이블 이름: ConfigServer → config_server</summary>
    public static string Table(EntityDef entity) => Naming.ToSnake(entity.TableName);

    /// <summary>제약 · 인덱스 이름: UX_ConfigServer_host_name → ux_config_server_host_name (밑줄로 나눈 조각마다 snake + 소문자)</summary>
    public static string Constraint(string name)
        => string.Join("_", name.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(s => Naming.ToSnake(s).ToLowerInvariant()));

    /// <summary>프로시저 이름: uspConfigGetServer → usp_config_get_server (런타임 ProcedureCall.SnakeName 과 같은 규칙)</summary>
    public static string Procedure(string sqlServerName) => Naming.ToSnake(sqlServerName);

    public static string Param(string field) => "p_" + field;

    /// <summary>엔진 중립 식의 {필드} 를 인용된 컬럼 이름으로.</summary>
    public static string Expression(ExpressionDef expression, Engine engine, Func<string, string> quote, string? alias = null)
        => FieldPlaceholder().Replace(expression.For(engine) ?? "", m => (alias is null ? "" : alias + ".") + quote(m.Groups[1].Value));

    [GeneratedRegex(@"\{([a-z][a-z0-9_]*)\}")]
    private static partial Regex FieldPlaceholder();

    /// <summary>enum (flags 가 아닌) 필드의 자동 CHECK 와 그 이름 — 같은 이름의 Check 를 적었으면 null.</summary>
    public static (string Name, string Values)? EnumCheck(EntityDef entity, FieldDef field, EntityModel model, ISet<string> declared)
    {
        if (field.IsComputed || field.Type.Kind != TypeKind.Enum) return null;
        var e = CrudShape.FindEnum(field.Type, model);
        if (e.Flags || !declared.Add(Constraint($"CK_{entity.TableName}_{field.Name}"))) return null;
        return (Constraint($"CK_{entity.TableName}_{field.Name}"), string.Join(", ", e.Values.Select(v => v.Value.ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// 도메인의 외래 키 파일 이름 (schema/zz_&lt;도메인&gt;_foreign_keys): 테이블 파일보다 뒤에 정렬되게 한다 —
    /// Atlas 는 schema/ 의 파일을 이름 순서로 실행하므로, 참조하는 테이블이 먼저 있어야 한다 (테이블 이름과 무관하게).
    /// </summary>
    public static string ForeignKeyFile(DomainDef domain) => $"zz_{Naming.ToSnake(domain.Name)}_foreign_keys";

    /// <summary>도메인의 외래 키 (ALTER TABLE … ADD CONSTRAINT). 없으면 null. RESTRICT · CASCADE · SET NULL 은 PostgreSQL · MySQL · MariaDB 문법이 같다.</summary>
    public static string? ForeignKeys(DomainDef domain, Func<string, string> quote, string header)
    {
        var references = domain.Entities.SelectMany(e => e.References.Select(r => (Entity: e, Reference: r))).ToList();
        if (references.Count == 0) return null;

        var sb = new StringBuilder(header).Append('\n');
        sb.Append($"-- [{domain.Name}] 외래 키 — 모든 테이블을 만든 뒤에 건다 (파일 이름 zz_ 는 schema/ 의 실행 순서를 맞추려는 것){'\n'}");
        foreach (var (entity, r) in references)
        {
            var target = domain.Entities.First(e => e.Name == r.Entity);
            var keys = string.Join(", ", target.KeyFields.Select(k => quote(k.Name)));
            sb.Append('\n')
              .Append($"ALTER TABLE {Table(entity)}{'\n'}")
              .Append($"  ADD CONSTRAINT {Constraint(r.Name)} FOREIGN KEY ({string.Join(", ", r.Fields.Select(quote))}){'\n'}")
              .Append($"  REFERENCES {Table(target)} ({keys}) ON DELETE {OnDelete(r.OnDelete)};{'\n'}");
        }
        return sb.ToString();
    }

    private static string OnDelete(ReferenceAction action) => action switch
    {
        ReferenceAction.Cascade => "CASCADE",
        ReferenceAction.SetNull => "SET NULL",
        _ => "RESTRICT",
    };

    /// <summary>문자열 리터럴 ('…', 작은따옴표 두 번).</summary>
    public static string String(string value) => $"'{value.Replace("'", "''")}'";

    /// <summary>고정 기본값 → 리터럴 (enum 이름 → 값, bool → true/false 또는 1/0).</summary>
    public static string Literal(string value, LogicalType type, EntityModel model, bool boolKeywords)
    {
        if (type.Kind == TypeKind.Enum)
        {
            var match = CrudShape.FindEnum(type, model).Values.FirstOrDefault(v => v.Name == value);
            return match is null ? value : match.Value.ToString(CultureInfo.InvariantCulture);
        }
        return type.Kind switch
        {
            TypeKind.Bool => boolKeywords ? (value == "true" ? "true" : "false") : (value == "true" ? "1" : "0"),
            TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64
                or TypeKind.Float32 or TypeKind.Float64 or TypeKind.Decimal => value,
            _ => String(value),
        };
    }

    /// <summary>목록 정렬: sort 다음에 (sort 에 없는) 키 — 페이지가 결정적이도록.</summary>
    public static IEnumerable<(string Field, bool Descending)> Order(EntityDef entity)
    {
        var sort = entity.List?.Sort ?? [];
        foreach (var s in sort) yield return (s.Field, s.Descending);
        foreach (var k in entity.KeyFields.Where(k => sort.All(s => s.Field != k.Name))) yield return (k.Name, false);
    }
}
