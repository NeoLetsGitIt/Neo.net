using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Neo.Core;

/// <summary>인자 사전 조건 검사.</summary>
public static class Guard
{
    public static T NotNull<T>([NotNull] T? value, [CallerArgumentExpression(nameof(value))] string? name = null)
        where T : class
        => value ?? throw new ArgumentNullException(name);

    public static string NotNullOrWhiteSpace([NotNull] string? value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("값이 비어 있을 수 없습니다.", name);
        return value;
    }

    public static T InRange<T>(T value, T min, T max, [CallerArgumentExpression(nameof(value))] string? name = null)
        where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
            throw new ArgumentOutOfRangeException(name, value, $"값은 {min} ~ {max} 범위여야 합니다.");
        return value;
    }

    public static int NotNegative(int value, [CallerArgumentExpression(nameof(value))] string? name = null)
        => value < 0 ? throw new ArgumentOutOfRangeException(name, value, "음수일 수 없습니다.") : value;

    public static decimal NotNegative(decimal value, [CallerArgumentExpression(nameof(value))] string? name = null)
        => value < 0 ? throw new ArgumentOutOfRangeException(name, value, "음수일 수 없습니다.") : value;
}
