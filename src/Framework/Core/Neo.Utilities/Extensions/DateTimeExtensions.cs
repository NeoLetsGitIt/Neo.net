namespace Neo.Utilities.Extensions;

public static class DateTimeExtensions
{
    private static readonly Lazy<TimeZoneInfo> KoreaTimeZoneLazy = new(() =>
    {
        foreach (var id in new[] { "Asia/Seoul", "Korea Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
        }

        return TimeZoneInfo.CreateCustomTimeZone("KST", TimeSpan.FromHours(9), "Korea Standard Time", "KST");
    });

    /// <summary>한국 표준시(KST, UTC+9).</summary>
    public static TimeZoneInfo KoreaTimeZone => KoreaTimeZoneLazy.Value;

    /// <summary>UTC 시각을 한국 시각으로 변환한다.</summary>
    public static DateTime ToKst(this DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), KoreaTimeZone);

    /// <summary>한국 시각을 UTC 로 변환한다.</summary>
    public static DateTime KstToUtc(this DateTime kst)
        => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(kst, DateTimeKind.Unspecified), KoreaTimeZone);

    public static DateTime StartOfDay(this DateTime value) => value.Date;

    public static DateTime EndOfDay(this DateTime value) => value.Date.AddDays(1).AddTicks(-1);

    public static DateTime StartOfMonth(this DateTime value) => new(value.Year, value.Month, 1, 0, 0, 0, value.Kind);

    public static DateTime EndOfMonth(this DateTime value) => value.StartOfMonth().AddMonths(1).AddTicks(-1);

    public static long ToUnixTimeSeconds(this DateTime utc)
        => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    public static DateTime FromUnixTimeSeconds(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    /// <summary>만 나이를 계산한다.</summary>
    public static int Age(this DateOnly birthDate, DateOnly today)
    {
        var age = today.Year - birthDate.Year;
        if (today < birthDate.AddYears(age)) age--;
        return age;
    }

    public static bool IsWeekend(this DateTime value) => value.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    /// <summary>"방금 전", "3분 전" 같은 상대 시간 표현.</summary>
    public static string ToRelativeKorean(this DateTime utc, DateTime nowUtc)
    {
        var diff = nowUtc - utc;
        if (diff < TimeSpan.Zero) return "곧";
        if (diff.TotalSeconds < 60) return "방금 전";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}분 전";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}시간 전";
        if (diff.TotalDays < 30) return $"{(int)diff.TotalDays}일 전";
        if (diff.TotalDays < 365) return $"{(int)(diff.TotalDays / 30)}개월 전";
        return $"{(int)(diff.TotalDays / 365)}년 전";
    }
}
