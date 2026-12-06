using Microsoft.Extensions.Logging;
using Neo.Business.Validation;
using Neo.Core.Abstractions;
using Neo.Core.Exceptions;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Data.Repositories;

namespace Neo.Business.Services;

/// <summary>
/// 애플리케이션 서비스가 공통으로 필요로 하는 의존성 묶음.
/// 생성자 매개변수가 늘어나는 것을 막고, 공통 의존성 추가 시 모든 서비스를 고치지 않아도 되게 한다.
/// </summary>
public interface IAppServiceContext
{
    IUnitOfWork UnitOfWork { get; }
    IValidationService Validation { get; }
    IClock Clock { get; }
    ICurrentUser CurrentUser { get; }
    ILoggerFactory LoggerFactory { get; }
}

public sealed class AppServiceContext : IAppServiceContext
{
    public AppServiceContext(IUnitOfWork unitOfWork, IValidationService validation, IClock clock, ICurrentUser currentUser, ILoggerFactory loggerFactory)
    {
        UnitOfWork = unitOfWork;
        Validation = validation;
        Clock = clock;
        CurrentUser = currentUser;
        LoggerFactory = loggerFactory;
    }

    public IUnitOfWork UnitOfWork { get; }
    public IValidationService Validation { get; }
    public IClock Clock { get; }
    public ICurrentUser CurrentUser { get; }
    public ILoggerFactory LoggerFactory { get; }
}

/// <summary>
/// 모든 애플리케이션(유스케이스) 서비스의 기반 클래스.
/// 검증 → 도메인 로직 → 저장 흐름과 예외의 Result 변환을 표준화한다.
/// </summary>
public abstract class ApplicationServiceBase
{
    protected ApplicationServiceBase(IAppServiceContext context)
    {
        Context = context;
        Logger = context.LoggerFactory.CreateLogger(GetType());
    }

    protected IAppServiceContext Context { get; }

    protected ILogger Logger { get; }

    protected IUnitOfWork UnitOfWork => Context.UnitOfWork;

    protected ICurrentUser CurrentUser => Context.CurrentUser;

    protected IClock Clock => Context.Clock;

    protected Result Validate<T>(T input) => Context.Validation.Validate(input).ToResult();

    protected Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => UnitOfWork.SaveChangesAsync(cancellationToken);

    /// <summary>
    /// 작업을 실행하고 NeoException(규칙 위반, 미존재 등)을 실패 Result 로 변환한다.
    /// 예상하지 못한 예외는 그대로 던져 전역 예외 처리기가 처리하게 한다.
    /// </summary>
    protected async Task<Result<T>> ExecuteAsync<T>(Func<Task<Result<T>>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (NeoException ex)
        {
            Logger.LogInformation("요청이 거부되었습니다: {Code} {Message}", ex.Code, ex.Message);
            return Result.Failure<T>(ex.ToError());
        }
    }

    /// <inheritdoc cref="ExecuteAsync{T}(Func{Task{Result{T}}})"/>
    protected async Task<Result> ExecuteAsync(Func<Task<Result>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (NeoException ex)
        {
            Logger.LogInformation("요청이 거부되었습니다: {Code} {Message}", ex.Code, ex.Message);
            return Result.Failure(ex.ToError());
        }
    }

    /// <summary>트랜잭션 안에서 실행하고 성공 시 커밋, 실패/예외 시 롤백한다.</summary>
    protected async Task<Result<T>> InTransactionAsync<T>(Func<Task<Result<T>>> action, CancellationToken cancellationToken = default)
    {
        await using var transaction = await UnitOfWork.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var result = await ExecuteAsync(action).ConfigureAwait(false);
        if (result.IsSuccess)
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        else
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    protected static Error NotFound<TEntity>(object id)
        => Error.NotFound($"{typeof(TEntity).Name.ToLowerInvariant()}.not_found", NeoText.Get("neo.error.not_found", typeof(TEntity).Name, id));
}
