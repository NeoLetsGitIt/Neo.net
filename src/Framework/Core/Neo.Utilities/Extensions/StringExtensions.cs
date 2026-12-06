using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Neo.Utilities.Extensions;

public static class StringExtensions
{
    public static bool IsBlank([NotNullWhen(false)] this string? value) => string.IsNullOrWhiteSpace(value);

    public static bool HasValue([NotNullWhen(true)] this string? value) => !string.IsNullOrWhiteSpace(value);

    public static string? NullIfBlank(this string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>최대 길이를 넘으면 잘라내고 접미사를 붙인다.</summary>
    public static string Truncate(this string value, int maxLength, string suffix = "...")
    {
        if (maxLength < 0) throw new ArgumentOutOfRangeException(nameof(maxLength));
        if (value.Length <= maxLength) return value;
        if (maxLength <= suffix.Length) return value[..maxLength];
        return string.Concat(value.AsSpan(0, maxLength - suffix.Length), suffix);
    }

    /// <summary>"UserName" → "user_name"</summary>
    public static string ToSnakeCase(this string value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        var sb = new StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsUpper(c))
            {
                var prevIsLowerOrDigit = i > 0 && (char.IsLower(value[i - 1]) || char.IsDigit(value[i - 1]));
                var nextIsLower = i + 1 < value.Length && char.IsLower(value[i + 1]);
                var prevIsUpper = i > 0 && char.IsUpper(value[i - 1]);
                if (i > 0 && value[i - 1] != '_' && (prevIsLowerOrDigit || (prevIsUpper && nextIsLower)))
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c == ' ' || c == '-' ? '_' : c);
            }
        }

        return sb.ToString();
    }

    /// <summary>"UserName" → "userName"</summary>
    public static string ToCamelCase(this string value)
        => string.IsNullOrEmpty(value) || char.IsLower(value[0])
            ? value
            : char.ToLowerInvariant(value[0]) + value[1..];

    /// <summary>앞/뒤 일부만 남기고 마스킹한다. 예: "01012345678".Mask(3, 4) → "010****5678"</summary>
    public static string Mask(this string value, int visibleStart, int visibleEnd, char maskChar = '*')
    {
        if (string.IsNullOrEmpty(value)) return value;
        if (visibleStart + visibleEnd >= value.Length) return value;

        return string.Create(value.Length, (value, visibleStart, visibleEnd, maskChar), static (span, s) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = i < s.visibleStart || i >= s.value.Length - s.visibleEnd ? s.value[i] : s.maskChar;
            }
        });
    }

    /// <summary>이메일 마스킹. "hong@test.com" → "ho**@test.com"</summary>
    public static string MaskEmail(this string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0) return email;
        var local = email[..at];
        var visible = Math.Min(2, local.Length);
        return local.Mask(visible, 0) + email[at..];
    }

    public static string RemoveWhitespace(this string value)
        => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));

    public static bool EqualsIgnoreCase(this string? value, string? other)
        => string.Equals(value, other, StringComparison.OrdinalIgnoreCase);

    public static bool ContainsIgnoreCase(this string? value, string other)
        => value?.Contains(other, StringComparison.OrdinalIgnoreCase) ?? false;

    /// <summary>문자열의 모든 숫자만 추출한다.</summary>
    public static string DigitsOnly(this string value) => string.Concat(value.Where(char.IsDigit));

    public static string ToTitleCase(this string value)
        => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(value.ToLower(CultureInfo.CurrentCulture));
}
