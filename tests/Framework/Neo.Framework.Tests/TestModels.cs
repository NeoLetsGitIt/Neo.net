using Neo.Core.Domain;

namespace Neo.Framework.Tests;

/// <summary>도메인 스타일 엔터티: private setter, non-public 생성자, 도메인 이벤트.</summary>
public sealed class Item : AggregateRoot<Guid>, IAuditable, ISoftDeletable
{
    private Item()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public decimal Price { get; private set; }

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedBy { get; set; }

    public static Item Create(string name, decimal price)
    {
        var item = new Item { Id = Guid.NewGuid(), Name = name, Price = price };
        item.AddDomainEvent(new ItemCreated(item.Id));
        return item;
    }

    public void Rename(string name) => Name = name;
}

public sealed record ItemCreated(Guid ItemId) : DomainEvent;

/// <summary>정수 키 자동 증가 테스트용.</summary>
public sealed class Counter : Entity<int>
{
    public string Label { get; set; } = string.Empty;
}

/// <summary>XML 파일 저장소용 POCO (public get/set).</summary>
public sealed class Setting : IEntity<string>
{
    public string Id { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
