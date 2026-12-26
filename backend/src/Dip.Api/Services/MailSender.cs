using System.Net;
using System.Net.Mail;
using System.Text;

namespace Dip.Api.Services;

public sealed record OutgoingMail(string To, string Subject, string Html, string Text);

public sealed record MailSendResult(bool Ok, string Message);

/// <summary>
/// Sends e-mail through the SMTP server configured on the Entegrasyonlar page (STARTTLS, port 587 by default).
/// Without an SMTP host the mails are written as .eml files to the outbox folder (Mail:OutboxDir), so the weekly summary can be
/// previewed and tested without sending anything.
/// </summary>
public sealed class MailSender
{
    private static readonly string[] UndeliverableSuffixes = { ".local", ".localhost", ".test", ".invalid", ".example", ".internal" };

    private readonly SettingsService _settings;
    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<MailSender> _logger;

    public MailSender(SettingsService settings, IConfiguration config, IWebHostEnvironment env, ILogger<MailSender> logger)
    {
        _settings = settings;
        _config = config;
        _env = env;
        _logger = logger;
    }

    /// <summary>Only syntactically valid addresses on real domains are mailed (no *.local test accounts).</summary>
    public static bool IsDeliverable(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 254) return false;
        if (!MailAddress.TryCreate(address.Trim(), out var a)) return false;
        var host = a.Host.ToLowerInvariant();
        return host.Contains('.') && !UndeliverableSuffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal));
    }

    public string OutboxDirectory => Path.GetFullPath(Path.Combine(_env.ContentRootPath, _config["Mail:OutboxDir"] ?? "../../../mail-outbox"));

    public async Task<(bool Smtp, string Description)> DescribeAsync(CancellationToken ct)
    {
        var host = await _settings.GetAsync(SettingKeys.MailHost, ct);
        return string.IsNullOrWhiteSpace(host)
            ? (false, $"SMTP tanımlı değil: e-postalar gönderilmez, {OutboxDirectory} klasörüne .eml dosyası olarak yazılır.")
            : (true, $"SMTP: {host}");
    }

    public async Task<MailSendResult> SendAsync(OutgoingMail mail, CancellationToken ct)
    {
        if (!IsDeliverable(mail.To)) return new(false, $"{mail.To}: geçerli bir e-posta adresi değil.");
        var host = await _settings.GetAsync(SettingKeys.MailHost, ct);
        var from = await _settings.GetAsync(SettingKeys.MailFrom, ct);
        var fromName = await _settings.GetAsync(SettingKeys.MailFromName, ct) ?? "Developer Intelligence";
        if (string.IsNullOrWhiteSpace(from) || !MailAddress.TryCreate(from, out _)) from = "no-reply@dip.local";

        using var message = new MailMessage
        {
            From = new MailAddress(from, fromName, Encoding.UTF8),
            Subject = mail.Subject,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8,
            Body = mail.Text,
            IsBodyHtml = false
        };
        message.To.Add(new MailAddress(mail.To.Trim()));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(mail.Html, Encoding.UTF8, "text/html"));
        message.Headers.Add("Auto-Submitted", "auto-generated");

        using var client = new SmtpClient();   // fine for simple authenticated STARTTLS submission
        try
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                Directory.CreateDirectory(OutboxDirectory);
                client.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
                client.PickupDirectoryLocation = OutboxDirectory;
                await client.SendMailAsync(message, ct);
                return new(true, $"{mail.To}: outbox klasörüne yazıldı.");
            }

            client.Host = host.Trim();
            client.Port = await _settings.GetIntAsync(SettingKeys.MailPort, 587, 1, 65535, ct);
            client.EnableSsl = await _settings.GetBoolAsync(SettingKeys.MailSsl, true, ct);
            client.Timeout = 30_000;
            var user = await _settings.GetAsync(SettingKeys.MailUser, ct);
            if (!string.IsNullOrWhiteSpace(user))
                client.Credentials = new NetworkCredential(user, await _settings.GetAsync(SettingKeys.MailPassword, ct) ?? "");
            await client.SendMailAsync(message, ct);
            return new(true, $"{mail.To}: gönderildi.");
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Mail to {To} failed: {Error}", mail.To, ex.Message);   // never logs credentials
            return new(false, $"{mail.To}: gönderilemedi ({ex.GetType().Name}: {Shorten(ex.Message)}).");
        }
    }

    private static string Shorten(string s) => s.Length > 160 ? s[..160] + "…" : s;
}
