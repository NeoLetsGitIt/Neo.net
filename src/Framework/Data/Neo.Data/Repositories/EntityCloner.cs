using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;

namespace Neo.Data.Repositories;

/// <summary>
/// 엔터티의 깊은 복사. private 필드까지 필드 단위로 복사하므로 생성자나 public setter 가 없어도 된다.
/// 메모리·파일 저장소가 수정용 복사본을 만들 때 쓴다 (호출마다 리플렉션 — 대량 처리용이 아니다).
/// </summary>
internal static class EntityCloner
{
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> Fields = new();

    private static readonly MethodInfo ShallowCopy = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public static T Clone<T>(T source) where T : class
        => (T)Copy(source, new Dictionary<object, object>(ReferenceEqualityComparer.Instance))!;

    // copies: 이미 복사한 객체 — 서로 가리키는 객체(부모 ↔ 자식)의 관계를 유지한다
    private static object? Copy(object? source, Dictionary<object, object> copies)
    {
        if (source is null) return null;
        var type = source.GetType();
        if (IsShared(source, type)) return source;
        if (!type.IsValueType && copies.TryGetValue(source, out var existing)) return existing;

        if (source is Array array)
        {
            var arrayCopy = (Array)array.Clone();
            copies[source] = arrayCopy;
            if (!IsPlain(type.GetElementType()!) && array.Rank == 1)
            {
                var offset = array.GetLowerBound(0);
                for (var i = 0; i < array.Length; i++)
                    arrayCopy.SetValue(Copy(array.GetValue(offset + i), copies), offset + i);
            }

            return arrayCopy;
        }

        var copy = ShallowCopy.Invoke(source, null)!;
        if (!type.IsValueType) copies[source] = copy;
        foreach (var field in Fields.GetOrAdd(type, FindFields))
            field.SetValue(copy, Copy(field.GetValue(source), copies));
        return copy;
    }

    private static bool IsShared(object source, Type type)
        => IsPlain(type) || source is Delegate or MemberInfo or CultureInfo or TimeZoneInfo or Uri or IEqualityComparer || IsComparer(type);

    private static bool IsComparer(Type type)
        => type.GetInterfaces().Any(i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IEqualityComparer<>) || i.GetGenericTypeDefinition() == typeof(IComparer<>)));

    // 참조를 담지 않는 값과 불변 형식은 얕은 복사로 충분하다
    private static bool IsPlain(Type type)
        => type.IsPrimitive || type.IsEnum || type.IsPointer || type == typeof(string) || type == typeof(decimal)
           || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly) || type == typeof(TimeOnly)
           || type == typeof(TimeSpan) || type == typeof(Guid);

    private static FieldInfo[] FindFields(Type type)
    {
        var fields = new List<FieldInfo>();
        for (var t = type; t is not null; t = t.BaseType)
            fields.AddRange(t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(f => !IsPlain(Nullable.GetUnderlyingType(f.FieldType) ?? f.FieldType)));
        return fields.ToArray();
    }
}
