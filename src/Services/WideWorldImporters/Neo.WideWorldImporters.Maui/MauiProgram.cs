using System.Reflection;
using Microsoft.Extensions.Logging;
using Neo.WideWorldImporters.App;
using Neo.WideWorldImporters.Maui.Pages;
using Neo.Maui;

namespace Neo.WideWorldImporters.Maui;

public static class MauiProgram
{
    /// <summary>
    /// API 주소. 스토어 빌드는 -p:WideWorldImportersApiBaseAddress=https://... 로 넣은 값(어셈블리 메타데이터)을 쓴다.
    /// 없으면 개발용 주소: Android 에뮬레이터는 PC 의 localhost 를 10.0.2.2 로 접근한다.
    /// </summary>
    private static string ApiBaseAddress =>
        typeof(MauiProgram).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "WideWorldImportersApiBaseAddress")?.Value
        ?? (DeviceInfo.Platform == DevicePlatform.Android ? "http://10.0.2.2:5220/" : "http://localhost:5220/");

    /// <summary>소셜 로그인 후 돌아올 앱 주소. 서버 Neo:Identity:MobileRedirectUris, Android WebAuthenticationCallbackActivity 와 같아야 한다.</summary>
    public const string MobileRedirectUri = "neowideworldimporters://auth";

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        // 공통 로직 (API 클라이언트·ViewModel·세션·설정·문구) — Neo.WideWorldImporters.App. 문구는 기기 언어(ko/en)를 따른다.
        builder.Services.AddWideWorldImportersApp(o =>
        {
            o.ApiBaseAddress = ApiBaseAddress;
            o.MobileRedirectUri = MobileRedirectUri;
        }, Path.Combine(FileSystem.AppDataDirectory, "settings.json"));

        // 플랫폼 구현(Shell 내비게이션·대화상자·소셜 로그인) + 로그인 화면 — Neo.Maui
        builder.Services.AddNeoMaui();

        // 화면
        builder.Services.AddTransient<StockItemsPage>();
        builder.Services.AddTransient<StockItemDetailPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }
}
