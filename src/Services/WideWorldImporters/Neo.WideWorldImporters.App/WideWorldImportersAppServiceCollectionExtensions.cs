using Microsoft.Extensions.DependencyInjection;
using Neo.App;
using Neo.App.Account;
using Neo.Core.Localization;
using Neo.WideWorldImporters.App.Api;
using Neo.WideWorldImporters.App.ViewModels;
using Neo.Network.Http;

namespace Neo.WideWorldImporters.App;

public static class WideWorldImportersAppServiceCollectionExtensions
{
    /// <summary>
    /// WideWorldImporters 앱 공통 서비스(API 클라이언트, ViewModel, 세션, 설정, 화면 문구)를 등록한다.
    /// INavigationService / IDialogService / IExternalAuthenticator 는 UI 프로젝트(MAUI 등)가 등록한다.
    /// </summary>
    public static IServiceCollection AddWideWorldImportersApp(this IServiceCollection services, Action<WideWorldImportersAppOptions> configure, string settingsFilePath)
    {
        var options = new WideWorldImportersAppOptions();
        configure(options);
        services.AddSingleton(options);

        NeoText.AddEmbedded(typeof(WideWorldImportersAppServiceCollectionExtensions).Assembly); // 앱 문구 (ko, en)
        services.AddNeoApp(settingsFilePath);

        // 로그인 (회원 API 클라이언트 + LoginViewModel) — Neo.App.Account
        services.AddNeoAppAccount(options.ApiBaseAddress, o =>
        {
            o.HomeRoute = AppRoutes.StockItems;
            o.MobileRedirectUri = options.MobileRedirectUri;
        });
        services.AddNeoApiClient<StockItemsApiClient>(o =>
        {
            o.BaseAddress = options.ApiBaseAddress;
            o.UseBearerToken = true;
        });

        services.AddTransient<StockItemListViewModel>();
        services.AddTransient<StockItemDetailViewModel>();
        return services;
    }
}
