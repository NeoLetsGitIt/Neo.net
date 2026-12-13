namespace Neo.AdventureWorks.App.ViewModels;

/// <summary>앱 설정 (서버 주소, 소셜 로그인 후 돌아올 앱 주소).</summary>
public sealed class AdventureWorksAppOptions
{
    public string ApiBaseAddress { get; set; } = "http://localhost:5210/";

    /// <summary>서버 Neo:Identity:MobileRedirectUris 에 같은 값이 있어야 한다. Android 는 WebAuthenticatorCallbackActivity 의 스킴과 일치.</summary>
    public string MobileRedirectUri { get; set; } = "neoadventureworks://auth";
}

/// <summary>앱 화면 경로 (MAUI Shell 라우트와 일치).</summary>
public static class AppRoutes
{
    public const string Login = "//login";
    public const string Products = "//products";
    public const string ProductDetail = "product";
}
