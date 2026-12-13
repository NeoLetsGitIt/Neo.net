using System.Security.Cryptography;

namespace Neo.Utilities.Identifiers;

public static class IdGenerator
{
    private const string Base62 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private static readonly DateTime BaseDate = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// 시간 순으로 정렬되는 GUID (COMB). SQL Server 의 uniqueidentifier 클러스터 인덱스 단편화를 줄인다.
    /// </summary>
    public static Guid NewSequentialGuid()
    {
        var guidBytes = Guid.NewGuid().ToByteArray();
        var now = DateTime.UtcNow;

        var days = BitConverter.GetBytes((now - BaseDate).Days);
        var msecs = BitConverter.GetBytes((long)(now.TimeOfDay.TotalMilliseconds / 3.333333));

        Array.Reverse(days);
        Array.Reverse(msecs);

        Array.Copy(days, days.Length - 2, guidBytes, guidBytes.Length - 6, 2);
        Array.Copy(msecs, msecs.Length - 4, guidBytes, guidBytes.Length - 4, 4);

        return new Guid(guidBytes);
    }

    /// <summary>URL 에 쓰기 좋은 짧은 랜덤 ID (Base62).</summary>
    public static string NewShortId(int length = 12) => RandomNumberGenerator.GetString(Base62, length);

    /// <summary>접두사 + 날짜 + 랜덤으로 구성된 업무 번호. 예: ORD-20261130-8F3K2Q</summary>
    public static string NewBusinessNumber(string prefix, DateTime? date = null, int randomLength = 6)
        => $"{prefix}-{(date ?? DateTime.UtcNow):yyyyMMdd}-{RandomNumberGenerator.GetString(Base62.AsSpan(0, 36), randomLength)}";
}
