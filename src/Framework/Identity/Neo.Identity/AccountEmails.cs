using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Http;
using Neo.Core.Localization;
using Neo.Identity.Contracts;
using Neo.Infrastructure.Notifications;

namespace Neo.Identity;

/// <summary>회원 관련 메일 본문 (요청 언어로 작성). 서비스별 디자인이 필요하면 구현을 교체한다 (DI 에 먼저 등록).</summary>
public interface IAccountEmailTemplates
{
    EmailMessage ConfirmEmail(string email, string? displayName, string link);

    EmailMessage ResetPassword(string email, string? displayName, string link);
}

public sealed class DefaultAccountEmailTemplates : IAccountEmailTemplates
{
    private readonly NeoIdentityOptions _options;

    public DefaultAccountEmailTemplates(NeoIdentityOptions options) => _options = options;

    public EmailMessage ConfirmEmail(string email, string? displayName, string link)
        => Build(email, displayName, "email.confirm", link, _options.ServiceName);

    public EmailMessage ResetPassword(string email, string? displayName, string link)
        => Build(email, displayName, "email.reset", link, _options.ServiceName);

    private static EmailMessage Build(string to, string? displayName, string prefix, string link, string serviceName)
    {
        var subject = NeoText.Get(prefix + ".subject", serviceName);
        var greeting = NeoText.Get("email.greeting", displayName ?? NeoText.Get("email.default_name"));
        return new EmailMessage(new[] { to }, subject,
            $"""
            <div style="font-family:sans-serif;max-width:480px">
              <p>{Html(greeting)}</p>
              <p>{Html(NeoText.Get(prefix + ".intro", serviceName))}</p>
              <p><a href="{Html(link)}" style="display:inline-block;padding:10px 18px;background:#0d6efd;color:#fff;border-radius:6px;text-decoration:none">{Html(NeoText.Get(prefix + ".button"))}</a></p>
              <p style="color:#6c757d;font-size:12px">{Html(NeoText.Get("email.fallback_link"))}<br>{Html(link)}</p>
              <p style="color:#6c757d;font-size:12px">{Html(NeoText.Get(prefix + ".footer"))}</p>
            </div>
            """);
    }

    private static string Html(string value) => HtmlEncoder.Default.Encode(value);
}

/// <summary>메일 링크의 절대 주소를 만든다 (설정의 PublicBaseUrl 우선, 없으면 현재 요청 주소).</summary>
public sealed class AccountLinkBuilder
{
    private readonly NeoIdentityOptions _options;
    private readonly IHttpContextAccessor _http;

    public AccountLinkBuilder(NeoIdentityOptions options, IHttpContextAccessor http)
    {
        _options = options;
        _http = http;
    }

    public string ConfirmEmail(string userId, string code)
        => $"{BaseUrl()}/{AccountRoutes.ConfirmEmailPage}?userId={Uri.EscapeDataString(userId)}&code={Uri.EscapeDataString(code)}";

    public string ResetPassword(string email, string code)
        => $"{BaseUrl()}/{AccountRoutes.ResetPasswordPage}?email={Uri.EscapeDataString(email)}&code={Uri.EscapeDataString(code)}";

    private string BaseUrl()
    {
        if (!string.IsNullOrWhiteSpace(_options.PublicBaseUrl)) return _options.PublicBaseUrl.TrimEnd('/');

        var request = _http.HttpContext?.Request
                      ?? throw new InvalidOperationException("메일 링크를 만들 수 없습니다. Neo:Identity:PublicBaseUrl 을 설정하세요.");
        return $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
    }
}
