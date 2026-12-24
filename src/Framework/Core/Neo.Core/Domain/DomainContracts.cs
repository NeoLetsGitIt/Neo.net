namespace Neo.Core.Domain;

/// <summary>생성/수정 감사 정보를 자동으로 기록할 엔터티.</summary>
public interface IAuditable
{
    DateTime CreatedAtUtc { get; set; }
    string? CreatedBy { get; set; }
    DateTime? UpdatedAtUtc { get; set; }
    string? UpdatedBy { get; set; }
}

/// <summary>삭제 시 실제 삭제 대신 IsDeleted 로 표시하는 엔터티. 조회 시 자동으로 제외된다.</summary>
public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
    DateTime? DeletedAtUtc { get; set; }
    string? DeletedBy { get; set; }
}

/// <summary>도메인 이벤트. 애그리거트 상태 변경 후 저장 시점에 디스패치된다.</summary>
public interface IDomainEvent
{
    DateTime OccurredAtUtc { get; }
}

public abstract record DomainEvent : IDomainEvent
{
    public DateTime OccurredAtUtc { get; init; } = DateTime.UtcNow;
}

public interface IHasDomainEvents
{
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
}

/// <summary>도메인 이벤트 발행기. 구현은 Neo.Business 에 있다.</summary>
public interface IDomainEventDispatcher
{
    Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default);
}

/// <summary>엔터티가 지켜야 하는 비즈니스 규칙.</summary>
public interface IBusinessRule
{
    string Code { get; }
    string Message { get; }
    bool IsBroken();
}
