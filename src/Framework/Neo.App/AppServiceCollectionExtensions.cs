using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.App.Session;
using Neo.App.Settings;
using Neo.Core.DependencyInjection;
using Neo.Network.Http;

namespace Neo.App;

public static class AppServiceCollectionExtensions
{
    /// <summary>
    /// 앱 공통 서비스(인증 세션, 로컬 설정)를 등록한다.
    /// INavigationService / IDialogService 등 플랫폼 구현은 각 앱 프로젝트에서 등록한다.
    /// </summary>
    /// <param name="settingsFilePath">설정 파일 경로 (예: MAUI 의 FileSystem.AppDataDirectory + "/settings.json").</param>
    public static IServiceCollection AddNeoApp(this IServiceCollection services, string settingsFilePath)
    {
        services.AddNeoCore();
        services.TryAddSingleton<IAuthSession, AuthSession>();
        services.TryAddSingleton<ITokenProvider>(sp => sp.GetRequiredService<IAuthSession>());
        services.TryAddSingleton<ISettingsStore>(_ => new JsonFileSettingsStore(settingsFilePath));
        return services;
    }
}
