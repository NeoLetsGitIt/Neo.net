using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Business.Validation;
using Neo.Core.Diagnostics;
using Neo.Core.Results;

namespace Neo.Business.Messaging;

public sealed class Dispatcher : IDispatcher
{
    private static readonly ConcurrentDictionary<(Type Request, Type Result), object> Wrappers = new();
    private readonly IServiceProvider _services;

    public Dispatcher(IServiceProvider services)
    {
        _services = services;
    }

    public async Task<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var wrapper = (RequestHandlerWrapper<TResult>)Wrappers.GetOrAdd(
            (request.GetType(), typeof(TResult)),
            key => Activator.CreateInstance(typeof(RequestHandlerWrapperImpl<,>).MakeGenericType(key.Request, key.Result))!);

        // OpenTelemetry 추적: 명령/조회마다 스팬 하나 (리스너가 없으면 비용 없음)
        using var activity = NeoDiagnostics.ActivitySource.StartActivity($"Dispatch {request.GetType().Name}");
        var result = await wrapper.HandleAsync(request, _services, cancellationToken).ConfigureAwait(false);
        if (activity is not null && result is Result { IsFailure: true } failure)
        {
            activity.SetStatus(ActivityStatusCode.Error, failure.Error.Message);
            activity.SetTag("neo.error.code", failure.Error.Code);
        }

        return result;
    }

    private abstract class RequestHandlerWrapper<TResult>
    {
        public abstract Task<TResult> HandleAsync(IRequest<TResult> request, IServiceProvider services, CancellationToken cancellationToken);
    }

    private sealed class RequestHandlerWrapperImpl<TRequest, TResult> : RequestHandlerWrapper<TResult>
        where TRequest : IRequest<TResult>
    {
        public override Task<TResult> HandleAsync(IRequest<TResult> request, IServiceProvider services, CancellationToken cancellationToken)
        {
            var typed = (TRequest)request;
            var handler = services.GetService<IRequestHandler<TRequest, TResult>>()
                          ?? throw new InvalidOperationException($"{typeof(TRequest).Name} 의 핸들러가 등록되지 않았습니다.");

            RequestHandlerDelegate<TResult> next = () => handler.HandleAsync(typed, cancellationToken);
            foreach (var behavior in services.GetServices<IPipelineBehavior<TRequest, TResult>>().Reverse())
            {
                var inner = next;
                next = () => behavior.HandleAsync(typed, inner, cancellationToken);
            }

            return next();
        }
    }
}

/// <summary>핸들러 실행 전에 요청을 검증한다. 실패 시 핸들러를 호출하지 않고 검증 오류 Result 를 반환한다.</summary>
public sealed class ValidationBehavior<TRequest, TResult> : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    private readonly IValidationService _validation;

    public ValidationBehavior(IValidationService validation)
    {
        _validation = validation;
    }

    public Task<TResult> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken)
    {
        var result = _validation.Validate(request);
        return result.IsValid ? next() : Task.FromResult(ResultFactory.Failure<TResult>(result.ToError()));
    }
}

/// <summary>요청 처리 시간과 실패를 기록한다.</summary>
public sealed class LoggingBehavior<TRequest, TResult> : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    private readonly ILogger<LoggingBehavior<TRequest, TResult>> _logger;

    public LoggingBehavior(ILogger<LoggingBehavior<TRequest, TResult>> logger)
    {
        _logger = logger;
    }

    public async Task<TResult> HandleAsync(TRequest request, RequestHandlerDelegate<TResult> next, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await next().ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        if (result is Result { IsFailure: true } failure)
            _logger.LogInformation("{Request} 실패 ({Elapsed:0.0}ms): {Code} {Message}", typeof(TRequest).Name, elapsed, failure.Error.Code, failure.Error.Message);
        else
            _logger.LogDebug("{Request} 처리 완료 ({Elapsed:0.0}ms)", typeof(TRequest).Name, elapsed);

        return result;
    }
}
