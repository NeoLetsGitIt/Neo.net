using Microsoft.Extensions.DependencyInjection;
using Neo.Business;
using Neo.Core.Localization;

namespace Neo.WideWorldImporters.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddWideWorldImportersApplication(this IServiceCollection services)
    {
        NeoText.AddEmbedded(typeof(DependencyInjection).Assembly); // 서비스 메시지 카탈로그 (ko, en)
        return services.AddNeoBusiness(typeof(DependencyInjection).Assembly);
    }
}
