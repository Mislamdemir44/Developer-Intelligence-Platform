using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Controllers;

/// <summary>Integration settings (admin). Secret values are write-only: the API only says whether they are configured.</summary>
[ApiController]
[Route("api/settings")]
[Authorize(Policy = Policies.Admin)]
public class SettingsController : ControllerBase
{
    private readonly SettingsService _settings;
    private readonly DipDbContext _db;
    private readonly AuditService _audit;

    public SettingsController(SettingsService settings, DipDbContext db, AuditService audit)
    {
        _settings = settings;
        _db = db;
        _audit = audit;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var today = DateTime.UtcNow.Date;
        return Ok(new
        {
            Anthropic = new
            {
                Configured = await _settings.IsConfiguredAsync(SettingKeys.AnthropicApiKey, ct),
                Model = await _settings.GetAsync(SettingKeys.AnthropicModel, ct) ?? SettingKeys.DefaultModel
            },
            CodeReview = new
            {
                Enabled = await _settings.GetBoolAsync(SettingKeys.CodeReviewEnabled, false, ct),
                RequireConsent = await _settings.GetBoolAsync(SettingKeys.CodeReviewRequireConsent, true, ct),
                MaxSnippets = await _settings.GetIntAsync(SettingKeys.CodeReviewMaxSnippets, 8, 2, 20, ct),
                DailyLimit = await _settings.GetIntAsync(SettingKeys.CodeReviewDailyLimit, 100, 1, 5000, ct),
                Pending = await _db.CodeReviews.CountAsync(r => r.Status == ReviewStatus.Pending || r.Status == ReviewStatus.Running, ct),
                CompletedToday = await _db.CodeReviews.CountAsync(r => r.Status == ReviewStatus.Completed && r.CompletedAt >= today && r.ReusedFromId == null, ct),
                Failed = await _db.CodeReviews.CountAsync(r => r.Status == ReviewStatus.Failed, ct),
                ConsentedEmployees = await _db.Employees.CountAsync(e => e.AiReviewConsent, ct)
            },
            ClaudeAnalytics = new { Configured = await _settings.IsConfiguredAsync(SettingKeys.ClaudeAnalyticsKey, ct) },
            GitHub = new
            {
                Configured = await _settings.IsConfiguredAsync(SettingKeys.GitHubToken, ct),
                CopilotOrg = await _settings.GetAsync(SettingKeys.CopilotOrg, ct)
            },
            Mail = new
            {
                Host = await _settings.GetAsync(SettingKeys.MailHost, ct),
                Port = await _settings.GetIntAsync(SettingKeys.MailPort, 587, 1, 65535, ct),
                User = await _settings.GetAsync(SettingKeys.MailUser, ct),
                PasswordConfigured = await _settings.IsConfiguredAsync(SettingKeys.MailPassword, ct),
                From = await _settings.GetAsync(SettingKeys.MailFrom, ct),
                FromName = await _settings.GetAsync(SettingKeys.MailFromName, ct),
                Ssl = await _settings.GetBoolAsync(SettingKeys.MailSsl, true, ct)
            },
            Digest = new
            {
                Enabled = await _settings.GetBoolAsync(SettingKeys.DigestEnabled, false, ct),
                Day = await _settings.GetIntAsync(SettingKeys.DigestDay, 1, 0, 6, ct),
                Hour = await _settings.GetIntAsync(SettingKeys.DigestHour, 9, 0, 23, ct),
                Managers = await _settings.GetBoolAsync(SettingKeys.DigestManagers, true, ct),
                BaseUrl = await _settings.GetAsync(SettingKeys.DigestBaseUrl, ct) ?? "http://localhost:5173",
                LastRun = await _settings.GetAsync(SettingKeys.DigestLastRun, ct),
                LastResult = await _settings.GetAsync(SettingKeys.DigestLastResult, ct),
                OptedIn = await _db.Employees.CountAsync(e => e.WeeklyDigest, ct)
            },
            Sync = new
            {
                LastRun = await _settings.GetAsync(SettingKeys.SyncLastRun, ct),
                LastResult = await _settings.GetAsync(SettingKeys.SyncLastResult, ct),
                Records = await _db.AiUsageRecords.CountAsync(ct),
                Linked = await _db.AiUsageRecords.CountAsync(r => r.EmployeeId != null, ct)
            }
        });
    }

    /// <summary>Updates the given keys only. For secrets an empty string removes the stored value.</summary>
    [HttpPut]
    public async Task<IActionResult> Update([FromBody] Dictionary<string, string?> values, CancellationToken ct)
    {
        if (values.Count == 0 || values.Count > 20) return BadRequest(new { message = "Geçersiz istek." });
        foreach (var (key, value) in values)
        {
            if (!SettingKeys.Editable.Contains(key)) return BadRequest(new { message = $"Bilinmeyen ayar: {key}" });
            if (value is { Length: > 500 }) return BadRequest(new { message = $"{key} çok uzun." });
            if (key is SettingKeys.CodeReviewEnabled or SettingKeys.CodeReviewRequireConsent or SettingKeys.MailSsl or SettingKeys.DigestEnabled
                    or SettingKeys.DigestManagers && value is not (null or "true" or "false"))
                return BadRequest(new { message = $"{key} true/false olmalı." });
            if (key is SettingKeys.CodeReviewMaxSnippets or SettingKeys.CodeReviewDailyLimit && value != null && !int.TryParse(value, out _))
                return BadRequest(new { message = $"{key} sayı olmalı." });
            if (key == SettingKeys.MailPort && value != null && !(int.TryParse(value, out var port) && port is > 0 and < 65536))
                return BadRequest(new { message = "Port 1-65535 arasında olmalı." });
            if (key == SettingKeys.DigestDay && value != null && !(int.TryParse(value, out var day) && day is >= 0 and <= 6))
                return BadRequest(new { message = "Gün 0-6 arasında olmalı." });
            if (key == SettingKeys.DigestHour && value != null && !(int.TryParse(value, out var hour) && hour is >= 0 and <= 23))
                return BadRequest(new { message = "Saat 0-23 arasında olmalı." });
            if (key == SettingKeys.MailHost && !string.IsNullOrWhiteSpace(value) && !System.Text.RegularExpressions.Regex.IsMatch(value.Trim(), "^[A-Za-z0-9.-]{1,253}$"))
                return BadRequest(new { message = "SMTP sunucu adı geçersiz." });
            if (key == SettingKeys.MailFrom && !string.IsNullOrWhiteSpace(value) && !System.Net.Mail.MailAddress.TryCreate(value.Trim(), out _))
                return BadRequest(new { message = "Gönderen e-posta adresi geçersiz." });
            if (key == SettingKeys.DigestBaseUrl && !string.IsNullOrWhiteSpace(value) &&
                !(Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)))
                return BadRequest(new { message = "Bağlantı adresi http(s):// ile başlamalı." });
            if (key == SettingKeys.AnthropicModel && value != null && !System.Text.RegularExpressions.Regex.IsMatch(value, "^[a-z0-9.\\-:@]{3,80}$"))
                return BadRequest(new { message = "Model adı geçersiz." });
            if (key == SettingKeys.CopilotOrg && !string.IsNullOrWhiteSpace(value) && !GitHubClient.IsValidLogin(value))
                return BadRequest(new { message = "GitHub organizasyon adı geçersiz." });
        }
        foreach (var (key, value) in values)
        {
            await _settings.SetAsync(key, value, User.Email(), ct);
            await _audit.LogAsync("UpdateSetting", "Setting:" + key, null, ct);
        }
        return NoContent();
    }

    /// <summary>Tests an integration with the stored credentials.</summary>
    [HttpPost("test/{integration}")]
    [EnableRateLimiting(RateLimitPolicies.Heavy)]
    public async Task<IActionResult> Test(string integration, [FromServices] AnthropicClient anthropic, [FromServices] GitHubClient github, CancellationToken ct)
    {
        try
        {
            switch (integration)
            {
                case "anthropic":
                {
                    var key = await _settings.GetAsync(SettingKeys.AnthropicApiKey, ct);
                    if (string.IsNullOrWhiteSpace(key)) return BadRequest(new { message = "Önce Anthropic API anahtarını kaydedin." });
                    var models = await anthropic.ListModelsAsync(key, ct);
                    return Ok(new { ok = true, message = $"Bağlantı başarılı. {models.Count} model erişilebilir.", models });
                }
                case "claude-analytics":
                {
                    var key = await _settings.GetAsync(SettingKeys.ClaudeAnalyticsKey, ct);
                    if (string.IsNullOrWhiteSpace(key)) return BadRequest(new { message = "Önce Claude Code Analytics (admin) anahtarını kaydedin." });
                    var rows = await anthropic.GetClaudeCodeDayAsync(key, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), ct);
                    return Ok(new { ok = true, message = $"Bağlantı başarılı. Dün {rows.Count} kullanıcının Claude Code etkinliği var." });
                }
                case "github":
                {
                    var token = await _settings.GetAsync(SettingKeys.GitHubToken, ct);
                    var (limit, remaining) = await github.GetRateLimitAsync(token, ct);
                    var org = await _settings.GetAsync(SettingKeys.CopilotOrg, ct);
                    var msg = $"GitHub bağlantısı başarılı (saatlik limit {limit}, kalan {remaining}).";
                    if (!string.IsNullOrWhiteSpace(org) && !string.IsNullOrWhiteSpace(token))
                    {
                        var seats = await github.GetCopilotSeatsAsync(org, token, ct);
                        msg += $" Copilot: {seats.Count} koltuk okundu.";
                    }
                    return Ok(new { ok = true, message = msg });
                }
                default:
                    return NotFound();
            }
        }
        catch (IntegrationException ex)
        {
            return Ok(new { ok = false, message = ex.Message });
        }
    }

    /// <summary>Sends a test e-mail to the signed-in admin (or writes it to the outbox when SMTP is not configured).</summary>
    [HttpPost("test-mail")]
    [EnableRateLimiting(RateLimitPolicies.Heavy)]
    public async Task<IActionResult> TestMail([FromServices] MailSender mail, CancellationToken ct)
    {
        var to = User.Email();
        if (!MailSender.IsDeliverable(to))
            return BadRequest(new { message = $"Hesabınızın e-postası ({to}) gerçek bir adres değil; test için gerçek e-postalı bir yönetici hesabıyla girin." });
        var (smtp, description) = await mail.DescribeAsync(ct);
        var r = await mail.SendAsync(new OutgoingMail(to!, "Developer Intelligence — test e-postası",
            "<p style=\"font-family:Segoe UI,Arial,sans-serif\">E-posta ayarları çalışıyor. Haftalık özetler bu yolla gönderilecek.</p>",
            "E-posta ayarları çalışıyor. Haftalık özetler bu yolla gönderilecek."), ct);
        await _audit.LogAsync("TestMail", "Setting", null, ct);
        return Ok(new { ok = r.Ok, message = r.Ok ? (smtp ? $"Test e-postası {to} adresine gönderildi." : description) : r.Message });
    }

    /// <summary>Preview of the weekly e-mail: the team summary, or the personal one of an employee.</summary>
    [HttpGet("digest/preview")]
    public async Task<IActionResult> DigestPreview([FromServices] DigestService digest, [FromQuery] int? employeeId, CancellationToken ct)
    {
        var mail = employeeId.HasValue
            ? await digest.PreviewEmployeeAsync(employeeId.Value, ct)
            : await digest.PreviewManagerAsync(User.Email() ?? "", ct);
        if (mail == null) return NotFound(new { message = "Bu çalışan için henüz analiz yok." });
        await _audit.LogAsync("PreviewDigest", "Setting", employeeId, ct);
        return Ok(new { mail.To, mail.Subject, mail.Html });
    }

    /// <summary>Who would receive the next weekly e-mail.</summary>
    [HttpGet("digest/recipients")]
    public async Task<IActionResult> DigestRecipients([FromServices] DigestService digest, [FromServices] MailSender mail, CancellationToken ct)
    {
        var (employees, managers) = await digest.RecipientsAsync(ct);
        var (smtp, description) = await mail.DescribeAsync(ct);
        return Ok(new { Employees = employees, Managers = managers, Smtp = smtp, Transport = description });
    }

    /// <summary>Sends the weekly e-mails now (outside the schedule).</summary>
    [HttpPost("digest/send")]
    [EnableRateLimiting(RateLimitPolicies.Heavy)]
    public async Task<IActionResult> DigestSend([FromServices] DigestService digest, CancellationToken ct)
    {
        var result = await digest.SendWeeklyAsync(ct);
        await _audit.LogAsync("SendDigest", "Setting", null, ct);
        return Ok(new { result.Sent, result.Failed, result.Skipped, Message = string.Join(" ", result.Messages.Take(4)) });
    }

    /// <summary>Starts an immediate import of AI tool / editor activity.</summary>
    [HttpPost("sync")]
    [EnableRateLimiting(RateLimitPolicies.Heavy)]
    public async Task<IActionResult> Sync([FromServices] IntegrationSyncTrigger trigger, CancellationToken ct)
    {
        trigger.Request();
        await _audit.LogAsync("RequestSync", "Setting", null, ct);
        return Accepted(new { message = "Senkronizasyon başlatıldı; birkaç dakika içinde tamamlanır." });
    }
}

/// <summary>Option lists for forms (any signed-in user).</summary>
[ApiController]
[Route("api/meta")]
[Authorize]
public class MetaController : ControllerBase
{
    [HttpGet("account-options")]
    public IActionResult AccountOptions() => Ok(new { AiTools = AiTools.All, Editors = Editors.All });
}
