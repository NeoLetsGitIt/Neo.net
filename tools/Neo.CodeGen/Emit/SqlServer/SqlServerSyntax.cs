using System.Globalization;
using System.Text.RegularExpressions;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Emit.SqlServer;

/// <summary>논리 모델 → SQL Server 문법 조각 (타입 · 기본값 · 리터럴 · 식).</summary>
public static partial class SqlServerSyntax
{
    public const string BinaryCollation = "Latin1_General_100_BIN2";

    public static string Quote(string name) => $"[{name.Replace("]", "]]")}]";

    public static string Qualified(string schema, string name) => $"{Quote(schema)}.{Quote(name)}";

    /// <summary>필드의 물리 타입 (DbType 덮어쓰기 · enum 기반 타입 반영).</summary>
    public static string Type(FieldDef field, EntityModel model)
        => field.DbTypes.TryGetValue(Engine.SqlServer, out var overridden) ? overridden : Type(Resolve(field.Type, model));

    public static string Type(LogicalType type) => type.Kind switch
    {
        TypeKind.Bool => "BIT",
        TypeKind.UInt8 => "TINYINT",
        TypeKind.Int16 => "SMALLINT",
        TypeKind.Int32 => "INT",
        TypeKind.Int64 => "BIGINT",
        TypeKind.Float32 => "REAL",
        TypeKind.Float64 => "FLOAT",
        TypeKind.Decimal => $"DECIMAL({type.Precision},{type.Scale})",
        TypeKind.String => $"NVARCHAR({Length(type)})",
        TypeKind.SysName => "SYSNAME",
        TypeKind.DateTime => $"DATETIME2({type.Precision})",
        TypeKind.DateTimeOffset => $"DATETIMEOFFSET({type.Precision})",
        TypeKind.Date => "DATE",
        TypeKind.Guid => "UNIQUEIDENTIFIER",
        TypeKind.Binary => $"VARBINARY({Length(type)})",
        TypeKind.Json => "NVARCHAR(MAX)",
        TypeKind.RowVersion => "ROWVERSION",
        TypeKind.Enum => throw new InvalidOperationException("enum 은 Resolve 로 기반 타입을 먼저 구한다."),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static string Length(LogicalType type) => type.Length == LogicalType.Max ? "MAX" : type.Length!.Value.ToString(CultureInfo.InvariantCulture);

    /// <summary>enum 이면 기반 타입으로.</summary>
    public static LogicalType Resolve(LogicalType type, EntityModel model) => CrudShape.Resolve(type, model);

    public static EnumDef FindEnum(LogicalType type, EntityModel model) => CrudShape.FindEnum(type, model);

    /// <summary>(max) 같은 LOB 컬럼이 있는지 (TEXTIMAGE_ON 이 필요).</summary>
    public static bool IsLob(LogicalType type) => type.Length == LogicalType.Max || type.Kind == TypeKind.Json;

    public static string DefaultExpression(DefaultKeyword keyword, LogicalType type) => keyword switch
    {
        DefaultKeyword.UtcNow => type.Kind switch
        {
            TypeKind.DateTimeOffset => "TODATETIMEOFFSET(SYSUTCDATETIME(), 0)",
            TypeKind.Date => "CAST(SYSUTCDATETIME() AS DATE)",
            _ => "SYSUTCDATETIME()",
        },
        DefaultKeyword.CurrentUser => "SUSER_SNAME()",
        DefaultKeyword.ClientHost => "HOST_NAME()",
        DefaultKeyword.NewId => "NEWID()",
        _ => throw new ArgumentOutOfRangeException(nameof(keyword)),
    };

    /// <summary>고정 기본값 → SQL 리터럴 (검사기가 타입에 맞는지 이미 확인했다).</summary>
    public static string Literal(string value, LogicalType type, EntityModel model)
    {
        if (type.Kind == TypeKind.Enum)
        {
            var e = FindEnum(type, model);
            var match = e.Values.FirstOrDefault(v => v.Name == value);
            return match is null ? value : match.Value.ToString(CultureInfo.InvariantCulture);
        }

        return type.Kind switch
        {
            TypeKind.Bool => value == "true" ? "1" : "0",
            TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64
                or TypeKind.Float32 or TypeKind.Float64 or TypeKind.Decimal => value,
            TypeKind.String or TypeKind.SysName or TypeKind.Json => $"N'{value.Replace("'", "''")}'",
            _ => $"'{value.Replace("'", "''")}'",
        };
    }

    /// <summary>필드의 기본값 식 (없으면 null).</summary>
    public static string? Default(FieldDef field, EntityModel model)
    {
        if (field.Default is { } keyword) return DefaultExpression(keyword, Resolve(field.Type, model));
        if (field.DefaultValue is { } literal) return Literal(literal, field.Type, model);
        return null;
    }

    /// <summary>엔진 중립 식의 {필드} 를 [필드] 로.</summary>
    public static string Expression(ExpressionDef expression)
        => FieldPlaceholder().Replace(expression.For(Engine.SqlServer) ?? "", m => Quote(m.Groups[1].Value));

    [GeneratedRegex(@"\{([a-z][a-z0-9_]*)\}")]
    private static partial Regex FieldPlaceholder();

    /// <summary>N'…' 문자열 리터럴.</summary>
    public static string NString(string value) => $"N'{value.Replace("'", "''")}'";
}
