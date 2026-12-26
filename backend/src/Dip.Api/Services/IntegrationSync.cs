using System.Text.Json;
using System.Threading.Channels;
using Dip.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Services;

public sealed record SyncResult(DateTime At, int ClaudeRecords, int CopilotSeats, int WakaTimeDays, IReadOnlyList<string> Messages);

/// <summary>Manual "sync now" trigger for <see cref="IntegrationSyncWorker"/>.</summary>
public sealed class IntegrationSyncTrigger
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    public void Request() => _channel.Writer.TryWrite(true);
    public ValueTask<bool> WaitAsync(CancellationToken ct) => _channel.Reader.WaitToReadAsync(ct);
    public void Drain() { while (_channel.Reader.TryRead(out _)) { } }
}

/// <summary>Imports AI tool and editor activity of the people from vendor APIs every 6 hours (or on demand).</summary>
public sealed class IntegrationSyncWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IntegrationSyncTrigger _trigger;
    private readonly ILogger<IntegrationSyncWorker> _logger;

    public IntegrationSyncWorker(IServiceScopeFactory scopes, IntegrationSyncTrigger trigger, ILogger<IntegrationSyncWorker> logger)
    {
        _scopes = scopes;
        _trigger = trigger;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IntegrationSyncService>().RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Integration sync failed");
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromHours(6));
            try { await _trigger.WaitAsync(timeout.Token); } catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
            _trigger.Drain();
        }
    }
}

public sealed class IntegrationSyncService
{
    public const string SourceClaudeCode = "claude-code";
    public const string SourceCopilot = "copilot";
    public const string SourceWakaTime = "wakatime";

    private readonly DipDbContext _db;
    private readonly SettingsService _settings;
    private readonly AnthropicClient _anthropic;
    private readonly GitHubClient _github;
    private readonly WakaTimeClient _waka;
    private readonly RepoSecretProtector _secrets;
    private readonly ILogger<IntegrationSyncService> _logger;

    public IntegrationSyncService(DipDbContext db, SettingsService settings, AnthropicClient anthropic, GitHubClient github, WakaTimeClient waka,
        RepoSecretProtector secrets, ILogger<IntegrationSyncService> logger)
    {
        _db = db;
        _settings = settings;
        _anthropic = anthropic;
        _github = github;
        _waka = waka;
        _secrets = secrets;
        _logger = logger;
    }

    public async Task<SyncResult> RunAsync(CancellationToken ct)
    {
        var messages = new List<string>();
        int claude = 0, copilot = 0, waka = 0;
        var employees = await _db.Employees.ToListAsync(ct);

        // 1. Claude Code Analytics (organization admin key): last 30 days, recent days refreshed
        var adminKey = await _settings.GetAsync(SettingKeys.ClaudeAnalyticsKey, ct);
        if (!string.IsNullOrWhiteSpace(adminKey))
        {
            try
            {
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                var since = today.AddDays(-30).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                var known = (await _db.AiUsageRecords.Where(r => r.Source == SourceClaudeCode && r.Date >= since)
                    .Select(r => r.Date).Distinct().ToListAsync(ct)).Select(DateOnly.FromDateTime).ToHashSet();
                for (var d = today.AddDays(-30); d <= today; d = d.AddDays(1))
                {
                    if (known.Contains(d) && d < today.AddDays(-2)) continue;
                    var rows = await _anthropic.GetClaudeCodeDayAsync(adminKey, d, ct);
                    foreach (var r in rows)
                    {
                        var rec = await Upsert(SourceClaudeCode, d, r.Actor, ct);
                        rec.EmployeeId = MatchByEmail(employees, r.Actor);
                        rec.Sessions = r.Sessions;
                        rec.LinesAdded = r.LinesAdded;
                        rec.LinesRemoved = r.LinesRemoved;
                        rec.Commits = r.Commits;
                        rec.PullRequests = r.PullRequests;
                        rec.SuggestionsAccepted = r.Accepted;
                        rec.SuggestionsRejected = r.Rejected;
                        rec.Tokens = r.Tokens;
                        rec.Editor = r.Terminal;
                        rec.DetailsJson = JsonSerializer.Serialize(new { models = r.Models.Distinct().Take(5) });
                        claude++;
                    }
                    await _db.SaveChangesAsync(ct);
                }
                messages.Add($"Claude Code: {claude} kişi-gün kaydı alındı.");
            }
            catch (IntegrationException ex)
            {
                messages.Add(ex.Message);
            }
        }

        // 2. GitHub Copilot seats (organization + token): last activity / editor per login
        var org = await _settings.GetAsync(SettingKeys.CopilotOrg, ct);
        var ghToken = await _settings.GetAsync(SettingKeys.GitHubToken, ct);
        if (!string.IsNullOrWhiteSpace(org) && !string.IsNullOrWhiteSpace(ghToken))
        {
            try
            {
                var seats = await _github.GetCopilotSeatsAsync(org, ghToken, ct);
                var day = DateOnly.FromDateTime(DateTime.UtcNow);
                foreach (var s in seats)
                {
                    var rec = await Upsert(SourceCopilot, day, s.Login, ct);
                    rec.EmployeeId = employees.FirstOrDefault(e => string.Equals(e.GitHubUsername, s.Login, StringComparison.OrdinalIgnoreCase))?.Id;
                    rec.LastActivityAt = s.LastActivityAt;
                    rec.Editor = s.LastActivityEditor?.Length > 120 ? s.LastActivityEditor[..120] : s.LastActivityEditor;
                    rec.Sessions = s.LastActivityAt is { } la && la.Date == DateTime.UtcNow.Date ? 1 : 0;
                    copilot++;
                }
                await _db.SaveChangesAsync(ct);
                messages.Add($"GitHub Copilot: {copilot} koltuk okundu.");
            }
            catch (IntegrationException ex)
            {
                messages.Add(ex.Message);
            }
        }

        // 3. WakaTime per person (personal API key): last 14 days
        foreach (var e in employees.Where(e => e.WakaTimeKeyProtected != null))
        {
            var key = _secrets.Unprotect(e.WakaTimeKeyProtected);
            if (string.IsNullOrWhiteSpace(key)) continue;
            try
            {
                var end = DateOnly.FromDateTime(DateTime.UtcNow);
                var days = await _waka.GetSummariesAsync(key, end.AddDays(-13), end, ct);
                foreach (var d in days)
                {
                    var rec = await Upsert(SourceWakaTime, DateOnly.FromDateTime(d.Date), $"employee:{e.Id}", ct);
                    rec.EmployeeId = e.Id;
                    rec.CodingSeconds = d.Seconds;
                    rec.Editor = d.Editors.FirstOrDefault().Name;
                    rec.DetailsJson = JsonSerializer.Serialize(new
                    {
                        languages = d.Languages.Select(x => new { name = x.Name, seconds = x.Seconds }),
                        editors = d.Editors.Select(x => new { name = x.Name, seconds = x.Seconds })
                    });
                    waka++;
                }
                await _db.SaveChangesAsync(ct);
            }
            catch (IntegrationException ex)
            {
                messages.Add($"{e.FullName}: {ex.Message}");
            }
        }
        if (waka > 0) messages.Add($"WakaTime: {waka} gün kaydı alındı.");
        if (messages.Count == 0) messages.Add("Yapılandırılmış entegrasyon yok.");

        var result = new SyncResult(DateTime.UtcNow, claude, copilot, waka, messages);
        await _settings.SetAsync(SettingKeys.SyncLastRun, result.At.ToString("O"), "sync", ct);
        await _settings.SetAsync(SettingKeys.SyncLastResult, string.Join(" ", messages), "sync", ct);
        _logger.LogInformation("Integration sync: {Messages}", string.Join(" | ", messages));
        return result;
    }

    /// <summary>Links imported records to employees again (after accounts were added or changed).</summary>
    public async Task RelinkAsync(Employee e, CancellationToken ct)
    {
        var emails = e.AllEmails().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claude = await _db.AiUsageRecords.Where(r => r.Source == SourceClaudeCode && (r.EmployeeId == e.Id || r.EmployeeId == null)).ToListAsync(ct);
        foreach (var r in claude) r.EmployeeId = emails.Contains(r.ActorKey) ? e.Id : r.EmployeeId == e.Id ? null : r.EmployeeId;
        var login = e.GitHubUsername?.ToLowerInvariant();
        var seats = await _db.AiUsageRecords.Where(r => r.Source == SourceCopilot && (r.EmployeeId == e.Id || r.EmployeeId == null)).ToListAsync(ct);
        foreach (var r in seats) r.EmployeeId = login != null && r.ActorKey == login ? e.Id : r.EmployeeId == e.Id ? null : r.EmployeeId;
        await _db.SaveChangesAsync(ct);
    }

    public static int? MatchByEmail(IEnumerable<Employee> employees, string email)
    {
        foreach (var e in employees)
            if (string.Equals(e.AiAccount, email, StringComparison.OrdinalIgnoreCase)) return e.Id;
        foreach (var e in employees)
            if (e.AllEmails().Contains(email, StringComparer.OrdinalIgnoreCase)) return e.Id;
        return null;
    }

    private async Task<AiUsageRecord> Upsert(string source, DateOnly day, string actor, CancellationToken ct)
    {
        var date = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        actor = actor.Length > 200 ? actor[..200] : actor;
        var rec = _db.AiUsageRecords.Local.FirstOrDefault(r => r.Source == source && r.Date == date && r.ActorKey == actor)
                  ?? await _db.AiUsageRecords.FirstOrDefaultAsync(r => r.Source == source && r.Date == date && r.ActorKey == actor, ct);
        if (rec == null)
        {
            rec = new AiUsageRecord { Source = source, Date = date, ActorKey = actor };
            _db.AiUsageRecords.Add(rec);
        }
        rec.ImportedAt = DateTime.UtcNow;
        return rec;
    }
}
