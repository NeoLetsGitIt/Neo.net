namespace Neo.Heroes.Contracts;

public sealed record ComicDto(int Id, string Name);

public sealed record HeroDto(
    int Id,
    string HeroName,
    string FirstName,
    string LastName,
    int ComicId,
    string? ComicName,
    DateTime CreatedAtUtc,
    string? CreatedBy);

/// <summary>생성/수정 공용 요청 (폼 바인딩을 위해 클래스 + set).</summary>
public sealed class SaveHeroRequest
{
    public string HeroName { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public int ComicId { get; set; }

    public static SaveHeroRequest From(HeroDto hero) => new()
    {
        HeroName = hero.HeroName,
        FirstName = hero.FirstName,
        LastName = hero.LastName,
        ComicId = hero.ComicId,
    };
}

public static class HeroRoutes
{
    public const string Heroes = "api/heroes";
    public const string Comics = "api/heroes/comics";

    public static string Hero(int id) => $"api/heroes/{id}";
}
