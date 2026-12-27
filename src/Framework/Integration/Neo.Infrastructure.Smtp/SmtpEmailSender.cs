using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using MimeKit;
using Neo.Infrastructure.Notifications;

namespace Neo.Infrastructure.Smtp;

public enum SmtpSecurity
{
    /// <summary>포트에 맞게 자동 (465: SSL, 그 외: STARTTLS 가능하면 사용).</summary>
    Auto,
    StartTls,
    SslOnConnect,
    /// <summary>암호화 없음 (로컬 개발용 메일 서버 전용: Mailpit, smtp4dev 등).</summary>
    None,
}

public sealed class SmtpOptions
{
    public const string SectionName = "Neo:Smtp";

    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 587;
    public SmtpSecurity Security { get; set; } = SmtpSecurity.Auto;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "no-reply@localhost";
    public string? FromName { get; set; }
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>MailKit 기반 SMTP 발송기 (System.Net.Mail.SmtpClient 는 Microsoft 가 신규 사용을 권장하지 않음).</summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private readonly SmtpOptions _options;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(SmtpOptions options, ILogger<SmtpEmailSender> logger)
    {
        _options = options;
        _logger = logger;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        using var mime = BuildMessage(message, _options);
        using var client = new SmtpClient { Timeout = _options.TimeoutSeconds * 1000 };

        await client.ConnectAsync(_options.Host, _options.Port, ToSocketOptions(_options.Security), cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(_options.UserName))
            await client.AuthenticateAsync(_options.UserName, _options.Password ?? string.Empty, cancellationToken).ConfigureAwait(false);

        await client.SendAsync(mime, cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("메일 발송: To={To} Subject={Subject}", string.Join(",", message.To), message.Subject);
    }

    public static MimeMessage BuildMessage(EmailMessage message, SmtpOptions options)
    {
        if (message.To.Count == 0) throw new ArgumentException("수신자가 없습니다.", nameof(message));

        var mime = new MimeMessage { Subject = message.Subject };
        mime.From.Add(new MailboxAddress(options.FromName ?? string.Empty, options.FromAddress));
        mime.To.AddRange(message.To.Select(MailboxAddress.Parse));
        if (message.Cc is not null) mime.Cc.AddRange(message.Cc.Select(MailboxAddress.Parse));
        if (message.Bcc is not null) mime.Bcc.AddRange(message.Bcc.Select(MailboxAddress.Parse));
        if (message.ReplyTo is not null) mime.ReplyTo.Add(MailboxAddress.Parse(message.ReplyTo));

        var body = new BodyBuilder();
        if (message.IsHtml) body.HtmlBody = message.Body;
        else body.TextBody = message.Body;

        foreach (var attachment in message.Attachments ?? Array.Empty<EmailAttachment>())
            body.Attachments.Add(attachment.FileName, attachment.Content, ContentType.Parse(attachment.ContentType));

        mime.Body = body.ToMessageBody();
        return mime;
    }

    private static SecureSocketOptions ToSocketOptions(SmtpSecurity security) => security switch
    {
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        SmtpSecurity.None => SecureSocketOptions.None,
        _ => SecureSocketOptions.Auto,
    };
}

public static class SmtpExtensions
{
    /// <summary>
    /// 설정 <c>Neo:Smtp</c> 이 있으면 SMTP 메일을 켜고 true. 섹션이 없거나 Host 를 빈 값으로 두면 아무것도 바꾸지 않는다.
    /// </summary>
    public static bool AddNeoSmtpEmailIfConfigured(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(SmtpOptions.SectionName);
        if (!section.Exists() || section[nameof(SmtpOptions.Host)] is { Length: 0 }) return false;
        services.AddNeoSmtpEmail(section.Bind);
        return true;
    }

    /// <summary>IEmailSender 를 SMTP 발송기로 교체한다.</summary>
    public static IServiceCollection AddNeoSmtpEmail(this IServiceCollection services, Action<SmtpOptions> configure)
    {
        var options = new SmtpOptions();
        configure(options);
        services.AddSingleton(options);
        services.Replace(ServiceDescriptor.Singleton<IEmailSender, SmtpEmailSender>());
        return services;
    }
}
