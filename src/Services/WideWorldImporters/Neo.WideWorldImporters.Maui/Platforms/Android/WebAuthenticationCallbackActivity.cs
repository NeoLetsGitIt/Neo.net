using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Neo.WideWorldImporters.Maui;

/// <summary>
/// 소셜 로그인 후 브라우저가 neowideworldimporters://auth 로 돌아오면 이 액티비티가 받아 WebAuthenticator 로 넘긴다.
/// 스킴/호스트는 MauiProgram.MobileRedirectUri 와 서버 Neo:Identity:MobileRedirectUris 와 같아야 한다.
/// </summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "neowideworldimporters",
    DataHost = "auth")]
public class WebAuthenticationCallbackActivity : WebAuthenticatorCallbackActivity
{
}
