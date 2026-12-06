using Neo.App.Mvvm;

namespace Neo.Maui;

public static class NeoMauiServiceCollectionExtensions
{
    /// <summary>
    /// Neo.App 추상화의 MAUI 구현(Shell 내비게이션, 대화상자, 소셜 로그인)과 로그인 화면을 등록한다.
    /// LoginViewModel 은 Neo.App 의 AddNeoAppAccount 가 등록한다. AppShell 에 Route="login" 으로 LoginPage 를 둔다.
    /// </summary>
    public static IServiceCollection AddNeoMaui(this IServiceCollection services)
    {
        services.AddSingleton<INavigationService, ShellNavigationService>();
        services.AddSingleton<IDialogService, MauiDialogService>();
        services.AddSingleton<IExternalAuthenticator, MauiExternalAuthenticator>();
        services.AddTransient<LoginPage>();
        return services;
    }
}
