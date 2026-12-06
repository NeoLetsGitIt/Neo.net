using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Localization;

namespace Neo.Identity.Blazor;

/// <summary>
/// 회원 화면 묶음 (/account/login, /account/register, /account/manage …). 앱에 붙이는 곳은 세 군데다:
/// <code>
/// // Program.cs
/// builder.Services.AddNeoAccountPages();
/// app.MapRazorComponents&lt;App&gt;().AddInteractiveServerRenderMode().AddNeoAccountPages();
///
/// // Routes.razor
/// &lt;Router AppAssembly="typeof(Program).Assembly" AdditionalAssemblies="NeoAccountPages.Assemblies"&gt;
///     … &lt;NotAuthorized&gt;&lt;NeoRedirectToLogin /&gt;&lt;/NotAuthorized&gt; …
/// </code>
/// 페이지는 앱의 기본 레이아웃(AuthorizeRouteView DefaultLayout)으로 그려지고 Bootstrap 클래스를 쓴다.
/// 문구 키는 "neo.account.*" — 서비스 카탈로그(Resources/*.json)에 같은 키를 넣으면 바꿀 수 있다.
/// 주소는 NeoIdentityOptions 의 기본 경로(/account/…)와 같다. 경로를 바꾸려면 이 묶음 대신 앱이 직접 페이지를 둔다.
/// </summary>
public sealed class NeoAccountPages
{
    private NeoAccountPages() { }

    /// <summary>Router 의 AdditionalAssemblies 에 넣는 값.</summary>
    public static IReadOnlyList<Assembly> Assemblies { get; } = [typeof(NeoAccountPages).Assembly];
}

public static class NeoAccountPagesExtensions
{
    /// <summary>회원 화면 문구(ko, en)를 등록한다. 서비스 카탈로그의 같은 키는 덮어쓰지 않는다.</summary>
    public static IServiceCollection AddNeoAccountPages(this IServiceCollection services)
    {
        NeoText.AddEmbedded(typeof(NeoAccountPages).Assembly, overwrite: false);
        return services;
    }

    /// <summary>회원 화면 페이지를 라우팅에 넣는다 (MapRazorComponents 뒤에).</summary>
    public static RazorComponentsEndpointConventionBuilder AddNeoAccountPages(this RazorComponentsEndpointConventionBuilder builder)
        => builder.AddAdditionalAssemblies([.. NeoAccountPages.Assemblies]);
}
