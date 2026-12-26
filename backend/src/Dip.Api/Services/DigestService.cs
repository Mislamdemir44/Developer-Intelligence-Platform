using System.Text.Json;
using Dip.Analysis;
using Dip.Api.Auth;
using Dip.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Services;

public sealed record DigestRunResult(DateTime At, int Sent, int Failed, int Skipped, IReadOnlyList<string> Messages);

/// <summary>
/// Weekly summary e-mails: a personal one for every employee who opted in (no levels / scores), and a team summary for
/// managers and admins. The week is the 7 days before the run.
/// </summary>
public sealed class DigestService
{
    private readonly DipDbContext _db;
    private readonly SettingsService _settings;
    private readonly MailSender _mail;
    private readonly ILogger<DigestService> _logger;

    public DigestService(DipDbContext db, SettingsService settings, MailSender mail, ILogger<DigestService> logger)
    {
        _db = db;
        _settings = settings;
        _mail = mail;
        _logger = logger;
    }

    public static TimeZoneInfo Zone { get; } = FindZone();

    private static TimeZoneInfo FindZone()
    {
        foreach (var id in new[] { "Europe/Istanbul", "Turkey Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { } catch (InvalidTimeZoneException) { }
        return TimeZoneInfo.Local;
    }

    private async Task<string> BaseUrlAsync(CancellationToken ct)
    {
        var url = (await _settings.GetAsync(SettingKeys.DigestBaseUrl, ct))?.Trim().TrimEnd('/');
        return string.IsNullOrEmpty(url) ? "http://localhost:5173" : url;
    }

    /// <summary>Address the employee's mail goes to: the linked login (that is who signs in) or the employee e-mail.</summary>
    public async Task<string> RecipientAsync(Employee e, CancellationToken ct) =>
        await _db.Users.Where(u => u.EmployeeId == e.Id).Select(u => u.Email).FirstOrDefaultAsync(ct) ?? e.Email;

    // ------------------------------------------------------------------------------------------------- content

    private sealed record RepoState(Assessment Latest, Assessment? Before, FindingDiffResult? Diff);

    /// <summary>Per repository: the latest analysis up to <paramref name="to"/> and the change against the last one before <paramref name="from"/>.</summary>
    private async Task<List<RepoState>> RepoStatesAsync(int employeeId, DateTime from, DateTime to, CancellationToken ct)
    {
        var all = await _db.Assessments.AsNoTracking().Include(a => a.AnalysisRun).Include(a => a.Recommendations)
            .Where(a => a.EmployeeId == employeeId && a.CreatedAt < to).OrderBy(a => a.CreatedAt).ToListAsync(ct);
        var states = new List<RepoState>();
        foreach (var g in all.GroupBy(a => a.AnalysisRun?.RepositoryId ?? 0))
        {
            var latest = g.Last();
            var before = g.Where(a => a.CreatedAt < from && a.AnalysisRun?.CommitSha != latest.AnalysisRun?.CommitSha).LastOrDefault();
            FindingDiffResult? diff = null;
            if (latest.CreatedAt >= from && before != null)
                diff = FindingDiff.Compare(await FindingsAsync(before.Id, ct), await FindingsAsync(latest.Id, ct));
            states.Add(new RepoState(latest, before, diff));
        }
        return states;
    }

    private Task<List<DiffFinding>> FindingsAsync(int assessmentId, CancellationToken ct) =>
        _db.EvidenceItems.AsNoTracking().Where(e => e.AssessmentId == assessmentId && !e.IsPositive)
            .Select(e => new DiffFinding(e.Id, e.RuleId, e.FilePath, e.Line, e.Message, e.Snippet, e.Severity)).ToListAsync(ct);

    private static int SeverityRank(string s) => s switch { "Critical" => 0, "Major" => 1, "Minor" => 2, _ => 3 };

    public async Task<EmployeeDigestModel?> BuildEmployeeAsync(Employee e, DateTime from, DateTime to, CancellationToken ct)
    {
        var states = await RepoStatesAsync(e.Id, from, to, ct);
        if (states.Count == 0) return null;
        var baseUrl = await BaseUrlAsync(ct);
        var latestIds = states.Select(s => s.Latest.Id).ToList();
        var open = await _db.EvidenceItems.AsNoTracking().Where(x => latestIds.Contains(x.AssessmentId) && !x.IsPositive).ToListAsync(ct);
        var top = open.OrderBy(x => SeverityRank(x.Severity)).ThenBy(x => x.FilePath).Take(3)
            .Select(x => new DigestItem(RuleCatalog.Title(x.RuleId), null, $"{x.FilePath}:{x.Line}", x.Severity)).ToList();
        var fixedItems = states.Where(s => s.Diff != null).SelectMany(s => s.Diff!.Fixed).Take(5)
            .Select(x => new DigestItem(RuleCatalog.Title(x.RuleId), null, $"{x.FilePath}:{x.Line}")).ToList();

        var newest = states.Select(s => s.Latest).OrderBy(a => a.CreatedAt).Last();
        var advice = newest.Recommendations.Where(r => !r.Completed)
            .OrderBy(r => r.Priority == "High" ? 0 : r.Priority == "Medium" ? 1 : 2).ToList();
        var adviceItems = advice.Take(3).Select(r =>
        {
            var title = EmployeeText.Clean(r.Title);
            return new DigestItem(title.Length > 0 ? title : "Gelişim adımı");
        }).ToList();

        string? raterSummary = null;
        var learn = new List<string>();
        var review = await _db.CodeReviews.AsNoTracking()
            .Where(r => r.AssessmentId == newest.Id && r.Status == ReviewStatus.Completed && r.ResultJson != null).FirstOrDefaultAsync(ct);
        if (review != null)
        {
            try
            {
                var result = JsonSerializer.Deserialize<CodeReviewResult>(review.ResultJson!, CodeReviewService.Json);
                if (result != null)
                {
                    raterSummary = EmployeeText.Clean(result.Summary) is { Length: > 0 } sm ? sm : null;
                    learn = result.Improvements.Select(n => EmployeeText.Clean(n.Learn)).Where(x => x.Length > 0).Distinct().Take(3).ToList();
                }
            }
            catch (JsonException) { }
        }

        var thisWeek = states.Count(s => s.Latest.CreatedAt >= from);
        return new EmployeeDigestModel(
            e.FullName, DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(from, Zone)), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(to, Zone).AddSeconds(-1)),
            thisWeek, states.Sum(s => s.Diff?.Fixed.Count ?? 0), states.Sum(s => s.Diff?.Added.Count ?? 0), open.Count,
            top, fixedItems, adviceItems, advice.Count, raterSummary, learn, $"{baseUrl}/employees/{e.Id}");
    }

    public async Task<ManagerDigestModel> BuildManagerAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var baseUrl = await BaseUrlAsync(ct);
        var runs = await _db.AnalysisRuns.AsNoTracking().Where(r => r.CompletedAt >= from && r.CompletedAt < to).Select(r => r.Status).ToListAsync(ct);
        var analyzed = await _db.Assessments.AsNoTracking().Where(a => a.CreatedAt >= from && a.CreatedAt < to)
            .Select(a => a.EmployeeId).Distinct().ToListAsync(ct);
        var employees = await _db.Employees.AsNoTracking().Where(e => analyzed.Contains(e.Id)).ToListAsync(ct);

        var rows = new List<ManagerDigestRow>();
        var latestIds = new List<int>();
        foreach (var e in employees)
        {
            var states = await RepoStatesAsync(e.Id, from, to, ct);
            var ids = states.Select(s => s.Latest.Id).ToList();
            latestIds.AddRange(ids);
            var critical = await _db.EvidenceItems.CountAsync(x => ids.Contains(x.AssessmentId) && !x.IsPositive && x.Severity == "Critical", ct);
            rows.Add(new ManagerDigestRow(e.FullName, states.Sum(s => s.Diff?.Fixed.Count ?? 0), states.Sum(s => s.Diff?.Added.Count ?? 0),
                critical, $"{baseUrl}/employees/{e.Id}"));
        }
        var risks = await _db.EvidenceItems.AsNoTracking()
            .Where(x => latestIds.Contains(x.AssessmentId) && !x.IsPositive && (x.Severity == "Critical" || x.Severity == "Major"))
            .GroupBy(x => x.RuleId).Select(g => new { RuleId = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).Take(5).ToListAsync(ct);
        var reviews = await _db.CodeReviews.CountAsync(r => r.Status == ReviewStatus.Completed && r.CompletedAt >= from && r.CompletedAt < to && r.ReusedFromId == null, ct);

        return new ManagerDigestModel(
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(from, Zone)), DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(to, Zone).AddSeconds(-1)),
            runs.Count(s => s == RunStatus.Completed), runs.Count(s => s == RunStatus.Failed), employees.Count,
            rows.Sum(r => r.Fixed), rows.Sum(r => r.Added),
            rows.OrderByDescending(r => r.Added).ThenByDescending(r => r.OpenCritical).ThenBy(r => r.Name).Take(15).ToList(),
            risks.Select(r => new DigestItem(RuleCatalog.Title(r.RuleId), $"{r.Count} yerde")).ToList(), reviews, baseUrl + "/");
    }

    // ------------------------------------------------------------------------------------------------- preview / send

    public static (DateTime From, DateTime To) LastWeek(DateTime nowUtc) => (nowUtc.AddDays(-7), nowUtc);

    public async Task<OutgoingMail?> PreviewEmployeeAsync(int employeeId, CancellationToken ct)
    {
        var e = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(x => x.Id == employeeId, ct);
        if (e == null) return null;
        var (from, to) = LastWeek(DateTime.UtcNow);
        var model = await BuildEmployeeAsync(e, from, to, ct);
        return model == null ? null : DigestTemplates.Employee(await RecipientAsync(e, ct), model);
    }

    public async Task<OutgoingMail> PreviewManagerAsync(string to, CancellationToken ct)
    {
        var (from, until) = LastWeek(DateTime.UtcNow);
        return DigestTemplates.Manager(to, await BuildManagerAsync(from, until, ct));
    }

    /// <summary>Recipients of the next run (for the settings page).</summary>
    public async Task<(List<string> Employees, List<string> Managers)> RecipientsAsync(CancellationToken ct)
    {
        var employees = new List<string>();
        foreach (var e in await _db.Employees.AsNoTracking().Where(e => e.WeeklyDigest).OrderBy(e => e.FullName).ToListAsync(ct))
            if (MailSender.IsDeliverable(await RecipientAsync(e, ct))) employees.Add(e.FullName);
        var managers = new List<string>();
        if (await _settings.GetBoolAsync(SettingKeys.DigestManagers, true, ct))
            managers = (await _db.Users.AsNoTracking().Where(u => u.Role == Roles.Admin || u.Role == Roles.Manager).Select(u => u.Email).ToListAsync(ct))
                .Where(MailSender.IsDeliverable).OrderBy(x => x).ToList();
        return (employees, managers);
    }

    public async Task<DigestRunResult> SendWeeklyAsync(CancellationToken ct)
    {
        var (from, to) = LastWeek(DateTime.UtcNow);
        int sent = 0, failed = 0, skipped = 0;
        var messages = new List<string>();

        foreach (var e in await _db.Employees.AsNoTracking().Where(e => e.WeeklyDigest).ToListAsync(ct))
        {
            var address = await RecipientAsync(e, ct);
            if (!MailSender.IsDeliverable(address)) { skipped++; continue; }
            var model = await BuildEmployeeAsync(e, from, to, ct);
            if (model == null) { skipped++; continue; }   // never analysed: nothing to report
            var r = await _mail.SendAsync(DigestTemplates.Employee(address, model), ct);
            if (r.Ok) sent++; else { failed++; messages.Add(r.Message); }
        }

        if (await _settings.GetBoolAsync(SettingKeys.DigestManagers, true, ct))
        {
            var managers = (await _db.Users.AsNoTracking().Where(u => u.Role == Roles.Admin || u.Role == Roles.Manager).Select(u => u.Email).ToListAsync(ct))
                .Where(MailSender.IsDeliverable).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (managers.Count > 0)
            {
                var model = await BuildManagerAsync(from, to, ct);
                foreach (var m in managers)
                {
                    var r = await _mail.SendAsync(DigestTemplates.Manager(m, model), ct);
                    if (r.Ok) sent++; else { failed++; messages.Add(r.Message); }
                }
            }
        }

        var (smtp, _) = await _mail.DescribeAsync(ct);
        var summary = $"{sent} e-posta {(smtp ? "gönderildi" : "outbox klasörüne yazıldı")}" +
                      (failed > 0 ? $", {failed} başarısız" : "") + (skipped > 0 ? $", {skipped} atlandı (analiz yok / geçersiz adres)" : "") + ".";
        messages.Insert(0, summary);
        var result = new DigestRunResult(DateTime.UtcNow, sent, failed, skipped, messages);
        await _settings.SetAsync(SettingKeys.DigestLastRun, result.At.ToString("O"), "digest", ct);
        await _settings.SetAsync(SettingKeys.DigestLastResult, string.Join(" ", messages.Take(4)), "digest", ct);
        _logger.LogInformation("Weekly digest: {Summary}", summary);
        return result;
    }
}

/// <summary>Sends the weekly summary on the configured day and hour (Europe/Istanbul), at most once a day.</summary>
public sealed class DigestWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<DigestWorker> _logger;

    public DigestWorker(IServiceScopeFactory scopes, ILogger<DigestWorker> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    /// <summary>True when the weekly mail is due: right day, at/after the hour, and not sent yet today (local time).</summary>
    public static bool IsDue(DateTime nowLocal, int day, int hour, DateTime? lastRunLocal) =>
        (int)nowLocal.DayOfWeek == day && nowLocal.Hour >= hour && (lastRunLocal == null || lastRunLocal.Value.Date < nowLocal.Date);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var settings = scope.ServiceProvider.GetRequiredService<SettingsService>();
                if (await settings.GetBoolAsync(SettingKeys.DigestEnabled, false, stoppingToken))
                {
                    var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, DigestService.Zone);
                    var day = await settings.GetIntAsync(SettingKeys.DigestDay, 1, 0, 6, stoppingToken);
                    var hour = await settings.GetIntAsync(SettingKeys.DigestHour, 9, 0, 23, stoppingToken);
                    DateTime? last = DateTime.TryParse(await settings.GetAsync(SettingKeys.DigestLastRun, stoppingToken), null,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var l) ? TimeZoneInfo.ConvertTimeFromUtc(l.ToUniversalTime(), DigestService.Zone) : null;
                    if (IsDue(now, day, hour, last))
                        await scope.ServiceProvider.GetRequiredService<DigestService>().SendWeeklyAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Weekly digest failed");
            }
            await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
        }
    }
}
