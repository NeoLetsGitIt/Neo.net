using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace Neo.Utilities.Extensions;

public static class CollectionExtensions
{
    public static bool IsNullOrEmpty<T>([NotNullWhen(false)] this IEnumerable<T>? source)
        => source is null || !source.Any();

    /// <summary>조건이 참일 때만 필터를 적용한다. 검색 조건 조합에 유용하다.</summary>
    public static IEnumerable<T> WhereIf<T>(this IEnumerable<T> source, bool condition, Func<T, bool> predicate)
        => condition ? source.Where(predicate) : source;

    /// <inheritdoc cref="WhereIf{T}(IEnumerable{T}, bool, Func{T, bool})"/>
    public static IQueryable<T> WhereIf<T>(this IQueryable<T> source, bool condition, Expression<Func<T, bool>> predicate)
        => condition ? source.Where(predicate) : source;

    public static void ForEach<T>(this IEnumerable<T> source, Action<T> action)
    {
        foreach (var item in source) action(item);
    }

    public static void AddRange<T>(this ICollection<T> target, IEnumerable<T> items)
    {
        foreach (var item in items) target.Add(item);
    }

    public static string JoinAsString<T>(this IEnumerable<T> source, string separator) => string.Join(separator, source);

    public static TValue GetOrAdd<TKey, TValue>(this IDictionary<TKey, TValue> dictionary, TKey key, Func<TKey, TValue> factory)
    {
        if (dictionary.TryGetValue(key, out var value)) return value;
        value = factory(key);
        dictionary[key] = value;
        return value;
    }
}

public static class EnumExtensions
{
    /// <summary>[Display(Name=...)] 또는 [Description] 값을, 없으면 이름을 반환한다.</summary>
    public static string GetDisplayName(this Enum value)
    {
        var member = value.GetType().GetMember(value.ToString()).FirstOrDefault();
        if (member is null) return value.ToString();

        return member.GetCustomAttribute<DisplayAttribute>()?.GetName()
               ?? member.GetCustomAttribute<DescriptionAttribute>()?.Description
               ?? value.ToString();
    }

    public static IReadOnlyList<T> GetValues<T>() where T : struct, Enum => Enum.GetValues<T>();
}
