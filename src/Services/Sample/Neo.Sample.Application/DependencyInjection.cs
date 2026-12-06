using Microsoft.Extensions.DependencyInjection;
using Neo.Business;
using Neo.Core.Localization;

namespace Neo.Sample.Application;

public static class DependencyInjection
{
    /// <summary>이 어셈블리의 서비스/핸들러/검증기/이벤트 처리기를 모두 등록한다.</summary>
    public static IServiceCollection AddSampleApplication(this IServiceCollection services)
    {
        NeoText.AddEmbedded(typeof(DependencyInjection).Assembly); // 서비스 메시지 카탈로그 (ko, en)
        return services.AddNeoBusiness(typeof(DependencyInjection).Assembly);
    }
}
