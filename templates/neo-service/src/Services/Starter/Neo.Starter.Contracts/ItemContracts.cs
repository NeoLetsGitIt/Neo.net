namespace Neo.Starter.Contracts;

public sealed record ItemDto(int Id, string Name, string Description, DateTime CreatedAtUtc, string? CreatedBy);

/// <summary>생성/수정 공용 요청 (폼 바인딩을 위해 클래스 + set).</summary>
public sealed class SaveItemRequest
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

public static class ItemRoutes
{
    public const string Items = "api/items";

    public static string Item(int id) => $"api/items/{id}";
}
