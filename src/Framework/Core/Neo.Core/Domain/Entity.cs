using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Neo.Core.Exceptions;

namespace Neo.Core.Domain;

public interface IEntity
{
}

public interface IEntity<TKey> : IEntity where TKey : notnull
{
    TKey Id { get; }
}

/// <summary>식별자(Id)를 가진 도메인 엔터티의 기반 클래스.</summary>
public abstract class Entity<TKey> : IEntity<TKey> where TKey : notnull
{
    protected Entity()
    {
    }

    protected Entity(TKey id)
    {
        Id = id;
    }

    public TKey Id { get; protected set; } = default!;

    /// <summary>아직 저장되지 않아 키가 할당되지 않은 상태인지.</summary>
    public bool IsTransient() => EqualityComparer<TKey>.Default.Equals(Id, default!);

    /// <summary>비즈니스 규칙을 검사하고 위반 시 <see cref="BusinessRuleException"/> 을 던진다.</summary>
    protected static void CheckRule(IBusinessRule rule)
    {
        if (rule.IsBroken())
            throw new BusinessRuleException(rule.Message, rule.Code);
    }

    public override bool Equals(object? obj)
    {
        if (obj is not Entity<TKey> other) return false;
        if (ReferenceEquals(this, other)) return true;
        if (GetType() != other.GetType()) return false;
        if (IsTransient() || other.IsTransient()) return false;
        return EqualityComparer<TKey>.Default.Equals(Id, other.Id);
    }

    public override int GetHashCode() => IsTransient() ? base.GetHashCode() : HashCode.Combine(GetType(), Id);
}

/// <summary>도메인 이벤트를 발행할 수 있는 애그리거트 루트.</summary>
public abstract class AggregateRoot<TKey> : Entity<TKey>, IHasDomainEvents where TKey : notnull
{
    private readonly List<IDomainEvent> _domainEvents = new();

    protected AggregateRoot()
    {
    }

    protected AggregateRoot(TKey id) : base(id)
    {
    }

    [NotMapped]
    [JsonIgnore]
    [XmlIgnore]
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    protected void AddDomainEvent(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}
