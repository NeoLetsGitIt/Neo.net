using Foundation;

namespace Neo.WideWorldImporters.Maui;

/// <summary>
/// Mac Catalyst 진입점. 소셜 로그인 콜백(neowideworldimporters://auth)은 ASWebAuthenticationSession 이 직접 받으므로
/// OpenUrl 재정의가 필요 없다 (Info.plist 의 CFBundleURLTypes 만 있으면 된다).
/// </summary>
[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
