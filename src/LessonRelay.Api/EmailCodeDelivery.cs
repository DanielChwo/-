using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace LessonRelay.Api;

public interface IEmailCodeSender
{
    Task<string?> SendAsync(string email, string code, CancellationToken cancellationToken);
}

internal sealed class DemoEmailCodeSender(IConfiguration settings) : IEmailCodeSender
{
    public Task<string?> SendAsync(string email, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mode = settings["ContactVerification:EmailMode"] ?? "Demo";
        if (mode.Equals("Demo", StringComparison.OrdinalIgnoreCase) &&
            settings.GetValue("ContactVerification:ShowDemoCode", true))
            return Task.FromResult<string?>(code);
        throw new RuleViolation(503, "邮箱发送服务暂不可用，请联系管理员。");
    }
}

internal sealed class SmtpEmailCodeSender(IConfiguration settings, ILogger<SmtpEmailCodeSender> logger) : IEmailCodeSender
{
    public async Task<string?> SendAsync(string email, string code, CancellationToken cancellationToken)
    {
        var smtp = settings.GetSection("ContactVerification:Smtp");
        var host = smtp["Host"]?.Trim();
        var username = smtp["Username"];
        var password = smtp["Password"];
        var from = smtp["From"] ?? username;
        var tls = smtp["Tls"] ?? "SslOnConnect";
        var security = tls switch
        {
            "SslOnConnect" => SecureSocketOptions.SslOnConnect,
            "StartTls" => SecureSocketOptions.StartTls,
            _ => SecureSocketOptions.None
        };
        var port = smtp["Port"] is { } portText
            ? (int.TryParse(portText, out var parsed) ? parsed : 0)
            : security == SecureSocketOptions.StartTls ? 587 : 465;
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) ||
            port is < 1 or > 65535 || security == SecureSocketOptions.None ||
            !MailboxAddress.TryParse(from, out var sender) || !MailboxAddress.TryParse(email, out var recipient))
        {
            logger.LogWarning("SMTP verification configuration is missing or invalid.");
            throw Unavailable();
        }

        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress("课有回响", sender.Address));
        message.To.Add(recipient);
        message.Subject = "课有回响 · 邮箱验证码";
        message.Body = new TextPart("plain")
        {
            Text = $"您正在验证课有回响账号的邮箱。验证码为 {code}，5 分钟内有效。请勿向他人透露验证码。"
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var client = new SmtpClient();
        try
        {
            await client.ConnectAsync(host, port, security, timeout.Token);
            await client.AuthenticateAsync(username, password, timeout.Token);
            var result = await client.SendAsync(FormatOptions.Default, new SmtpSendRequest(message), timeout.Token);
            if (result.AcceptedRecipients.Count != 1)
            {
                logger.LogWarning("The SMTP server did not accept the verification recipient.");
                throw Unavailable();
            }
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or
            MailKit.Security.AuthenticationException or System.Security.Authentication.AuthenticationException or
            SslHandshakeException or SmtpCommandException or SmtpProtocolException or NotSupportedException or OperationCanceledException)
        {
            logger.LogWarning("SMTP verification delivery failed ({FailureType}).", ex.GetType().Name);
            throw Unavailable();
        }
    }

    private static RuleViolation Unavailable() => new(503, "邮箱验证码未能发送，请检查邮件服务后重试。");
}
