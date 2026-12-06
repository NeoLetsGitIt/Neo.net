using Microsoft.Extensions.DependencyInjection;
using Neo.App;
using Neo.App.Account;
using Neo.Core.Localization;
using Neo.AdventureWorks.App.Api;
using Neo.AdventureWorks.App.ViewModels;
using Neo.Network.Http;

namespace Neo.AdventureWorks.App;

public static class AdventureWorksAppServiceCollectionExtensions
{
    /// <summary>
    /// AdventureWorks 앱 공통 서비스(API 클라이언트, ViewModel, 세션, 설정, 화면 문구)를 등록한다.
    /// INavigationService / IDialogService / IExternalAuthenticator 는 UI 프로젝트(MAUI 등)가 등록한다.
    /// </summary>
    public static IServiceCollection AddAdventureWorksApp(this IServiceCollection services, Action<AdventureWorksAppOptions> configure, string settingsFilePath)
    {
        var options = new AdventureWorksAppOptions();
        configure(options);
        services.AddSingleton(options);

        NeoText.AddEmbedded(typeof(AdventureWorksAppServiceCollectionExtensions).Assembly); // 앱 문구 (ko, en)
        services.AddNeoApp(settingsFilePath);

        // 로그인 (회원 API 클라이언트 + LoginViewModel) — Neo.App.Account
        services.AddNeoAppAccount(options.ApiBaseAddress, o =>
        {
            o.HomeRoute = AppRoutes.Products;
            o.MobileRedirectUri = options.MobileRedirectUri;
        });
        services.AddNeoApiClient<ProductsApiClient>(o =>
        {
            o.BaseAddress = options.ApiBaseAddress;
            o.UseBearerToken = true;
        });

        services.AddTransient<ProductListViewModel>();
        services.AddTransient<ProductDetailViewModel>();
        return services;
    }
}
