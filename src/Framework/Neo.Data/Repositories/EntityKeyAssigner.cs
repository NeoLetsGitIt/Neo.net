using System.Reflection;
using Neo.Core.Domain;
using Neo.Utilities.Identifiers;

namespace Neo.Data.Repositories;

/// <summary>DB 가 키를 생성하지 않는 저장소(메모리/파일)에서 비어 있는 키를 채운다.</summary>
public static class EntityKeyAssigner
{
    public static void EnsureKey<TEntity, TKey>(TEntity entity, IEnumerable<TEntity> existing)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (!EqualityComparer<TKey>.Default.Equals(entity.Id, default!)) return;

        object? key = typeof(TKey) switch
        {
            var t when t == typeof(Guid) => IdGenerator.NewSequentialGuid(),
            var t when t == typeof(int) => existing.Select(e => (int)(object)e.Id).DefaultIfEmpty(0).Max() + 1,
            var t when t == typeof(long) => existing.Select(e => (long)(object)e.Id).DefaultIfEmpty(0L).Max() + 1,
            var t when t == typeof(string) => IdGenerator.NewShortId(),
            _ => null,
        };

        if (key is null)
            throw new InvalidOperationException($"{typeof(TKey).Name} 타입 키는 자동 생성할 수 없습니다. Id 를 직접 지정하세요.");

        var property = typeof(TEntity).GetProperty(nameof(IEntity<TKey>.Id), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property?.GetSetMethod(nonPublic: true) is null)
            throw new InvalidOperationException($"{typeof(TEntity).Name}.Id 에 setter 가 없어 키를 할당할 수 없습니다.");

        property.SetValue(entity, key);
    }
}
