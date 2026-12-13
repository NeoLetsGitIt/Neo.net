using System.Globalization;

namespace Neo.Utilities.Conversion;

/// <summary>예외 없이 문자열을 변환한다. 실패 시 기본값을 반환한다.</summary>
public static class SafeConvert
{
    public static int ToInt(this string? value, int defaultValue = 0)
        => int.TryParse(value, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var r) ? r : defaultValue;

    public static long ToLong(this string? value, long defaultValue = 0)
        => long.TryParse(value, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var r) ? r : defaultValue;

    public static decimal ToDecimal(this string? value, decimal defaultValue = 0)
        => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var r) ? r : defaultValue;

    public static double ToDouble(this string? value, double defaultValue = 0)
        => double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var r) ? r : defaultValue;

    /// <summary>"true/false", "1/0", "y/n", "yes/no", "on/off" 를 지원한다.</summary>
    public static bool ToBool(this string? value, bool defaultValue = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return defaultValue;
        return value.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "y" or "yes" or "on" => true,
            "false" or "0" or "n" or "no" or "off" => false,
            _ => defaultValue,
        };
    }

    public static Guid ToGuid(this string? value, Guid defaultValue = default)
        => Guid.TryParse(value, out var r) ? r : defaultValue;

    public static DateTime? ToDateTime(this string? value, string? format = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var ok = format is null
            ? DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var r)
            : DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out r);
        return ok ? r : null;
    }

    public static TEnum ToEnum<TEnum>(this string? value, TEnum defaultValue) where TEnum : struct, Enum
        => Enum.TryParse<TEnum>(value, ignoreCase: true, out var r) && Enum.IsDefined(r) ? r : defaultValue;

    /// <summary>임의의 값을 대상 타입으로 변환한다 (Nullable, Enum, Guid 지원).</summary>
    public static object? ChangeType(object? value, Type targetType)
    {
        if (value is null || value is DBNull) return null;

        var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (underlying.IsInstanceOfType(value)) return value;

        if (value is string s)
        {
            if (string.IsNullOrEmpty(s)) return Nullable.GetUnderlyingType(targetType) is not null || !underlying.IsValueType ? null : Activator.CreateInstance(underlying);
            if (underlying.IsEnum) return Enum.Parse(underlying, s, ignoreCase: true);
            if (underlying == typeof(Guid)) return Guid.Parse(s);
            if (underlying == typeof(DateTimeOffset)) return DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);
            if (underlying == typeof(DateOnly)) return DateOnly.Parse(s, CultureInfo.InvariantCulture);
            if (underlying == typeof(TimeSpan)) return TimeSpan.Parse(s, CultureInfo.InvariantCulture);
            if (underlying == typeof(bool)) return s.ToBool();
        }

        return Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
    }
}
