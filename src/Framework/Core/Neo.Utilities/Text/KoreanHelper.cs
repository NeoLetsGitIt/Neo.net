using System.Text.RegularExpressions;
using Neo.Utilities.Extensions;

namespace Neo.Utilities.Text;

/// <summary>한국 서비스에서 자주 쓰는 검증/포맷 헬퍼.</summary>
public static partial class KoreanHelper
{
    private static readonly int[] BusinessNumberWeights = { 1, 3, 7, 1, 3, 7, 1, 3, 5 };

    /// <summary>사업자등록번호(10자리) 체크섬 검증. 하이픈 허용.</summary>
    public static bool IsValidBusinessNumber(string? value)
    {
        if (value is null) return false;
        var digits = value.DigitsOnly();
        if (digits.Length != 10) return false;

        var sum = 0;
        for (var i = 0; i < 9; i++)
            sum += (digits[i] - '0') * BusinessNumberWeights[i];
        sum += (digits[8] - '0') * 5 / 10;

        var check = (10 - sum % 10) % 10;
        return check == digits[9] - '0';
    }

    /// <summary>휴대폰 번호(010/011/016/017/018/019) 형식 검증.</summary>
    public static bool IsValidMobileNumber(string? value)
        => value is not null && MobileRegex().IsMatch(value.DigitsOnly());

    /// <summary>"01012345678" → "010-1234-5678", "0212345678" → "02-1234-5678"</summary>
    public static string FormatPhoneNumber(string value)
    {
        var d = value.DigitsOnly();
        return d.Length switch
        {
            9 when d.StartsWith("02") => $"{d[..2]}-{d[2..5]}-{d[5..]}",
            10 when d.StartsWith("02") => $"{d[..2]}-{d[2..6]}-{d[6..]}",
            10 => $"{d[..3]}-{d[3..6]}-{d[6..]}",
            11 => $"{d[..3]}-{d[3..7]}-{d[7..]}",
            8 => $"{d[..4]}-{d[4..]}",
            _ => value,
        };
    }

    /// <summary>"1234567890" → "123-45-67890"</summary>
    public static string FormatBusinessNumber(string value)
    {
        var d = value.DigitsOnly();
        return d.Length == 10 ? $"{d[..3]}-{d[3..5]}-{d[5..]}" : value;
    }

    /// <summary>금액을 "1,234,000원" 형식으로.</summary>
    public static string FormatWon(decimal amount) => $"{amount:#,0}원";

    /// <summary>받침 유무에 따라 조사를 고른다. 예: WithJosa("사과", "을", "를") → "사과를"</summary>
    public static string WithJosa(string word, string withBatchim, string withoutBatchim)
    {
        if (string.IsNullOrEmpty(word)) return word;
        var last = word[^1];
        if (last < 0xAC00 || last > 0xD7A3) return word + withBatchim + "(" + withoutBatchim + ")";
        var hasBatchim = (last - 0xAC00) % 28 != 0;
        return word + (hasBatchim ? withBatchim : withoutBatchim);
    }

    [GeneratedRegex("^01[016789][0-9]{7,8}$")]
    private static partial Regex MobileRegex();
}
