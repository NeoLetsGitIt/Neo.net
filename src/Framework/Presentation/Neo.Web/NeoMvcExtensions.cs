using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Neo.Web;

public static class NeoMvcExtensions
{
    /// <summary>MVC 화면 + API 컨트롤러를 Neo 표준 옵션으로 등록한다.</summary>
    public static IMvcBuilder AddNeoControllersWithViews(this IServiceCollection services, Action<MvcOptions>? configure = null)
        => services.AddControllersWithViews(options =>
        {
            ApplyDefaults(options);
            configure?.Invoke(options);
        });

    /// <summary>API 전용 서비스용.</summary>
    public static IMvcBuilder AddNeoControllers(this IServiceCollection services, Action<MvcOptions>? configure = null)
        => services.AddControllers(options =>
        {
            ApplyDefaults(options);
            configure?.Invoke(options);
        });

    private static void ApplyDefaults(MvcOptions options)
    {
        // 입력 검증은 서비스 계층의 IValidator 가 단일 기준이다.
        // non-nullable string 에 암묵적 [Required] 를 붙이면 검증 메시지가 이중으로 나오므로 끈다.
        options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    }
}
