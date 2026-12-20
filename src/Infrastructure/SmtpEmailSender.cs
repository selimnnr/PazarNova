using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Kutuva.Application;

namespace Kutuva.Infrastructure;

public sealed class SmtpEmailSender(IConfiguration cfg, ILogger<SmtpEmailSender> log) : IEmailSender
{
    readonly string? host = cfg["Smtp:Host"];
    readonly int port = int.TryParse(cfg["Smtp:Port"], out var p) ? p : 587;
    readonly string? user = cfg["Smtp:User"];
    readonly string? password = cfg["Smtp:Password"];
    readonly string from = cfg["Smtp:From"] ?? "noreply@kutuva.local";
    readonly bool useSsl = !string.Equals(cfg["Smtp:Ssl"], "false", StringComparison.OrdinalIgnoreCase);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(host);

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            log.LogWarning("SMTP ayarlı değil; e-posta gönderilmedi. Alıcı: {To}, Konu: {Subject}", to, subject);
            return;
        }
        using var message = new MailMessage(from, to)
        {
            Subject = subject,
            Body = body,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        using var client = new SmtpClient(host!, port)
        {
            EnableSsl = useSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Timeout = 15000
        };
        if (!string.IsNullOrWhiteSpace(user))
            client.Credentials = new NetworkCredential(user, password ?? "");
        await client.SendMailAsync(message, ct);
    }
}
