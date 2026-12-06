using Neo.Core;
using Neo.Core.Domain;
using Neo.Core.Localization;

namespace Neo.Heroes.Domain;

/// <summary>출판사 (참조 데이터).</summary>
public sealed class Comic : Entity<int>
{
    public const int NameMaxLength = 100;

    private Comic()
    {
    }

    public Comic(int id, string name) : base(id)
    {
        Name = Guard.NotNullOrWhiteSpace(name);
    }

    public string Name { get; private set; } = string.Empty;
}

/// <summary>히어로 애그리거트.</summary>
public sealed class Hero : AggregateRoot<int>, IAuditable, ISoftDeletable
{
    public const int NameMaxLength = 100;

    private Hero()
    {
    }

    public string FirstName { get; private set; } = string.Empty;
    public string LastName { get; private set; } = string.Empty;
    public string HeroName { get; private set; } = string.Empty;
    public int ComicId { get; private set; }

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedBy { get; set; }

    public string FullName => $"{FirstName} {LastName}".Trim();

    public static Hero Create(string heroName, string firstName, string lastName, int comicId)
    {
        var hero = new Hero();
        hero.Apply(heroName, firstName, lastName, comicId);
        hero.AddDomainEvent(new HeroCreated(hero.HeroName, comicId));
        return hero;
    }

    public void Update(string heroName, string firstName, string lastName, int comicId)
        => Apply(heroName, firstName, lastName, comicId);

    private void Apply(string heroName, string firstName, string lastName, int comicId)
    {
        CheckRule(new ComicMustBeSelectedRule(comicId));
        HeroName = Guard.NotNullOrWhiteSpace(heroName).Trim();
        FirstName = firstName?.Trim() ?? string.Empty;
        LastName = lastName?.Trim() ?? string.Empty;
        ComicId = comicId;
    }
}

/// <summary>히어로 등록 (Id 는 저장 시 DB 가 부여하므로 이름으로 식별).</summary>
public sealed record HeroCreated(string HeroName, int ComicId) : DomainEvent;

public sealed class ComicMustBeSelectedRule : IBusinessRule
{
    private readonly int _comicId;

    public ComicMustBeSelectedRule(int comicId) => _comicId = comicId;

    public string Code => "hero.comic_required";
    public string Message => NeoText.Get("hero.comic_required");
    public bool IsBroken() => _comicId <= 0;
}
