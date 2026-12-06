using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Business.Events;
using Neo.Business.Messaging;
using Neo.Business.Services;
using Neo.Business.Validation;
using Neo.Core.DependencyInjection;
using Neo.Core.Domain;

namespace Neo.Business;

public static class BusinessServiceCollectionExtensions
{
    /// <summary>
    /// 비즈니스 계층 기반 서비스를 등록하고, 지정한 어셈블리에서 다음을 자동 등록한다.
    /// - IRequestHandler (ICommandHandler / IQueryHandler)
    /// - IValidator&lt;T&gt;
    /// - IDomainEventHandler&lt;T&gt;
    /// - ITransientDependency / IScopedDependency / ISingletonDependency 구현 클래스 (애플리케이션 서비스 등)
    /// </summary>
    public static IServiceCollection AddNeoBusiness(this IServiceCollection services, params Assembly[] assemblies)
    {
        services.AddNeoCore();
        services.TryAddScoped<IAppServiceContext, AppServiceContext>();
        services.TryAddScoped<IValidationService, ValidationService>();
        services.TryAddScoped<IDispatcher, Dispatcher>();
        services.TryAddScoped<IDomainEventDispatcher, DomainEventDispatcher>();

        // 파이프라인: Logging → Validation → Handler
        services.TryAddEnumerable(ServiceDescriptor.Scoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>)));
        services.TryAddEnumerable(ServiceDescriptor.Scoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>)));

        var openTypes = new[] { typeof(IRequestHandler<,>), typeof(IValidator<>), typeof(IDomainEventHandler<>) };

        foreach (var type in assemblies.Distinct().SelectMany(a => a.GetTypes()))
        {
            if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition) continue;

            foreach (var serviceType in type.GetInterfaces().Where(i => i.IsGenericType && openTypes.Contains(i.GetGenericTypeDefinition())))
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(serviceType, type));
            }
        }

        services.AddNeoDependencies(assemblies);
        return services;
    }
}
