using System.Globalization;
using System.Net.Http.Headers;

namespace Neo.Network.Http;

/// <summary>
/// 현재 UI 문화권을 Accept-Language 로 보낸다. 서버(Neo.Web)가 같은 언어로 오류·검증 메시지를 돌려준다.
/// </summary>
public sealed class AcceptLanguageHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var culture = CultureInfo.CurrentUICulture;
        if (request.Headers.AcceptLanguage.Count == 0 && !string.IsNullOrEmpty(culture.Name))
        {
            request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(culture.Name));
            if (!string.IsNullOrEmpty(culture.Parent.Name) && culture.Parent.Name != culture.Name)
                request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(culture.Parent.Name, 0.9));
        }

        return base.SendAsync(request, cancellationToken);
    }
}
