using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Notifications;

namespace Neo.Identity;

/// <summary>회원 메일(이메일 인증 · 비밀번호 재설정)을 만들어 보낸다.</summary>
public sealed class AccountMailer<TUser>(
    UserManager<TUser> users,
    AccountLinkBuilder links,
    IAccountEmailTemplates templates,
    IEmailSender sender,
    ILogger<AccountMailer<TUser>> logger) where TUser : NeoUser
{
    public async Task SendConfirmationAsync(TUser user, CancellationToken cancellationToken)
    {
        var code = EncodeCode(await users.GenerateEmailConfirmationTokenAsync(user).ConfigureAwait(false));
        var link = links.ConfirmEmail(user.Id, code);
        await SendAsync(templates.ConfirmEmail(user.Email!, user.DisplayName, link), cancellationToken).ConfigureAwait(false);
    }

    public async Task SendPasswordResetAsync(TUser user, CancellationToken cancellationToken)
    {
        var code = EncodeCode(await users.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false));
        var link = links.ResetPassword(user.Email!, code);
        await SendAsync(templates.ResetPassword(user.Email!, user.DisplayName, link), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>메일 발송 실패가 가입/요청 자체를 실패시키지 않게 한다 (재발송 가능).</summary>
    private async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await sender.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "회원 메일 발송 실패: {Subject}", message.Subject);
        }
    }

    /// <summary>메일 링크에 넣기 위해 토큰을 Base64Url 로 감싼다.</summary>
    private static string EncodeCode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
}
