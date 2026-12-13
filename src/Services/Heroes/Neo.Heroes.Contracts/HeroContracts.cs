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

/// <summary>실시간 알림 (SignalR 허브 — 게임·앱 클라이언트가 Neo.Client.Realtime 으로 구독).</summary>
public static class HeroesRealtime
{
    /// <summary>허브 경로 (로그인 필요).</summary>
    public const string HubPath = "/hubs/heroes";

    /// <summary>새 영웅이 등록됐다. 인자: <see cref="HeroRegisteredMessage"/>.</summary>
    public const string HeroRegistered = "heroes.registered";
}

/// <summary><see cref="HeroesRealtime.HeroRegistered"/> 메시지.</summary>
public sealed record HeroRegisteredMessage(string HeroName, int ComicId, string? RegisteredBy);
