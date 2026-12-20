using Microsoft.Extensions.DependencyInjection;
using Neo.Business;
using Neo.Core.Localization;

namespace Neo.Starter.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddStarterApplication(this IServiceCollection services)
    {
        NeoText.AddEmbedded(typeof(DependencyInjection).Assembly); // 서비스 메시지 카탈로그 (ko, en)
#if (useModel)
        services.AddStarterGeneratedApplication();   // model/Starter 에서 생성한 서비스 (Generated/)
#endif
#if (useModel && useSample)
        services.AddScoped<IStarterActions, StarterActions>();   // model/Starter 의 액션 구현
#endif
        return services.AddNeoBusiness(typeof(DependencyInjection).Assembly);
    }
}
