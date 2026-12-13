using System.Globalization;
using System.Text.RegularExpressions;

namespace Neo.CodeGen.Model;

public enum TypeKind
{
    Bool,
    UInt8,
    Int16,
    Int32,
    Int64,
    Float32,
    Float64,
    Decimal,
    String,
    SysName,
    DateTime,
    DateTimeOffset,
    Date,
    Guid,
    Binary,
    Json,
    Enum,
    /// <summary>동시성 토큰 (낙관적 잠금). SQL Server ROWVERSION, 다른 엔진은 BIGINT (수정할 때 1 씩 늘린다). C# long.</summary>
    RowVersion,
}

/// <summary>
/// 엔진 중립 논리 타입. XML 표기:
/// bool · uint8 · int16 · int32 · int64 · float32 · float64 · decimal(p,s) · string(n|max) · sysname ·
/// datetime(p) · datetimeoffset(p) · date · guid · binary(n|max) · json · enum:이름 · rowversion
/// </summary>
public sealed partial record LogicalType(TypeKind Kind, int? Length = null, int? Precision = null, int? Scale = null, string? EnumName = null)
{
    /// <summary>string(max) · binary(max) 의 길이 값.</summary>
    public const int Max = -1;

    public const int MaxStringLength = 4000;   // NVARCHAR(n) 의 최대 n
    public const int MaxBinaryLength = 8000;   // VARBINARY(n) 의 최대 n
    public const int SysNameLength = 128;

    public bool IsInteger => Kind is TypeKind.UInt8 or TypeKind.Int16 or TypeKind.Int32 or TypeKind.Int64;

    public bool IsText => Kind is TypeKind.String or TypeKind.SysName or TypeKind.Json;

    /// <summary>정수형의 값 범위 (enum 값 검사용).</summary>
    public (long Min, long Max)? IntegerRange => Kind switch
    {
        TypeKind.UInt8 => (0, 255),
        TypeKind.Int16 => (short.MinValue, short.MaxValue),
        TypeKind.Int32 => (int.MinValue, int.MaxValue),
        TypeKind.Int64 => (long.MinValue, long.MaxValue),
        _ => null,
    };

    public override string ToString() => Kind switch
    {
        TypeKind.Decimal => $"decimal({Precision},{Scale})",
        TypeKind.String => $"string({LengthText})",
        TypeKind.Binary => $"binary({LengthText})",
        TypeKind.DateTime => $"datetime({Precision})",
        TypeKind.DateTimeOffset => $"datetimeoffset({Precision})",
        TypeKind.Enum => $"enum:{EnumName}",
        _ => Kind.ToString().ToLowerInvariant(),
    };

    private string LengthText => Length == Max ? "max" : Length?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <summary>표기를 해석한다. 실패하면 null 과 이유를 돌려준다.</summary>
    public static LogicalType? TryParse(string text, out string? error)
    {
        error = null;
        var m = TypeSyntax().Match(text.Trim());
        if (!m.Success)
        {
            error = $"타입 표기를 해석할 수 없습니다: '{text}'";
            return null;
        }

        var name = m.Groups["name"].Value;
        var args = m.Groups["args"].Success
            ? m.Groups["args"].Value.Split(',', StringSplitOptions.TrimEntries)
            : [];

        if (name.StartsWith("enum:", StringComparison.Ordinal))
            return new LogicalType(TypeKind.Enum, EnumName: name["enum:".Length..]);

        TypeKind? simple = name switch
        {
            "bool" => TypeKind.Bool,
            "uint8" => TypeKind.UInt8,
            "int16" => TypeKind.Int16,
            "int32" => TypeKind.Int32,
            "int64" => TypeKind.Int64,
            "float32" => TypeKind.Float32,
            "float64" => TypeKind.Float64,
            "date" => TypeKind.Date,
            "guid" => TypeKind.Guid,
            "json" => TypeKind.Json,
            "rowversion" => TypeKind.RowVersion,
            "sysname" => TypeKind.SysName,
            _ => null,
        };
        if (simple is { } simpleKind)
        {
            if (args.Length > 0)
            {
                error = $"'{name}' 에는 괄호 인자가 없습니다: '{text}'";
                return null;
            }
            return simpleKind == TypeKind.SysName ? new LogicalType(simpleKind, Length: SysNameLength) : new LogicalType(simpleKind);
        }

        switch (name)
        {

            case "string":
            case "binary":
            {
                var kind = name == "string" ? TypeKind.String : TypeKind.Binary;
                var limit = kind == TypeKind.String ? MaxStringLength : MaxBinaryLength;
                if (args.Length != 1)
                {
                    error = $"'{name}' 에는 길이가 필요합니다 (예: {name}(100), {name}(max)): '{text}'";
                    return null;
                }
                if (args[0] == "max") return new LogicalType(kind, Length: Max);
                if (int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var len) && len >= 1 && len <= limit)
                    return new LogicalType(kind, Length: len);
                error = $"'{name}' 길이는 1 ~ {limit} 또는 max 여야 합니다: '{text}'";
                return null;
            }

            case "decimal":
            {
                if (args.Length == 2
                    && int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var p)
                    && int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var s)
                    && p is >= 1 and <= 38 && s <= p)
                    return new LogicalType(TypeKind.Decimal, Precision: p, Scale: s);
                error = $"decimal 은 decimal(p,s) — p 1 ~ 38, s ≤ p 여야 합니다: '{text}'";
                return null;
            }

            case "datetime":
            case "datetimeoffset":
            {
                var kind = name == "datetime" ? TypeKind.DateTime : TypeKind.DateTimeOffset;
                if (args.Length == 0) return new LogicalType(kind, Precision: 7);
                if (args.Length == 1 && int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p <= 7)
                    return new LogicalType(kind, Precision: p);
                error = $"'{name}' 정밀도는 0 ~ 7 이어야 합니다: '{text}'";
                return null;
            }

            default:
                error = $"알 수 없는 타입입니다: '{name}'";
                return null;
        }
    }

    [GeneratedRegex(@"^(?<name>enum:[A-Z][A-Za-z0-9]*|[a-z][a-z0-9]*)(\((?<args>[^()]*)\))?$")]
    private static partial Regex TypeSyntax();
}
