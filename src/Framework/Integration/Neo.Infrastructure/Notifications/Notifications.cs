using Microsoft.Extensions.Logging;

namespace Neo.Infrastructure.Notifications;

public sealed record EmailMessage(
    IReadOnlyList<string> To,
    string Subject,
    string Body,
    bool IsHtml = true,
    IReadOnlyList<string>? Cc = null,
    IReadOnlyList<string>? Bcc = null,
    string? ReplyTo = null,
    IReadOnlyList<EmailAttachment>? Attachments = null);

public sealed record EmailAttachment(string FileName, byte[] Content, string ContentType = "application/octet-stream");

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

public sealed record SmsMessage(string PhoneNumber, string Text);

public interface ISmsSender
{
    Task SendAsync(SmsMessage message, CancellationToken cancellationToken = default);
}

/// <summary>개발용: 실제로 보내지 않고 로그로만 남긴다. 운영에서는 SMTP/외부 API 구현으로 교체.</summary>
public sealed class LoggingNotificationSender : IEmailSender, ISmsSender
{
    private readonly ILogger<LoggingNotificationSender> _logger;

    public LoggingNotificationSender(ILogger<LoggingNotificationSender> logger)
    {
        _logger = logger;
    }

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("[EMAIL] To={To} Subject={Subject}", string.Join(",", message.To), message.Subject);
        return Task.CompletedTask;
    }

    public Task SendAsync(SmsMessage message, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("[SMS] To={Phone} Text={Text}", message.PhoneNumber, message.Text);
        return Task.CompletedTask;
    }
}
