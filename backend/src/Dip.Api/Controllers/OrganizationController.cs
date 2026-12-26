using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Controllers;

public record DepartmentRequest([Required, MaxLength(200)] string Name);
public record TeamRequest([Required, MaxLength(200)] string Name, int DepartmentId);
public record EmployeeRequest(
    [Required, MaxLength(200)] string FullName,
    [Required, EmailAddress, MaxLength(200)] string Email,
    [MaxLength(2000)] string? GitEmails,
    [MaxLength(200)] string? Position,
    [Required] string Level,
    [MaxLength(40)] string? Specialty,
    int? TeamId,
    [MaxLength(200)] string? LoginPassword,
    [MaxLength(39)] string? GitHubUsername = null,
    [MaxLength(40)] string? AiTool = null,
    [MaxLength(200)] string? AiAccount = null,
    [MaxLength(40)] string? Editor = null,
    [MaxLength(200)] string? EditorAccount = null,
    [MaxLength(200)] string? WakaTimeApiKey = null,
    bool? AiReviewConsent = null,
    bool? WeeklyDigest = null);

[ApiController]
[Route("api/departments")]
[Authorize(Policy = Policies.Manager)]
public class DepartmentsController : ControllerBase
{
    private readonly DipDbContext _db;
    public DepartmentsController(DipDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _db.Departments.AsNoTracking().OrderBy(d => d.Name)
            .Select(d => new { d.Id, d.Name, Teams = d.Teams.OrderBy(t => t.Name).Select(t => new { t.Id, t.Name, EmployeeCount = t.Employees.Count }) })
            .ToListAsync(ct));

    [HttpPost]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Create(DepartmentRequest req, CancellationToken ct)
    {
        var d = new Department { Name = req.Name.Trim() };
        _db.Departments.Add(d);
        await _db.SaveChangesAsync(ct);
        return Ok(new { d.Id, d.Name });
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var d = await _db.Departments.Include(x => x.Teams).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d == null) return NotFound();
        if (d.Teams.Count > 0) return BadRequest(new { message = "Önce departmandaki takımları silin." });
        _db.Departments.Remove(d);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/teams")]
[Authorize]
public class TeamsController : ControllerBase
{
    private readonly DipDbContext _db;
    public TeamsController(DipDbContext db) => _db = db;

    [HttpPost]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Create(TeamRequest req, CancellationToken ct)
    {
        if (!await _db.Departments.AnyAsync(d => d.Id == req.DepartmentId, ct)) return BadRequest(new { message = "Departman bulunamadı." });
        var t = new Team { Name = req.Name.Trim(), DepartmentId = req.DepartmentId };
        _db.Teams.Add(t);
        await _db.SaveChangesAsync(ct);
        return Ok(new { t.Id, t.Name, t.DepartmentId });
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var t = await _db.Teams.FindAsync(new object[] { id }, ct);
        if (t == null) return NotFound();
        _db.Teams.Remove(t);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/employees")]
[Authorize]
public class EmployeesController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AuditService _audit;
    private readonly AnalysisServiceClient _analysis;
    private readonly RepoSecretProtector _secrets;
    private readonly GitHubClient _github;
    private readonly SettingsService _settings;
    private readonly IntegrationSyncService _sync;

    public EmployeesController(DipDbContext db, AuditService audit, AnalysisServiceClient analysis, RepoSecretProtector secrets,
        GitHubClient github, SettingsService settings, IntegrationSyncService sync)
    {
        _db = db;
        _audit = audit;
        _analysis = analysis;
        _secrets = secrets;
        _github = github;
        _settings = settings;
        _sync = sync;
    }

    /// <summary>Employee list with their latest assessment headline metrics.</summary>
    [HttpGet]
    [Authorize(Policy = Policies.Manager)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var employees = await _db.Employees.AsNoTracking().Include(e => e.Team).ThenInclude(t => t!.Department)
            .OrderBy(e => e.FullName).ToListAsync(ct);
        var latest = await LatestAssessments(ct);
        await _audit.LogAsync("ListEmployees", "Employee", null, ct);
        return Ok(employees.Select(e =>
        {
            latest.TryGetValue(e.Id, out var a);
            return new
            {
                e.Id, e.FullName, e.Email, GitEmails = VisibleGitEmails(e), e.Position, e.Level, e.Specialty, e.TeamId,
                e.GitHubUsername, e.AiTool, e.AiAccount, e.Editor, e.EditorAccount, e.AiReviewConsent, e.WeeklyDigest, HasWakaTimeKey = e.WakaTimeKeyProtected != null,
                Team = e.Team?.Name,
                Department = e.Team?.Department?.Name,
                Latest = a == null ? null : new
                {
                    a.Id, a.CreatedAt, a.CodeQualityScore, a.BenchmarkFit, a.BenchmarkWeightedScore, a.AiUsageRatio,
                    a.AiReviewRatio, a.AiDependency, a.Confidence, a.SuggestedLevel, a.AiCodeScore, a.HumanCodeScore,
                    Weakest = a.Skills.Where(s => s.Score.HasValue).OrderBy(s => s.Score).Take(2)
                        .Select(s => new { s.Skill, s.Score, s.FindingCount })
                }
            };
        }));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        if (!User.CanViewEmployee(id)) return Forbid();
        var e = await _db.Employees.AsNoTracking().Include(x => x.Team).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e == null) return NotFound();
        await _audit.LogAsync("ViewEmployee", "Employee", id, ct);
        if (!User.IsManagerOrAdmin()) return Ok(new { e.Id, e.FullName, e.Email, Team = e.Team?.Name });   // no level / position for the employee
        return Ok(Dto(e));
    }

    private static object Dto(Employee e) => new
    {
        e.Id, e.FullName, e.Email, GitEmails = VisibleGitEmails(e), e.Position, e.Level, e.Specialty, e.TeamId, Team = e.Team?.Name,
        Accounts = AccountsDto(e)
    };

    /// <summary>Anonymized external contributors: their real commit e-mails are kept only for matching and never shown.</summary>
    private const string HiddenEmails = "(gizli)";
    private static bool IsAnonymized(Employee e) => e.Position == Dip.Analysis.AuthorAlias.Position;
    private static string VisibleGitEmails(Employee e) => IsAnonymized(e) && e.GitEmails.Length > 0 ? HiddenEmails : e.GitEmails;

    private static object AccountsDto(Employee e) => new
    {
        e.GitHubUsername, e.GitHubUserId, e.GitHubVerifiedAt, e.AiTool, e.AiAccount, e.Editor, e.EditorAccount,
        HasWakaTimeKey = e.WakaTimeKeyProtected != null, e.AiReviewConsent, e.AiReviewConsentAt, e.WeeklyDigest,
        DiscoveredEmails = IsAnonymized(e) ? Array.Empty<string>() : e.DiscoveredEmails.Split(',', StringSplitOptions.RemoveEmptyEntries)
    };

    /// <summary>The signed-in employee's own record (Hesabım).</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = User.EmployeeId();
        if (id == null) return NotFound(new { message = "Bu kullanıcı bir çalışan kaydına bağlı değil." });
        var e = await _db.Employees.AsNoTracking().Include(x => x.Team).FirstOrDefaultAsync(x => x.Id == id, ct);
        return e == null ? NotFound() : Ok(new { e.Id, e.FullName, e.Email, Team = e.Team?.Name });
    }

    /// <summary>
    /// Transparency for the signed-in employee: which data about them is collected, from where, and the state of the
    /// Rater (EvalOps) review they consented to (Hesabım → "Hakkımda toplanan veriler").
    /// </summary>
    [HttpGet("me/data")]
    public async Task<IActionResult> MyData([FromServices] CodeReviewService reviews, CancellationToken ct)
    {
        var id = User.EmployeeId();
        if (id == null) return NotFound(new { message = "Bu kullanıcı bir çalışan kaydına bağlı değil." });
        var e = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e == null) return NotFound();

        var assessments = await _db.Assessments.AsNoTracking().Where(a => a.EmployeeId == e.Id)
            .Select(a => new { a.Id, a.CreatedAt, Repository = a.AnalysisRun!.Repository!.Name }).OrderByDescending(a => a.Id).ToListAsync(ct);
        var lastReview = await _db.CodeReviews.AsNoTracking().Where(r => r.EmployeeId == e.Id).OrderByDescending(r => r.Id)
            .Select(r => new { r.Status, r.CompletedAt, r.SnippetCount, r.LinesSent, r.AssessmentId }).FirstOrDefaultAsync(ct);
        var completedReviews = await _db.CodeReviews.CountAsync(r => r.EmployeeId == e.Id && r.Status == ReviewStatus.Completed, ct);
        var openPlan = assessments.Count == 0 ? 0 : await _db.Recommendations.CountAsync(r => r.AssessmentId == assessments[0].Id && !r.Completed, ct);
        var cfg = await reviews.GetConfigAsync(ct);

        return Ok(new
        {
            Analysis = new
            {
                Assessments = assessments.Count,
                LatestAssessmentId = assessments.FirstOrDefault()?.Id,
                LastAt = assessments.FirstOrDefault()?.CreatedAt,
                Repositories = assessments.Select(a => a.Repository).Where(n => n != null).Distinct().Take(10),
                OpenPlanItems = openPlan
            },
            Rater = new
            {
                Active = cfg.Enabled && cfg.KeyConfigured,
                cfg.RequireConsent,
                Consent = e.AiReviewConsent,
                ConsentAt = e.AiReviewConsentAt,
                WeeklyDigest = e.WeeklyDigest,
                Completed = completedReviews,
                Last = lastReview
            }
        });
    }

    public sealed record ConsentRequest(bool Consent);

    /// <summary>The signed-in employee gives or withdraws the Rater (EvalOps) consent (the only setting employees change).</summary>
    [HttpPut("me/consent")]
    public async Task<IActionResult> UpdateMyConsent(ConsentRequest req, CancellationToken ct)
    {
        var id = User.EmployeeId();
        if (id == null) return NotFound(new { message = "Bu kullanıcı bir çalışan kaydına bağlı değil." });
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e == null) return NotFound();
        if (e.AiReviewConsent != req.Consent)
        {
            e.AiReviewConsent = req.Consent;
            e.AiReviewConsentAt = req.Consent ? DateTime.UtcNow : null;
            await _db.SaveChangesAsync(ct);
            await _audit.LogAsync(req.Consent ? "GiveReviewConsent" : "WithdrawReviewConsent", "Employee", e.Id, ct);
        }
        return Ok(new { e.AiReviewConsent, e.AiReviewConsentAt });
    }

    public sealed record DigestRequest(bool Enabled);

    /// <summary>The signed-in employee turns the weekly summary e-mail on or off.</summary>
    [HttpPut("me/digest")]
    public async Task<IActionResult> UpdateMyDigest(DigestRequest req, CancellationToken ct)
    {
        var id = User.EmployeeId();
        if (id == null) return NotFound(new { message = "Bu kullanıcı bir çalışan kaydına bağlı değil." });
        var e = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e == null) return NotFound();
        if (e.WeeklyDigest != req.Enabled)
        {
            e.WeeklyDigest = req.Enabled;
            await _db.SaveChangesAsync(ct);
            await _audit.LogAsync(req.Enabled ? "DigestOn" : "DigestOff", "Employee", e.Id, ct);
        }
        return Ok(new { e.WeeklyDigest });
    }

    /// <summary>Looks up a GitHub account (public profile) so the user can confirm it is the right person.</summary>
    [HttpGet("github-lookup")]
    [Authorize(Policy = Policies.Manager)]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicies.Heavy)]
    public async Task<IActionResult> GitHubLookup([FromQuery] string username, CancellationToken ct)
    {
        if (!GitHubClient.IsValidLogin(username)) return BadRequest(new { message = "Geçerli bir GitHub kullanıcı adı girin." });
        try
        {
            var user = await _github.GetUserAsync(username.Trim(), await _settings.GetAsync(SettingKeys.GitHubToken, ct), ct);
            return user == null ? NotFound(new { message = "GitHub'da bu kullanıcı bulunamadı." }) : Ok(user);
        }
        catch (IntegrationException ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = ex.Message });
        }
    }

    /// <summary>AI tool and editor activity imported from the vendors (last N days) plus git-based AI attribution.</summary>
    [HttpGet("{id:int}/ai-usage")]
    [Authorize(Policy = Policies.Manager)]   // employees only see their report (feedback, findings, recommendations)
    public async Task<IActionResult> AiUsage(int id, [FromQuery] int days = 30, CancellationToken ct = default)
    {
        if (!User.CanViewEmployee(id)) return Forbid();
        var e = await _db.Employees.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e == null) return NotFound();
        days = Math.Clamp(days, 7, 180);
        var since = DateTime.UtcNow.Date.AddDays(-days);
        var records = await _db.AiUsageRecords.AsNoTracking().Where(r => r.EmployeeId == id && r.Date >= since).OrderBy(r => r.Date).ToListAsync(ct);
        var sources = records.Where(r => r.Source != IntegrationSyncService.SourceWakaTime).GroupBy(r => r.Source).Select(g => new
        {
            Source = g.Key,
            ActiveDays = g.Count(r => r.Sessions > 0 || r.LinesAdded > 0),
            Sessions = g.Sum(r => r.Sessions),
            LinesAdded = g.Sum(r => r.LinesAdded),
            LinesRemoved = g.Sum(r => r.LinesRemoved),
            Commits = g.Sum(r => r.Commits),
            PullRequests = g.Sum(r => r.PullRequests),
            Accepted = g.Sum(r => r.SuggestionsAccepted),
            Rejected = g.Sum(r => r.SuggestionsRejected),
            AcceptRate = g.Sum(r => r.SuggestionsAccepted + r.SuggestionsRejected) == 0 ? (double?)null
                : Math.Round((double)g.Sum(r => r.SuggestionsAccepted) / g.Sum(r => r.SuggestionsAccepted + r.SuggestionsRejected), 3),
            Tokens = g.Sum(r => r.Tokens),
            LastActivityAt = g.Max(r => r.LastActivityAt),
            Editor = g.OrderByDescending(r => r.Date).Select(r => r.Editor).FirstOrDefault(x => x != null),
            Daily = g.Select(r => new { Date = r.Date.ToString("yyyy-MM-dd"), r.Sessions, r.LinesAdded, r.LinesRemoved })
        }).ToList();
        var waka = records.Where(r => r.Source == IntegrationSyncService.SourceWakaTime).ToList();
        object? editor = null;
        if (waka.Count > 0)
        {
            var languages = new Dictionary<string, int>();
            var editors = new Dictionary<string, int>();
            foreach (var r in waka.Where(r => r.DetailsJson != null))
            {
                using var doc = JsonDocument.Parse(r.DetailsJson!);
                foreach (var (name, dict) in new[] { ("languages", languages), ("editors", editors) })
                    if (doc.RootElement.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
                        foreach (var x in arr.EnumerateArray())
                            if (x.TryGetProperty("name", out var n) && x.TryGetProperty("seconds", out var sec) && n.GetString() is { } key)
                                dict[key] = dict.GetValueOrDefault(key) + sec.GetInt32();
            }
            editor = new
            {
                TotalSeconds = waka.Sum(r => r.CodingSeconds),
                ActiveDays = waka.Count(r => r.CodingSeconds > 0),
                DailyAverageSeconds = (int)waka.Average(r => r.CodingSeconds),
                Languages = languages.OrderByDescending(kv => kv.Value).Take(8).Select(kv => new { Name = kv.Key, Seconds = kv.Value }),
                Editors = editors.OrderByDescending(kv => kv.Value).Take(5).Select(kv => new { Name = kv.Key, Seconds = kv.Value }),
                Daily = waka.Select(r => new { Date = r.Date.ToString("yyyy-MM-dd"), Seconds = r.CodingSeconds })
            };
        }
        var lastSync = await _settings.GetAsync(SettingKeys.SyncLastRun, ct);
        return Ok(new { Days = days, Accounts = AccountsDto(e), Sources = sources, EditorActivity = editor, LastSync = lastSync });
    }

    [HttpPost]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Create(EmployeeRequest req, CancellationToken ct)
    {
        var error = Validate(req);
        if (error != null) return BadRequest(new { message = error });
        var email = req.Email.Trim().ToLowerInvariant();
        if (await _db.Employees.AnyAsync(x => x.Email == email, ct)) return Conflict(new { message = "Bu e-posta ile çalışan var." });

        if (!string.IsNullOrWhiteSpace(req.LoginPassword) && PasswordPolicy.Validate(req.LoginPassword) is { } pwdError)
            return BadRequest(new { message = pwdError });

        var e = new Employee();
        Apply(e, req);
        e.WeeklyDigest = req.WeeklyDigest ?? false;
        await ApplyAccountsAsync(e, req.GitHubUsername, req.AiTool, req.AiAccount, req.Editor, req.EditorAccount, req.WakaTimeApiKey, req.AiReviewConsent ?? false, ct);
        _db.Employees.Add(e);
        await _db.SaveChangesAsync(ct);

        if (!string.IsNullOrWhiteSpace(req.LoginPassword) && !await _db.Users.AnyAsync(u => u.Email == email, ct))
        {
            _db.Users.Add(new AppUser { Email = email, PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.LoginPassword), Role = Roles.Employee, EmployeeId = e.Id, MustChangePassword = true });
            await _db.SaveChangesAsync(ct);
        }
        await _audit.LogAsync("CreateEmployee", "Employee", e.Id, ct);
        return Ok(new { e.Id });
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Update(int id, EmployeeRequest req, CancellationToken ct)
    {
        var error = Validate(req);
        if (error != null) return BadRequest(new { message = error });
        var e = await _db.Employees.FindAsync(new object[] { id }, ct);
        if (e == null) return NotFound();
        Apply(e, req);
        if (req.WeeklyDigest.HasValue) e.WeeklyDigest = req.WeeklyDigest.Value;
        await ApplyAccountsAsync(e, req.GitHubUsername, req.AiTool, req.AiAccount, req.Editor, req.EditorAccount, req.WakaTimeApiKey,
            req.AiReviewConsent ?? e.AiReviewConsent, ct);
        await _db.SaveChangesAsync(ct);
        await _sync.RelinkAsync(e, ct);
        await _audit.LogAsync("UpdateEmployee", "Employee", id, ct);
        return NoContent();
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var e = await _db.Employees.FindAsync(new object[] { id }, ct);
        if (e == null) return NotFound();
        var assessments = _db.Assessments.Where(a => a.EmployeeId == id);
        _db.EvidenceItems.RemoveRange(_db.EvidenceItems.Where(x => assessments.Select(a => a.Id).Contains(x.AssessmentId)));
        _db.SkillAssessments.RemoveRange(_db.SkillAssessments.Where(x => assessments.Select(a => a.Id).Contains(x.AssessmentId)));
        _db.Recommendations.RemoveRange(_db.Recommendations.Where(x => assessments.Select(a => a.Id).Contains(x.AssessmentId)));
        _db.Assessments.RemoveRange(assessments);
        _db.ClaudeSessions.RemoveRange(_db.ClaudeSessions.Where(s => s.EmployeeId == id));
        _db.CodeReviews.RemoveRange(_db.CodeReviews.Where(r => r.EmployeeId == id));
        _db.AiUsageRecords.RemoveRange(_db.AiUsageRecords.Where(r => r.EmployeeId == id));
        _db.CommitRecords.RemoveRange(_db.CommitRecords.Where(r => r.EmployeeId == id));
        _db.Employees.Remove(e);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("DeleteEmployee", "Employee", id, ct);
        return NoContent();
    }

    /// <summary>Upload Claude Code transcripts (*.jsonl from ~/.claude/projects) for an employee.</summary>
    [HttpPost("{id:int}/claude-logs")]
    [Authorize(Policy = Policies.Manager)]   // employees only see their report (feedback, findings, recommendations)
    [RequestSizeLimit(60 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 60 * 1024 * 1024)]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicies.Heavy)]
    public async Task<IActionResult> UploadClaudeLogs(int id, [FromForm] List<IFormFile> files, CancellationToken ct)
    {
        if (!(User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Manager) || User.EmployeeId() == id)) return Forbid();
        if (!await _db.Employees.AnyAsync(e => e.Id == id, ct)) return NotFound();
        if (files.Count == 0) return BadRequest(new { message = "Dosya seçilmedi." });

        var streams = files.Select(f => (f.FileName, f.OpenReadStream())).ToList();
        ClaudeParseResponse parsed;
        try
        {
            parsed = await _analysis.ParseClaudeLogsAsync(streams, ct);
        }
        finally
        {
            foreach (var (_, s) in streams) await s.DisposeAsync();
        }

        var existing = await _db.ClaudeSessions.Where(s => s.EmployeeId == id).ToDictionaryAsync(s => s.SessionId, ct);
        int added = 0, updated = 0;
        foreach (var s in parsed.Sessions)
        {
            if (!existing.TryGetValue(s.SessionId, out var entity))
            {
                entity = new ClaudeSession { EmployeeId = id, SessionId = s.SessionId };
                _db.ClaudeSessions.Add(entity);
                added++;
            }
            else updated++;

            entity.StartedAt = ParseUtc(s.StartedAt);
            entity.EndedAt = ParseUtc(s.EndedAt);
            entity.Project = s.Cwd;
            entity.GitBranch = s.GitBranch;
            entity.Prompts = s.Prompts;
            entity.PromptChars = s.PromptChars;
            entity.ToolUses = s.ToolUses;
            entity.EditToolUses = s.EditToolUses;
            entity.AiLinesWritten = s.AiLinesWritten;
            entity.InputTokens = s.InputTokens;
            entity.OutputTokens = s.OutputTokens;
            entity.FilesTouchedJson = JsonSerializer.Serialize(s.FilesTouched);
            entity.PromptPreviewsJson = JsonSerializer.Serialize(s.PromptPreviews);
            entity.ImportedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("ImportClaudeLogs", "Employee", id, ct);
        return Ok(new { added, updated, sessions = parsed.Sessions.Count });
    }

    /// <summary>Commit timeline of an employee (latest analysis of every repository) with weekly AI/manual activity.</summary>
    [HttpGet("{id:int}/commits")]
    [Authorize(Policy = Policies.Manager)]   // employees only see their report (feedback, findings, recommendations)
    public async Task<IActionResult> Commits(int id, [FromQuery] int take = 60, CancellationToken ct = default)
    {
        if (!User.CanViewEmployee(id)) return Forbid();
        var all = await _db.CommitRecords.AsNoTracking().Where(c => c.EmployeeId == id).OrderByDescending(c => c.Date).Take(5000).ToListAsync(ct);
        var repoNames = await _db.Repositories.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var weeks = all.GroupBy(c => c.Date.Date.AddDays(-(((int)c.Date.DayOfWeek + 6) % 7)))
            .OrderBy(g => g.Key).TakeLast(26)
            .Select(g => new
            {
                Week = g.Key.ToString("yyyy-MM-dd"),
                Ai = g.Count(c => c.AiTool != null),
                Manual = g.Count(c => c.AiTool == null),
                LinesAdded = g.Sum(c => c.LinesAdded)
            });
        await _audit.LogAsync("ViewCommits", "Employee", id, ct);
        return Ok(new
        {
            Total = all.Count,
            AiCommits = all.Count(c => c.AiTool != null),
            TestTouching = all.Count(c => c.TestFilesChanged > 0),
            Weeks = weeks,
            Commits = all.Take(Math.Clamp(take, 1, 500)).Select(c => new
            {
                c.Sha, c.Date, c.Title, c.AiTool, c.LinesAdded, c.LinesDeleted, c.FilesChanged, c.TestFilesChanged,
                Repository = repoNames.GetValueOrDefault(c.RepositoryId)
            })
        });
    }

    [HttpGet("{id:int}/claude-sessions")]
    [Authorize(Policy = Policies.Manager)]   // employees only see their report (feedback, findings, recommendations)
    public async Task<IActionResult> ClaudeSessions(int id, CancellationToken ct)
    {
        if (!User.CanViewEmployee(id)) return Forbid();
        var sessions = await _db.ClaudeSessions.AsNoTracking().Where(s => s.EmployeeId == id)
            .OrderByDescending(s => s.StartedAt).Take(200).ToListAsync(ct);
        await _audit.LogAsync("ViewClaudeSessions", "Employee", id, ct);
        return Ok(sessions.Select(s => new
        {
            s.Id, s.SessionId, s.StartedAt, s.EndedAt, s.Project, s.GitBranch, s.Prompts, s.ToolUses, s.EditToolUses,
            s.AiLinesWritten, s.InputTokens, s.OutputTokens,
            FilesTouched = JsonSerializer.Deserialize<List<string>>(s.FilesTouchedJson),
            PromptPreviews = JsonSerializer.Deserialize<List<string>>(s.PromptPreviewsJson)
        }));
    }

    private static DateTime? ParseUtc(string? s) =>
        DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc)
            : null;

    private static string? Validate(EmployeeRequest req) =>
        !Levels.Ordered.Contains(req.Level) ? $"Seviye şunlardan biri olmalı: {string.Join(", ", Levels.Ordered)}" :
        ValidateAccounts(req.GitHubUsername, req.AiTool, req.Editor);

    private static string? ValidateAccounts(string? gitHub, string? aiTool, string? editor)
    {
        if (!string.IsNullOrWhiteSpace(gitHub) && !GitHubClient.IsValidLogin(gitHub.Trim().TrimStart('@')))
            return "GitHub kullanıcı adı geçersiz (harf, rakam ve tire; en fazla 39 karakter).";
        if (!string.IsNullOrWhiteSpace(aiTool) && !AiTools.All.ContainsKey(aiTool)) return "Bilinmeyen AI aracı.";
        if (!string.IsNullOrWhiteSpace(editor) && !Editors.All.ContainsKey(editor)) return "Bilinmeyen editör.";
        return null;
    }

    /// <summary>
    /// Applies the developer accounts. A changed GitHub username is looked up to store its numeric id (needed for the
    /// id+login@users.noreply.github.com commit addresses). The WakaTime key is write-only: null keeps it, "" removes it.
    /// </summary>
    private async Task ApplyAccountsAsync(Employee e, string? gitHub, string? aiTool, string? aiAccount, string? editor, string? editorAccount,
        string? wakaKey, bool consent, CancellationToken ct)
    {
        var login = string.IsNullOrWhiteSpace(gitHub) ? null : gitHub.Trim().TrimStart('@');
        if (!string.Equals(login, e.GitHubUsername, StringComparison.OrdinalIgnoreCase))
        {
            e.GitHubUsername = login;
            e.GitHubUserId = null;
            e.GitHubVerifiedAt = null;
            e.DiscoveredEmails = "";
            if (login != null)
            {
                try
                {
                    var user = await _github.GetUserAsync(login, await _settings.GetAsync(SettingKeys.GitHubToken, ct), ct);
                    if (user != null)
                    {
                        e.GitHubUsername = user.Login;
                        e.GitHubUserId = user.Id;
                        e.GitHubVerifiedAt = DateTime.UtcNow;
                    }
                }
                catch (IntegrationException)
                {
                    // offline / rate limited: the username is kept and verified at the next change
                }
            }
        }
        e.AiTool = string.IsNullOrWhiteSpace(aiTool) ? null : aiTool;
        e.AiAccount = string.IsNullOrWhiteSpace(aiAccount) ? null : aiAccount.Trim().ToLowerInvariant();
        e.Editor = string.IsNullOrWhiteSpace(editor) ? null : editor;
        e.EditorAccount = string.IsNullOrWhiteSpace(editorAccount) ? null : editorAccount.Trim();
        if (wakaKey != null) e.WakaTimeKeyProtected = _secrets.Protect(string.IsNullOrWhiteSpace(wakaKey) ? null : wakaKey.Trim());
        if (consent != e.AiReviewConsent)
        {
            e.AiReviewConsent = consent;
            e.AiReviewConsentAt = consent ? DateTime.UtcNow : null;
        }
    }

    private static void Apply(Employee e, EmployeeRequest req)
    {
        e.FullName = req.FullName.Trim();
        e.Email = req.Email.Trim().ToLowerInvariant();
        if (req.GitEmails?.Trim() != HiddenEmails)   // the edit form sends the placeholder back unchanged: keep the real e-mails
            e.GitEmails = string.Join(",", (req.GitEmails ?? "").Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToLowerInvariant()).Distinct());
        e.Position = req.Position?.Trim() ?? "";
        e.Level = req.Level;
        e.Specialty = string.IsNullOrWhiteSpace(req.Specialty) ? Specialties.Auto : req.Specialty.Trim().ToLowerInvariant();
        e.TeamId = req.TeamId;
    }

    private async Task<Dictionary<int, Assessment>> LatestAssessments(CancellationToken ct)
    {
        var latestIds = await _db.Assessments.GroupBy(a => a.EmployeeId).Select(g => g.Max(a => a.Id)).ToListAsync(ct);
        return await _db.Assessments.AsNoTracking().Include(a => a.Skills).Where(a => latestIds.Contains(a.Id)).ToDictionaryAsync(a => a.EmployeeId, ct);
    }
}
