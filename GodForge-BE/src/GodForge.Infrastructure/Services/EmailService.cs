using System.Net;
using System.Net.Mail;
using GodForge.Application.Common.Interfaces;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.Services;

public sealed class EmailService : IEmailService
{
    private readonly EmailSettings _settings;
    private readonly ILogger<EmailService> _logger;

    public EmailService(IOptions<EmailSettings> settings, ILogger<EmailService> logger)
    {
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task SendEmailAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
    {
        if (_settings.Smtp.IsUnconfigured)
            throw new InvalidOperationException("SMTP is not configured.");

        _logger.LogInformation(
            "Attempting to send email via SMTP host {SmtpHost}:{SmtpPort} (EnableSsl={EnableSsl})",
            _settings.Smtp.Host,
            _settings.Smtp.Port,
            _settings.Smtp.EnableSsl);

        using var client = new SmtpClient(_settings.Smtp.Host, _settings.Smtp.Port)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            EnableSsl = _settings.Smtp.EnableSsl,
            Timeout = 30_000,
        };

        if (!string.IsNullOrWhiteSpace(_settings.Smtp.UserName))
        {
            client.UseDefaultCredentials = false;
            client.Credentials = new NetworkCredential(
                _settings.Smtp.UserName.Trim(),
                (_settings.Smtp.Password ?? string.Empty).Trim());
        }

        using var mailMessage = new MailMessage
        {
            From = new MailAddress(_settings.Smtp.FromEmail.Trim(), _settings.Smtp.FromName.Trim()),
            Subject = subject,
            Body = body,
            IsBodyHtml = true
        };

        mailMessage.To.Add(to);

        await client.SendMailAsync(mailMessage, cancellationToken);

        _logger.LogInformation("Email sent successfully via SMTP host {SmtpHost}", _settings.Smtp.Host);
    }
}
