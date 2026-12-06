using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using Neo.Core.Localization;

namespace Neo.Web.Localization;

/// <summary>NeoText 카탈로그를 표준 IStringLocalizer 로 노출한다 (Razor/Blazor: @inject IStringLocalizer&lt;App&gt; T).</summary>
public sealed class NeoStringLocalizer : IStringLocalizer
{
    public LocalizedString this[string name]
    {
        get
        {
            var value = NeoText.Find(CultureInfo.CurrentUICulture, name);
            return new LocalizedString(name, value ?? name, resourceNotFound: value is null);
        }
    }

    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            var value = NeoText.Find(CultureInfo.CurrentUICulture, name);
            var text = string.Format(CultureInfo.CurrentCulture, value ?? name, arguments);
            return new LocalizedString(name, text, resourceNotFound: value is null);
        }
    }

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
        => NeoText.All(CultureInfo.CurrentUICulture).Select(kv => new LocalizedString(kv.Key, kv.Value));
}

/// <summary>모든 타입에 같은 카탈로그를 쓰는 팩터리 (키에 접두사로 영역을 나눈다: "heroes.title").</summary>
public sealed class NeoStringLocalizerFactory : IStringLocalizerFactory
{
    private static readonly NeoStringLocalizer Localizer = new();

    public IStringLocalizer Create(Type resourceSource) => Localizer;

    public IStringLocalizer Create(string baseName, string location) => Localizer;
}

public static class NeoLocalizationEndpoints
{
    public const string CultureRoute = "culture/{culture}";

    /// <summary>
    /// 언어 변경: GET /culture/en?returnUrl=/heroes → 문화권 쿠키를 설정하고 돌아간다 (1년 유지).
    /// </summary>
    public static IEndpointRouteBuilder MapNeoCultureSwitch(this IEndpointRouteBuilder endpoints, IReadOnlyCollection<string> supportedCultures)
    {
        endpoints.MapGet(CultureRoute, (string culture, string? returnUrl, HttpContext http) =>
        {
            if (!supportedCultures.Contains(culture, StringComparer.OrdinalIgnoreCase))
                return Results.BadRequest();

            http.Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, HttpOnly = true, SameSite = SameSiteMode.Lax });

            var target = !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\")
                ? returnUrl
                : "/";
            return Results.LocalRedirect(target);
        }).ExcludeFromDescription();

        return endpoints;
    }
}
