using Neo.Core;
using Neo.Core.Domain;

namespace Neo.Starter.Domain;

/// <summary>
/// 예시 애그리거트. 템플릿이 만든 출발점이므로 서비스의 실제 개념(주문, 상품 …)으로 이름과 속성을 바꾼다.
/// 감사 필드(누가·언제)와 소프트 삭제는 EF 인터셉터가 자동으로 채운다.
/// </summary>
public sealed class Item : AggregateRoot<int>, IAuditable, ISoftDeletable
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;

    private Item()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedBy { get; set; }

    public static Item Create(string name, string description)
    {
        var item = new Item();
        item.Update(name, description);
        return item;
    }

    public void Update(string name, string description)
    {
        Name = Guard.NotNullOrWhiteSpace(name).Trim();
        Description = description?.Trim() ?? string.Empty;
    }
}
