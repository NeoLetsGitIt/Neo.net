using Neo.App.Mvvm;
using Neo.Core.Localization;

namespace Neo.Maui;

/// <summary>Neo.App 의 INavigationService 를 MAUI Shell 로 구현한다.</summary>
public sealed class ShellNavigationService : INavigationService
{
    public Task NavigateToAsync(string route, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        var query = parameters?
            .Where(p => p.Value is not null)
            .ToDictionary(p => p.Key, p => (object)p.Value!) ?? new Dictionary<string, object>();
        return Shell.Current.GoToAsync(route, query);
    }

    public Task GoBackAsync() => Shell.Current.GoToAsync("..");
}

/// <summary>Neo.App 의 IDialogService 를 MAUI 대화상자로 구현한다.</summary>
public sealed class MauiDialogService : IDialogService
{
    private static Page CurrentPage => Shell.Current?.CurrentPage
        ?? Application.Current?.Windows.FirstOrDefault()?.Page
        ?? throw new InvalidOperationException("표시할 화면이 없습니다.");

    public Task AlertAsync(string title, string message, string ok = "확인")
        => MainThread.InvokeOnMainThreadAsync(() => CurrentPage.DisplayAlertAsync(title, message, NeoText.Get("neo.dialog.ok")));

    public Task<bool> ConfirmAsync(string title, string message, string ok = "확인", string cancel = "취소")
        => MainThread.InvokeOnMainThreadAsync(() => CurrentPage.DisplayAlertAsync(title, message, ok, cancel));

    public Task ToastAsync(string message) => AlertAsync(NeoText.Get("neo.dialog.notice"), message);
}

/// <summary>
/// 소셜 로그인: 시스템 브라우저(Android Custom Tabs / iOS ASWebAuthenticationSession)를 열고
/// 서버가 앱 주소(NeoAppAccountOptions.MobileRedirectUri#...)로 돌려준 값을 받는다.
/// MAUI 의 WebAuthenticator 는 Windows 를 지원하지 않으므로 Windows 에서는 버튼을 숨긴다.
/// </summary>
public sealed class MauiExternalAuthenticator : IExternalAuthenticator
{
    public bool IsSupported => DeviceInfo.Platform != DevicePlatform.WinUI;

    public async Task<IReadOnlyDictionary<string, string>?> AuthenticateAsync(Uri startUrl, Uri callbackUrl, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions
            {
                Url = startUrl,
                CallbackUrl = callbackUrl,
                PrefersEphemeralWebBrowserSession = true, // 기기 브라우저의 다른 로그인 쿠키와 섞이지 않게
            });
            return result.Properties;
        }
        catch (TaskCanceledException)
        {
            return null; // 사용자가 브라우저를 닫음
        }
    }
}
