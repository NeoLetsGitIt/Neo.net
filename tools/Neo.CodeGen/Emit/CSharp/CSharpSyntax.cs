using System.Globalization;
using System.Text;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Emit.CSharp;

/// <summary>논리 타입 → C# 타입 · System.Data.DbType · 리터럴.</summary>
public static class CSharpSyntax
{
    /// <summary>C# 타입 (nullable 이면 ? 를 붙인다).</summary>
    public static string Type(FieldDef field, EntityModel model)
    {
        var type = Type(field.Type, model);
        return field.Nullable ? type + "?" : type;
    }

    public static string Type(LogicalType type, EntityModel model) => type.Kind switch
    {
        TypeKind.Bool => "bool",
        TypeKind.UInt8 => "byte",
        TypeKind.Int16 => "short",
        TypeKind.Int32 => "int",
        TypeKind.Int64 or TypeKind.RowVersion => "long",
        TypeKind.Float32 => "float",
        TypeKind.Float64 => "double",
        TypeKind.Decimal => "decimal",
        TypeKind.String or TypeKind.SysName or TypeKind.Json => "string",
        TypeKind.DateTime => "DateTime",
        TypeKind.DateTimeOffset => "DateTimeOffset",
        TypeKind.Date => "DateOnly",
        TypeKind.Guid => "Guid",
        TypeKind.Binary => "byte[]",
        TypeKind.Enum => CrudShape.FindEnum(type, model).Name,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type.Kind, null),
    };

    public static bool IsReference(LogicalType type) => type.Kind is TypeKind.String or TypeKind.SysName or TypeKind.Json or TypeKind.Binary;

    /// <summary>ProcParam 생성 인자 (이름 뒤에 오는 부분): DbType.String, Size: 100</summary>
    public static string ProcParamType(LogicalType type, EntityModel model)
    {
        var t = CrudShape.Resolve(type, model);
        return t.Kind switch
        {
            TypeKind.Bool => "DbType.Boolean",
            TypeKind.UInt8 => "DbType.Byte",
            TypeKind.Int16 => "DbType.Int16",
            TypeKind.Int32 => "DbType.Int32",
            TypeKind.Int64 or TypeKind.RowVersion => "DbType.Int64",
            TypeKind.Float32 => "DbType.Single",
            TypeKind.Float64 => "DbType.Double",
            TypeKind.Decimal => $"DbType.Decimal, Precision: {t.Precision}, Scale: {t.Scale}",
            TypeKind.String => $"DbType.String, Size: {t.Length}",
            TypeKind.SysName => $"DbType.String, Size: {LogicalType.SysNameLength}",
            TypeKind.Json => $"DbType.String, Size: {LogicalType.Max}",
            TypeKind.DateTime => $"DbType.DateTime2, Scale: {t.Precision ?? 7}",
            TypeKind.DateTimeOffset => $"DbType.DateTimeOffset, Scale: {t.Precision ?? 7}",
            TypeKind.Date => "DbType.Date",
            TypeKind.Guid => "DbType.Guid",
            TypeKind.Binary => $"DbType.Binary, Size: {t.Length}",
            _ => throw new ArgumentOutOfRangeException(nameof(type), t.Kind, null),
        };
    }

    /// <summary>reader 에서 값을 읽는 식. o = 열 순서 변수 이름.</summary>
    public static string Read(FieldDef field, EntityModel model, string ordinal) => Read(field.Type, field.Nullable, model, ordinal);

    public static string Read(LogicalType type, bool nullable, EntityModel model, string ordinal)
    {
        var resolved = CrudShape.Resolve(type, model);
        var value = $"r.GetFieldValue<{Type(resolved, model)}>({ordinal})";
        if (type.Kind == TypeKind.Enum) value = $"({CrudShape.FindEnum(type, model).Name}){value}";
        // 시각은 UTC 로 저장한다 — SqlClient · MySqlConnector 는 Unspecified 로 읽으므로 Utc 로 표시 (Npgsql timestamptz 는 이미 Utc)
        if (resolved.Kind == TypeKind.DateTime) value = $"DateTime.SpecifyKind({value}, DateTimeKind.Utc)";
        return nullable ? $"r.IsDBNull({ordinal}) ? null : {value}" : value;
    }

    /// <summary>고정 기본값 → C# 리터럴 (검사기가 타입에 맞는지 이미 확인했다).</summary>
    public static string Literal(string value, LogicalType type, EntityModel model)
    {
        if (type.Kind == TypeKind.Enum)
        {
            var e = CrudShape.FindEnum(type, model);
            var match = e.Values.FirstOrDefault(v => v.Name == value)
                ?? e.Values.FirstOrDefault(v => v.Value.ToString(CultureInfo.InvariantCulture) == value);
            return match is null ? $"({e.Name}){value}" : $"{e.Name}.{match.Name}";
        }

        return type.Kind switch
        {
            TypeKind.Bool => value is "true" or "1" ? "true" : "false",
            TypeKind.Decimal => value + "m",
            TypeKind.Float32 => value + "f",
            TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64 or TypeKind.RowVersion or TypeKind.Float64 => value,
            TypeKind.Guid => $"Guid.Parse({String(value)})",
            _ => String(value),
        };
    }

    public static string String(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in value)
        {
            sb.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => c.ToString(),
            });
        }
        return sb.Append('"').ToString();
    }

    /// <summary>XML 문서 주석 한 줄 (&lt; &gt; &amp; 이스케이프).</summary>
    public static string Doc(string text)
        => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>host_name → host-name (URL 조각)</summary>
    public static string Kebab(string snake) => snake.Replace('_', '-');

    /// <summary>ConfigServers → config-servers</summary>
    public static string KebabFromPascal(string pascal) => Kebab(Naming.ToSnake(pascal));
}
