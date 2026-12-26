using Dip.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Services;

/// <summary>Names of integration settings. Secrets are encrypted at rest and never returned by the API.</summary>
public static class SettingKeys
{
    public const string AnthropicApiKey = "anthropic.apiKey";          // secret
    public const string AnthropicModel = "anthropic.model";
    public const string CodeReviewEnabled = "codeReview.enabled";       // "true" / "false"
    public const string CodeReviewRequireConsent = "codeReview.requireConsent";
    public const string CodeReviewMaxSnippets = "codeReview.maxSnippets";
    public const string CodeReviewDailyLimit = "codeReview.dailyLimit";
    public const string ClaudeAnalyticsKey = "claudeAnalytics.adminKey"; // secret (sk-ant-admin...)
    public const string GitHubToken = "github.token";                   // secret
    public const string CopilotOrg = "copilot.org";
    public const string SyncLastRun = "sync.lastRun";
    public const string SyncLastResult = "sync.lastResult";

    // e-mail (SMTP; without a host mails are written as .eml files to the outbox folder)
    public const string MailHost = "mail.host";
    public const string MailPort = "mail.port";
    public const string MailUser = "mail.user";
    public const string MailPassword = "mail.password";                 // secret
    public const string MailFrom = "mail.from";
    public const string MailFromName = "mail.fromName";
    public const string MailSsl = "mail.ssl";                           // STARTTLS, "true" / "false"

    // weekly summary e-mail
    public const string DigestEnabled = "digest.enabled";
    public const string DigestDay = "digest.day";                       // 0 = Sunday … 6 = Saturday
    public const string DigestHour = "digest.hour";                     // 0-23, Europe/Istanbul
    public const string DigestManagers = "digest.managers";             // managers / admins get the team summary
    public const string DigestBaseUrl = "digest.baseUrl";               // link in the e-mails
    public const string DigestLastRun = "digest.lastRun";
    public const string DigestLastResult = "digest.lastResult";

    public static readonly HashSet<string> Secrets = new() { AnthropicApiKey, ClaudeAnalyticsKey, GitHubToken, MailPassword };

    public static readonly HashSet<string> Editable = new()
    {
        AnthropicApiKey, AnthropicModel, CodeReviewEnabled, CodeReviewRequireConsent, CodeReviewMaxSnippets, CodeReviewDailyLimit,
        ClaudeAnalyticsKey, GitHubToken, CopilotOrg,
        MailHost, MailPort, MailUser, MailPassword, MailFrom, MailFromName, MailSsl,
        DigestEnabled, DigestDay, DigestHour, DigestManagers, DigestBaseUrl
    };

    public const string DefaultModel = "claude-sonnet-4-5";
}

/// <summary>Reads and writes integration settings (database first, then configuration as fallback).</summary>
public sealed class SettingsService
{
    private readonly DipDbContext _db;
    private readonly IDataProtector _protector;
    private readonly IConfiguration _config;

    public SettingsService(DipDbContext db, IDataProtectionProvider provider, IConfiguration config)
    {
        _db = db;
        _protector = provider.CreateProtector("Dip.IntegrationSetting.v1");
        _config = config;
    }

    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        var s = await _db.IntegrationSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, ct);
        if (s != null)
        {
            if (SettingKeys.Secrets.Contains(key))
            {
                if (s.ProtectedValue == null) return null;
                try { return _protector.Unprotect(s.ProtectedValue); }
                catch (System.Security.Cryptography.CryptographicException) { return null; }
            }
            return s.Value;
        }
        return FromConfig(key);
    }

    public async Task<bool> GetBoolAsync(string key, bool fallback, CancellationToken ct = default)
    {
        var v = await GetAsync(key, ct);
        return bool.TryParse(v, out var b) ? b : fallback;
    }

    public async Task<int> GetIntAsync(string key, int fallback, int min, int max, CancellationToken ct = default)
    {
        var v = await GetAsync(key, ct);
        return int.TryParse(v, out var i) ? Math.Clamp(i, min, max) : fallback;
    }

    public async Task<bool> IsConfiguredAsync(string key, CancellationToken ct = default) => !string.IsNullOrWhiteSpace(await GetAsync(key, ct));

    /// <summary>Stores a value; for secrets an empty value deletes the stored secret.</summary>
    public async Task SetAsync(string key, string? value, string? updatedBy, CancellationToken ct = default)
    {
        var s = await _db.IntegrationSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (s == null)
        {
            s = new IntegrationSetting { Key = key };
            _db.IntegrationSettings.Add(s);
        }
        value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (SettingKeys.Secrets.Contains(key))
        {
            s.ProtectedValue = value == null ? null : _protector.Protect(value);
            s.Value = null;
        }
        else s.Value = value;
        s.UpdatedAt = DateTime.UtcNow;
        s.UpdatedBy = updatedBy;
        await _db.SaveChangesAsync(ct);
    }

    private string? FromConfig(string key) => key switch
    {
        SettingKeys.AnthropicApiKey => _config["Coach:AnthropicApiKey"],
        SettingKeys.AnthropicModel => _config["Coach:Model"],
        SettingKeys.GitHubToken => _config["GitHub:Token"],
        _ => null
    };
}
