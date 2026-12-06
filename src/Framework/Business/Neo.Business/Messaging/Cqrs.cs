using Neo.Core.Results;

namespace Neo.Business.Messaging;

/// <summary>디스패처로 보낼 수 있는 요청. 반환 타입은 Result 또는 Result&lt;T&gt; 를 권장한다.</summary>
public interface IRequest<TResult>
{
}

/// <summary>상태를 변경하는 명령 (반환값 없음).</summary>
public interface ICommand : IRequest<Result>
{
}

/// <summary>상태를 변경하고 값을 반환하는 명령.</summary>
public interface ICommand<TValue> : IRequest<Result<TValue>>
{
}

/// <summary>상태를 변경하지 않는 조회.</summary>
public interface IQuery<TValue> : IRequest<Result<TValue>>
{
}

public interface IRequestHandler<in TRequest, TResult> where TRequest : IRequest<TResult>
{
    Task<TResult> HandleAsync(TRequest request, CancellationToken cancellationToken);
}

public interface ICommandHandler<in TCommand> : IRequestHandler<TCommand, Result> where TCommand : ICommand
{
}

public interface ICommandHandler<in TCommand, TValue> : IRequestHandler<TCommand, Result<TValue>> where TCommand : ICommand<TValue>
{
}

public interface IQueryHandler<in TQuery, TValue> : IRequestHandler<TQuery, Result<TValue>> where TQuery : IQuery<TValue>
{
}

public delegate Task<TResult> RequestHandlerDelegate<TResult>();

/// <summary>
/// 요청 처리 파이프라인 (검증, 로깅, 트랜잭션, 권한, 캐시 등 횡단 관심사).
/// 등록 순서대로 바깥에서 안쪽으로 실행된다.
/// </summary>
public interface IPipelineBehavior<in TRequest, TResult> where TRequest : IRequest<TResult>
{
    Task<TResult> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken);
}

/// <summary>요청을 해당 핸들러로 전달한다 (MediatR 스타일, 외부 의존성 없음).</summary>
public interface IDispatcher
{
    Task<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken cancellationToken = default);
}
