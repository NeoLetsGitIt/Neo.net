using Microsoft.Extensions.DependencyInjection;
using Neo.App;
using Neo.App.Account;
using Neo.Core.Localization;
using Neo.Heroes.App.Api;
using Neo.Heroes.App.ViewModels;
using Neo.Network.Http;

namespace Neo.Heroes.App;

public static class HeroesAppServiceCollectionExtensions
{
    /// <summary>
    /// Heroes 앱 공통 서비스(API 클라이언트, ViewModel, 세션, 설정, 화면 문구)를 등록한다.
    /// INavigationService / IDialogService / IExternalAuthenticator 는 UI 프로젝트(MAUI 등)가 등록한다.
    /// </summary>
    public static IServiceCollection AddHeroesApp(this IServiceCollection services, Action<HeroesAppOptions> configure, string settingsFilePath)
    {
        var options = new HeroesAppOptions();
        configure(options);
        services.AddSingleton(options);

        NeoText.AddEmbedded(typeof(HeroesAppServiceCollectionExtensions).Assembly); // 앱 문구 (ko, en)
        services.AddNeoApp(settingsFilePath);

        // 로그인 (회원 API 클라이언트 + LoginViewModel) — Neo.App.Account
        services.AddNeoAppAccount(options.ApiBaseAddress, o =>
        {
            o.HomeRoute = AppRoutes.Heroes;
            o.MobileRedirectUri = options.MobileRedirectUri;
        });
        services.AddNeoApiClient<HeroesApiClient>(o =>
        {
            o.BaseAddress = options.ApiBaseAddress;
            o.UseBearerToken = true;
        });

        services.AddTransient<HeroListViewModel>();
        services.AddTransient<HeroDetailViewModel>();
        return services;
    }
}
