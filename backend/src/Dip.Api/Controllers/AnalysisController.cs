using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Dip.Analysis;
using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Controllers;

public record RepositoryRequest([Required, MaxLength(200)] string Name, string? Url, string? LocalPath, string? Branch,
    [MaxLength(500)] string? AccessToken = null, bool AnonymizeAuthors = false);
public record PrivacyRequest(bool AnonymizeAuthors);
public record TokenRequest([MaxLength(500)] string? AccessToken);
public record ScheduleRequest(int? Hours);
public record BenchmarkRequest([Required] string Name, [Range(1, 100)] int TargetScore, Dictionary<string, double> Weights);

[ApiController]
[Route("api/repositories")]
[Authorize(Policy = Policies.Manager)]
public class RepositoriesController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AnalysisQueue _queue;
    private readonly AuditService _audit;
    private readonly RepoSecretProtector _secrets;
    private readonly RepositorySourceOptions _sources;
    private readonly IWebHostEnvironment _env;

    public RepositoriesController(DipDbContext db, AnalysisQueue queue, AuditService audit, RepoSecretProtector secrets,
        Microsoft.Extensions.Options.IOptions<RepositorySourceOptions> sources, IWebHostEnvironment env)
    {
        _db = db;
        _queue = queue;
        _audit = audit;
        _secrets = secrets;
        _sources = sources.Value;
        _env = env;
    }

    /// <summary>Returns an error message when the repository source is not allowed (SSRF / injection protection).</summary>
    private string? ValidateSource(string? url, string? localPath, string? branch)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            var e = RepositorySource.ValidateUrl(url.Trim(), _sources);
            if (e != null) return e;
        }
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            if (!User.IsInRole(Roles.Admin)) return "Yerel klasör yolunu yalnızca sistem yöneticisi ekleyebilir.";
            var e = RepositorySource.ValidateLocalPath(localPath.Trim(), _sources, _env.ContentRootPath);
            if (e != null) return e;
        }
        return string.IsNullOrWhiteSpace(branch) ? null : RepositorySource.ValidateBranch(branch.Trim());
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var repos = await _db.Repositories.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
        var lastRunIds = await _db.AnalysisRuns.GroupBy(r => r.RepositoryId).Select(g => g.Max(r => r.Id)).ToListAsync(ct);
        var lastRuns = await _db.AnalysisRuns.AsNoTracking().Where(r => lastRunIds.Contains(r.Id))
            .Select(x => new { x.Id, x.RepositoryId, x.Status, x.QueuedAt, x.CompletedAt, x.Error, x.AssessmentsCreated }).ToListAsync(ct);
        return Ok(repos.Select(r =>
        {
            var run = lastRuns.FirstOrDefault(x => x.RepositoryId == r.Id);
            return new
            {
                r.Id, r.Name, r.Url, r.LocalPath, r.Branch, r.LastAnalyzedAt, r.LastCommitSha, r.AutoAnalyzeHours, r.AnonymizeAuthors,
                HasAccessToken = r.AccessTokenProtected != null,
                NextAutoRunAt = r.AutoAnalyzeHours is > 0 ? (r.LastAnalyzedAt ?? DateTime.UtcNow).AddHours(r.AutoAnalyzeHours.Value) : (DateTime?)null,
                LastRun = run == null ? null : new { run.Id, run.Status, run.QueuedAt, run.CompletedAt, run.Error, run.AssessmentsCreated }
            };
        }));
    }

    [HttpPost]
    public async Task<IActionResult> Create(RepositoryRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Url) == string.IsNullOrWhiteSpace(req.LocalPath))
            return BadRequest(new { message = "Git URL'si veya yerel yol (yalnızca biri) girilmeli." });
        var sourceError = ValidateSource(req.Url, req.LocalPath, req.Branch);
        if (sourceError != null) return BadRequest(new { message = sourceError });
        if (!string.IsNullOrWhiteSpace(req.AccessToken) && !string.IsNullOrWhiteSpace(req.LocalPath))
            return BadRequest(new { message = "Erişim anahtarı yalnızca https:// repo adresleriyle kullanılabilir." });
        var repo = new GitRepository
        {
            Name = req.Name.Trim(),
            Url = string.IsNullOrWhiteSpace(req.Url) ? null : req.Url.Trim(),
            LocalPath = string.IsNullOrWhiteSpace(req.LocalPath) ? null : req.LocalPath.Trim(),
            Branch = string.IsNullOrWhiteSpace(req.Branch) ? null : req.Branch.Trim(),
            AccessTokenProtected = _secrets.Protect(req.AccessToken),
            AnonymizeAuthors = req.AnonymizeAuthors
        };
        _db.Repositories.Add(repo);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("CreateRepository", "Repository", repo.Id, ct);
        return Ok(new { repo.Id });
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var repo = await _db.Repositories.FindAsync(new object[] { id }, ct);
        if (repo == null) return NotFound();
        if (await _db.AnalysisRuns.AnyAsync(r => r.RepositoryId == id, ct))
            return BadRequest(new { message = "Analiz geçmişi olan repo silinemez." });
        _db.Repositories.Remove(repo);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Sets (or clears, when empty) the access token used to clone a private repository.</summary>
    [HttpPut("{id:int}/token")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> SetToken(int id, [FromBody] TokenRequest req, CancellationToken ct)
    {
        var repo = await _db.Repositories.FindAsync(new object[] { id }, ct);
        if (repo == null) return NotFound();
        if (!string.IsNullOrWhiteSpace(req.AccessToken) && (repo.Url == null || !repo.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return BadRequest(new { message = "Erişim anahtarı yalnızca https:// ile başlayan repo adreslerinde kullanılabilir." });
        repo.AccessTokenProtected = _secrets.Protect(req.AccessToken);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync(repo.AccessTokenProtected == null ? "ClearRepositoryToken" : "SetRepositoryToken", "Repository", id, ct);
        return NoContent();
    }

    /// <summary>
    /// Marks the repository as external (open-source): its non-employee authors are shown under pseudonyms. Turning it on also
    /// pseudonymizes the employees imported from it and the names already stored in its analyses (cannot be undone).
    /// </summary>
    [HttpPut("{id:int}/privacy")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Privacy(int id, [FromBody] PrivacyRequest req, [FromServices] AuthorAnonymizer anonymizer, CancellationToken ct)
    {
        var repo = await _db.Repositories.FindAsync(new object[] { id }, ct);
        if (repo == null) return NotFound();
        if (!req.AnonymizeAuthors)
        {
            repo.AnonymizeAuthors = false;   // future analyses show git names again; already anonymized records stay anonymous
            await _db.SaveChangesAsync(ct);
            await _audit.LogAsync("DisableAuthorAnonymization", "Repository", id, ct);
            return Ok(new { anonymizeAuthors = false, employees = 0 });
        }
        var result = await anonymizer.AnonymizeRepositoryAsync(repo, ct);
        await _audit.LogAsync("AnonymizeAuthors", "Repository", id, ct);
        return Ok(new { anonymizeAuthors = true, result.Employees, result.Runs, result.Assessments });
    }

    /// <summary>Hotspots, code health, knowledge distribution and churn from the latest completed analysis.</summary>
    [HttpGet("{id:int}/insights")]
    public async Task<IActionResult> Insights(int id, CancellationToken ct)
    {
        var repo = await _db.Repositories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (repo == null) return NotFound();
        var run = await _db.AnalysisRuns.AsNoTracking()
            .Where(r => r.RepositoryId == id && r.Status == RunStatus.Completed && r.InsightsJson != null)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        await _audit.LogAsync("ViewRepositoryInsights", "Repository", id, ct);
        return Ok(new
        {
            Repository = new { repo.Id, repo.Name, repo.Url, repo.LocalPath, repo.Branch, repo.AnonymizeAuthors },
            Run = run == null ? null : new { run.Id, run.CompletedAt, run.CommitSha, run.Commits, run.Files, run.Lines, run.Authors },
            Insights = run?.InsightsJson == null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(run.InsightsJson)
        });
    }

    /// <summary>Sets the automatic re-analysis interval (hours); null or 0 disables it.</summary>
    [HttpPut("{id:int}/schedule")]
    public async Task<IActionResult> Schedule(int id, [FromBody] ScheduleRequest req, CancellationToken ct)
    {
        var repo = await _db.Repositories.FindAsync(new object[] { id }, ct);
        if (repo == null) return NotFound();
        if (req.Hours is < 0 or > 24 * 30) return BadRequest(new { message = "Aralık 0-720 saat olmalı." });
        repo.AutoAnalyzeHours = req.Hours is > 0 ? req.Hours : null;
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("ScheduleRepository", "Repository", id, ct);
        return NoContent();
    }

    /// <summary>Queue an analysis of the repository. Poll GET /api/analysis-runs/{id} for status.</summary>
    [HttpPost("{id:int}/analyze")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicies.Heavy)]
    public async Task<IActionResult> Analyze(int id, CancellationToken ct)
    {
        var repository = await _db.Repositories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (repository == null) return NotFound();
        if (repository.Url != null && RepositorySource.ValidateUrl(repository.Url, _sources) is { } urlError)
            return BadRequest(new { message = urlError });
        if (repository.Branch != null && RepositorySource.ValidateBranch(repository.Branch) is { } branchError)
            return BadRequest(new { message = branchError });
        if (await _db.AnalysisRuns.AnyAsync(r => r.RepositoryId == id && (r.Status == RunStatus.Queued || r.Status == RunStatus.Running), ct))
            return Conflict(new { message = "Bu repo için zaten bekleyen bir analiz var." });
        var run = new AnalysisRun { RepositoryId = id, RequestedBy = User.Email() };
        _db.AnalysisRuns.Add(run);
        await _db.SaveChangesAsync(ct);
        await _queue.EnqueueAsync(run.Id, ct);
        await _audit.LogAsync("QueueAnalysis", "Repository", id, ct);
        return Accepted(new { runId = run.Id });
    }
}

[ApiController]
[Route("api/analysis-runs")]
[Authorize(Policy = Policies.Manager)]
public class AnalysisRunsController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AuditService _audit;

    public AnalysisRunsController(DipDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    /// <summary>
    /// Creates employees for git authors of a run that are not matched to anyone yet (bots are skipped).
    /// Re-run the analysis afterwards to assess them.
    /// </summary>
    [HttpPost("{id:int}/import-authors")]
    public async Task<IActionResult> ImportAuthors(int id, [FromQuery] int minCommits = 1, [FromServices] AuthorAnonymizer? anonymizer = null,
        CancellationToken ct = default)
    {
        var run = await _db.AnalysisRuns.AsNoTracking().Include(r => r.Repository).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run == null) return NotFound();
        var anonymize = run.Repository?.AnonymizeAuthors == true;
        int? externalTeam = anonymize && anonymizer != null ? await anonymizer.ExternalTeamIdAsync(ct) : null;
        var stats = await _db.GitAuthorStats.AsNoTracking()
            .Where(a => a.AnalysisRunId == id && a.EmployeeId == null && a.Commits >= minCommits)
            .OrderByDescending(a => a.Commits).ToListAsync(ct);

        var employees = await _db.Employees.ToListAsync(ct);
        var byEmail = new Dictionary<string, Employee>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in employees)
            foreach (var mail in e.AllEmails()) byEmail.TryAdd(mail, e);

        // One person often commits with several e-mails (work, personal, GitHub noreply): group by normalized name.
        var groups = stats
            .Where(a => !string.IsNullOrWhiteSpace(a.Email) && !IsBot(a.Name, a.Email))
            .GroupBy(a => string.IsNullOrWhiteSpace(a.Name) ? a.Email.Trim().ToLowerInvariant() : NormalizeName(a.Name))
            .ToList();

        var created = new List<object>();
        var linked = 0;
        foreach (var g in groups)
        {
            var emails = g.OrderByDescending(a => a.Commits).Select(a => a.Email.Trim().ToLowerInvariant()).Distinct().ToList();
            var existing = emails.Select(m => byEmail.GetValueOrDefault(m)).FirstOrDefault(e => e != null)
                           ?? employees.FirstOrDefault(e => NormalizeName(e.FullName) == g.Key);
            if (existing != null)
            {
                var extra = emails.Where(m => !byEmail.ContainsKey(m)).ToList();
                if (extra.Count == 0) continue;
                existing.GitEmails = string.Join(",", existing.GitEmails.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(extra).Distinct());
                foreach (var m in extra) byEmail[m] = existing;
                linked += extra.Count;
                continue;
            }

            var top = g.OrderByDescending(a => a.Commits).First();
            var emp = new Employee
            {
                FullName = string.IsNullOrWhiteSpace(top.Name) ? emails[0] : top.Name.Trim(),
                Email = emails[0],
                GitEmails = string.Join(",", emails.Skip(1)),
                Level = Levels.Mid,
                Specialty = Specialties.Auto,
                Position = AuthorAnonymizer.ImportedPosition
            };
            if (anonymize && externalTeam is int teamId)
                AuthorAnonymizer.Apply(emp, AuthorAlias.IsAlias(top.Name) ? top.Name.Trim() : AuthorAlias.For(top.Name, emails[0]), teamId);
            _db.Employees.Add(emp);
            employees.Add(emp);
            foreach (var m in emails) byEmail[m] = emp;
            created.Add(new { emp.FullName, emp.Email, emp.GitEmails, Commits = g.Sum(a => a.Commits) });
        }
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("ImportGitAuthors", "AnalysisRun", id, ct);
        return Ok(new { created = created.Count, linkedEmails = linked, employees = created });
    }

    private static string NormalizeName(string name) =>
        string.Join(' ', name.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool IsBot(string name, string email) =>
        name.Contains("[bot]", StringComparison.OrdinalIgnoreCase) ||
        email.Contains("[bot]", StringComparison.OrdinalIgnoreCase) ||
        email is "noreply@github.com" or "action@github.com" ||
        name.Equals("GitHub", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("dependabot", StringComparison.OrdinalIgnoreCase);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int take = 50, CancellationToken ct = default) =>
        Ok(await _db.AnalysisRuns.AsNoTracking().Include(r => r.Repository).OrderByDescending(r => r.Id).Take(Math.Clamp(take, 1, 200))
            .Select(r => new
            {
                r.Id, r.RepositoryId, Repository = r.Repository!.Name, r.Status, r.QueuedAt, r.StartedAt, r.CompletedAt, r.Error,
                r.Commits, r.Files, r.Lines, r.Authors, r.AssessmentsCreated, r.CommitSha, r.RequestedBy
            }).ToListAsync(ct));

    private const string HiddenEmail = "(gizli)";

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var r = await _db.AnalysisRuns.AsNoTracking().Include(x => x.Repository).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r == null) return NotFound();
        var authors = await _db.GitAuthorStats.AsNoTracking().Where(a => a.AnalysisRunId == id).OrderByDescending(a => a.Commits).ToListAsync(ct);
        var unmatched = r.UnmatchedAuthorsJson;
        if (r.Repository?.AnonymizeAuthors == true)
        {
            // external repository: people are shown only by pseudonym, e-mail addresses are hidden
            foreach (var a in authors) a.Email = HiddenEmail;
            var node = System.Text.Json.Nodes.JsonNode.Parse(unmatched) as System.Text.Json.Nodes.JsonArray;
            foreach (var item in node?.OfType<System.Text.Json.Nodes.JsonObject>() ?? Enumerable.Empty<System.Text.Json.Nodes.JsonObject>())
                if (item.ContainsKey("Email")) item["Email"] = HiddenEmail;
            unmatched = node?.ToJsonString() ?? "[]";
        }
        return Ok(new
        {
            r.Id, r.RepositoryId, Repository = r.Repository?.Name, r.Status, r.QueuedAt, r.StartedAt, r.CompletedAt, r.Error,
            r.Commits, r.Files, r.Lines, r.Authors, r.AssessmentsCreated, r.CommitSha, AnonymizeAuthors = r.Repository?.AnonymizeAuthors == true,
            UnmatchedAuthors = JsonSerializer.Deserialize<JsonElement>(unmatched),
            AuthorStats = authors
        });
    }
}

[ApiController]
[Route("api/assessments")]
[Authorize]
public class AssessmentsController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AuditService _audit;
    private readonly AnalysisServiceClient _analysis;

    public AssessmentsController(DipDbContext db, AuditService audit, AnalysisServiceClient analysis)
    {
        _db = db;
        _audit = audit;
        _analysis = analysis;
    }

    /// <summary>
    /// Source of a file that appears in this assessment's evidence, at the analysed commit, with blame per line.
    /// Only files referenced by the assessment can be opened (least privilege).
    /// </summary>
    [HttpGet("{id:int}/source")]
    public async Task<IActionResult> Source(int id, [FromQuery] string path, CancellationToken ct)
    {
        var a = await _db.Assessments.AsNoTracking().Include(x => x.Employee)
            .Include(x => x.AnalysisRun!).ThenInclude(r => r.Repository)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a == null) return NotFound();
        if (!User.CanViewEmployee(a.EmployeeId)) return Forbid();
        var repo = a.AnalysisRun?.Repository;
        if (repo == null) return NotFound();
        if (string.IsNullOrWhiteSpace(path) || path.Length > 500) return BadRequest(new { message = "Dosya yolu geçersiz." });
        var allowed = await _db.EvidenceItems.AnyAsync(e => e.AssessmentId == id && e.FilePath == path, ct);
        if (!allowed)
        {
            // files that were part of the Claude code review of this assessment can be opened too
            var snippetsJson = await _db.CodeReviews.Where(r => r.AssessmentId == id).Select(r => r.SnippetsJson).FirstOrDefaultAsync(ct);
            allowed = snippetsJson != null &&
                      (JsonSerializer.Deserialize<List<ReviewSnippet>>(snippetsJson, CodeReviewService.Json) ?? new()).Any(s => s.Path == path);
        }
        if (!allowed) return BadRequest(new { message = "Bu dosya bu değerlendirmenin kanıtları arasında yok." });

        GitFileView view;
        try
        {
            view = await _analysis.GetFileAsync(repo.Url, repo.LocalPath, repo.Branch, a.AnalysisRun!.CommitSha, path, ct,
                HttpContext.RequestServices.GetRequiredService<RepoSecretProtector>().Unprotect(repo.AccessTokenProtected));
        }
        catch (AnalysisServiceException ex)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<AssessmentsController>>().LogWarning("Source view failed: {Message}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "Kaynak kod analiz servisinden alınamadı. Repo erişimini kontrol edip tekrar deneyin." });
        }

        var emails = a.Employee?.AllEmails().ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
        var aiShas = view.Commits.Where(c => c.AiTool != null).Select(c => c.Sha).ToHashSet();
        var findings = await _db.EvidenceItems.AsNoTracking().Where(e => e.AssessmentId == id && e.FilePath == path)
            .OrderBy(e => e.Line).ToListAsync(ct);
        await _audit.LogAsync("ViewSource", "Assessment", id, ct);
        if (!User.IsManagerOrAdmin())
        {
            // Employees see the code and their findings; no AI markers and no other people's names / e-mails / commits.
            var own = view.Lines.Where(l => l.Email != null && emails.Contains(l.Email) && l.Sha != null).Select(l => l.Sha!).ToHashSet();
            return Ok(new
            {
                view.Path,
                view.Rev,
                Lines = view.Lines.Select(l =>
                {
                    var mine = l.Email != null && emails.Contains(l.Email);
                    return new { l.N, l.Text, Email = mine ? l.Email : null, Sha = mine ? l.Sha : null, IsAi = false, IsEmployee = mine };
                }),
                Commits = view.Commits.Where(c => own.Contains(c.Sha))
                    .Select(c => new { c.Sha, c.AuthorName, c.AuthorEmail, c.Date, c.Title, AiTool = (string?)null }),
                Findings = findings.Select(e => new
                {
                    e.Id, e.RuleId, Rule = RuleCatalog.Title(e.RuleId), Advice = RuleCatalog.Advice(e.RuleId), e.Skill, e.Severity,
                    e.IsPositive, IsAiLine = false, e.Line, e.Message
                }),
                Employee = true
            });
        }
        var hide = repo.AnonymizeAuthors;   // external repository: names as pseudonyms, no e-mail addresses
        return Ok(new
        {
            view.Path,
            view.Rev,
            Lines = view.Lines.Select(l => new
            {
                l.N, l.Text, Email = hide ? null : l.Email, l.Sha,
                IsAi = l.Sha != null && aiShas.Contains(l.Sha),
                IsEmployee = l.Email != null && emails.Contains(l.Email)
            }),
            Commits = view.Commits.Select(c => new
            {
                c.Sha,
                AuthorName = hide ? AuthorAlias.For(c.AuthorName, c.AuthorEmail) : c.AuthorName,
                AuthorEmail = hide ? "" : c.AuthorEmail,
                c.Date, c.Title, c.AiTool
            }),
            Findings = findings.Select(e => new
            {
                e.Id, e.RuleId, Rule = RuleCatalog.Title(e.RuleId), Advice = RuleCatalog.Advice(e.RuleId), e.Skill, e.Severity,
                e.IsPositive, e.IsAiLine, e.Line, e.Message
            })
        });
    }

    /// <summary>
    /// "Neler değişti": findings fixed and introduced since the previous analysis of the same person in the same repository
    /// (a different commit). Shown to the employee (progress) and to managers.
    /// </summary>
    [HttpGet("{id:int}/changes")]
    public async Task<IActionResult> Changes(int id, CancellationToken ct)
    {
        var a = await _db.Assessments.AsNoTracking().Include(x => x.AnalysisRun).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a == null) return NotFound();
        if (!User.CanViewEmployee(a.EmployeeId)) return Forbid();
        var repoId = a.AnalysisRun?.RepositoryId;
        var sha = a.AnalysisRun?.CommitSha;
        var previous = await _db.Assessments.AsNoTracking().Include(x => x.AnalysisRun)
            .Where(x => x.EmployeeId == a.EmployeeId && x.AnalysisRun!.RepositoryId == repoId && x.CreatedAt < a.CreatedAt &&
                        x.AnalysisRun.CommitSha != sha)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (previous == null) return Ok(new { Previous = (object?)null, Fixed = Array.Empty<object>(), Added = Array.Empty<object>(), FixedCount = 0, AddedCount = 0, Unchanged = 0 });

        async Task<List<DiffFinding>> Load(int assessmentId) => await _db.EvidenceItems.AsNoTracking()
            .Where(e => e.AssessmentId == assessmentId && !e.IsPositive)
            .Select(e => new DiffFinding(e.Id, e.RuleId, e.FilePath, e.Line, e.Message, e.Snippet, e.Severity)).ToListAsync(ct);
        var diff = FindingDiff.Compare(await Load(previous.Id), await Load(id));
        object Row(DiffFinding f) => new { f.Id, f.RuleId, Rule = RuleCatalog.Title(f.RuleId), f.FilePath, f.Line, f.Message, f.Severity };
        return Ok(new
        {
            Previous = new { previous.Id, previous.CreatedAt, CommitSha = previous.AnalysisRun?.CommitSha },
            Fixed = diff.Fixed.Take(100).Select(Row),
            Added = diff.Added.Take(100).Select(Row),
            FixedCount = diff.Fixed.Count,
            AddedCount = diff.Added.Count,
            diff.Unchanged
        });
    }

    /// <summary>History of an employee's assessments (for trend charts).</summary>
    [HttpGet("employee/{employeeId:int}")]
    public async Task<IActionResult> History(int employeeId, CancellationToken ct)
    {
        if (!User.CanViewEmployee(employeeId)) return Forbid();
        var list = await _db.Assessments.AsNoTracking().Include(a => a.Skills).Include(a => a.AnalysisRun!).ThenInclude(r => r.Repository)
            .Where(a => a.EmployeeId == employeeId).OrderBy(a => a.CreatedAt).ToListAsync(ct);
        await _audit.LogAsync("ViewAssessmentHistory", "Employee", employeeId, ct);
        // Re-analysing an unchanged commit produces an identical assessment; show only the latest one per repository + commit.
        var distinct = list
            .GroupBy(a => (a.AnalysisRun?.RepositoryId ?? 0, a.AnalysisRun?.CommitSha ?? $"run-{a.AnalysisRunId}"))
            .Select(g => g.OrderBy(a => a.CreatedAt).Last())
            .OrderBy(a => a.CreatedAt);
        if (!User.IsManagerOrAdmin())
        {
            // the employee sees how the number of their mistakes develops (no scores / levels)
            var ids = distinct.Select(a => a.Id).ToList();
            var counts = await _db.EvidenceItems.AsNoTracking().Where(e => ids.Contains(e.AssessmentId) && !e.IsPositive)
                .GroupBy(e => e.AssessmentId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            return Ok(distinct.Select(a => new
            {
                a.Id, a.CreatedAt, Repository = a.AnalysisRun?.Repository?.Name, CommitSha = a.AnalysisRun?.CommitSha,
                Mistakes = counts.GetValueOrDefault(a.Id)
            }));
        }
        return Ok(distinct.Select(a => new
        {
            a.Id, a.CreatedAt, Repository = a.AnalysisRun?.Repository?.Name, CommitSha = a.AnalysisRun?.CommitSha, a.CodeQualityScore, a.BenchmarkFit,
            a.AiUsageRatio, a.AiReviewRatio, a.Confidence,
            Skills = a.Skills.ToDictionary(s => s.Skill, s => s.Score)
        }));
    }

    /// <summary>Full, explainable report: scores + explanations + evidence + recommendations.</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var a = await _db.Assessments.AsNoTracking()
            .Include(x => x.Employee).Include(x => x.Benchmark).Include(x => x.Skills).Include(x => x.Recommendations)
            .Include(x => x.AnalysisRun!).ThenInclude(r => r.Repository)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a == null) return NotFound();
        if (!User.CanViewEmployee(a.EmployeeId)) return Forbid();

        var evidence = await _db.EvidenceItems.AsNoTracking().Where(e => e.AssessmentId == id)
            .OrderBy(e => e.IsPositive).ThenByDescending(e => e.Severity == "Critical" ? 3 : e.Severity == "Major" ? 2 : e.Severity == "Minor" ? 1 : 0)
            .ToListAsync(ct);
        await _audit.LogAsync("ViewAssessment", "Assessment", id, ct);
        if (!User.IsManagerOrAdmin()) return Ok(EmployeeView(a, evidence));

        Dictionary<string, double>? weights = a.Benchmark == null ? null : JsonSerializer.Deserialize<Dictionary<string, double>>(a.Benchmark.WeightsJson);
        return Ok(new
        {
            a.Id, a.CreatedAt, a.EmployeeId,
            Employee = new { a.Employee!.FullName, a.Employee.Position, a.Employee.Level, a.Employee.Specialty },
            Repository = a.AnalysisRun?.Repository?.Name,
            CommitSha = a.AnalysisRun?.CommitSha,
            a.ProductionLines, a.TestLines, a.Methods, a.Files,
            Languages = ParseCounts(a.LanguagesJson),
            Frameworks = ParseCounts(a.FrameworksJson),
            a.CodeQualityScore, a.Confidence, a.Summary,
            Benchmark = new
            {
                Name = a.Benchmark?.Name, Level = a.Benchmark?.Level, Target = a.Benchmark?.TargetScore, Weights = weights,
                Fit = a.BenchmarkFit, WeightedScore = a.BenchmarkWeightedScore, Coverage = a.BenchmarkCoverage,
                Status = a.BenchmarkStatus, Explanation = a.BenchmarkExplanation, a.SuggestedLevel
            },
            Ai = new
            {
                UsageRatio = a.AiUsageRatio, ReviewRatio = a.AiReviewRatio, RetentionRatio = a.AiRetentionRatio,
                ChurnRate = a.ChurnRate, AiChurnRate = a.AiChurnRate, HumanChurnRate = a.HumanChurnRate,
                Dependency = a.AiDependency, Explanation = a.AiExplanation, OwnedLines = a.ProductionLines + a.TestLines, a.AiOwnedLines,
                Comparison = new
                {
                    Status = a.AiComparisonStatus, AiScore = a.AiCodeScore, HumanScore = a.HumanCodeScore,
                    AiDensity = a.AiCodeDensity, HumanDensity = a.HumanCodeDensity, Explanation = a.AiComparisonExplanation
                }
            },
            Skills = a.Skills.OrderBy(s => SkillNames.TryParse(s.Skill, out var o) ? (int)o : 99).Select(s => new
            {
                s.Skill, s.Score, s.Confidence, s.Status, s.Explanation, s.FindingCount, s.PositiveCount,
                Weight = weights != null && weights.TryGetValue(s.Skill, out var w) ? w : 0,
                Breakdown = JsonSerializer.Deserialize<JsonElement>(string.IsNullOrEmpty(s.BreakdownJson) ? "[]" : s.BreakdownJson),
                s.OpportunityLines, s.Density, s.Bonus,
                HalfScoreDensity = SkillNames.TryParse(s.Skill, out var sk) && SkillEngine.HalfScoreDensity.TryGetValue(sk, out var hs) ? hs : (double?)null
            }),
            RuleAdvice = evidence.Select(e => e.RuleId).Distinct().ToDictionary(r => r, r => RuleCatalog.Advice(r)),
            Evidence = evidence.Select(e => new
            {
                e.Id, e.RuleId, Rule = RuleCatalog.Title(e.RuleId), e.Skill, e.Severity, e.IsPositive, e.IsAiLine, e.FilePath, e.Line, e.Message, e.Snippet
            }),
            Recommendations = a.Recommendations.OrderBy(r => r.Priority == "High" ? 0 : r.Priority == "Medium" ? 1 : 2)
                .Select(r => new { r.Id, r.Skill, r.Priority, r.Title, r.Detail, r.Completed, Source = r.Source == RecommendationSources.Rater ? RecommendationSources.Rater : RecommendationSources.Rule, r.FilePath, r.Line })
        });
    }

    /// <summary>
    /// What an employee sees of their own assessment: the feedback, their findings down to the code line and the
    /// recommendations. No level / benchmark / target information and no AI-usage metrics.
    /// </summary>
    private static object EmployeeView(Assessment a, List<Evidence> evidence) => new
    {
        a.Id, a.CreatedAt, a.EmployeeId,
        Repository = a.AnalysisRun?.Repository?.Name,
        CommitSha = a.AnalysisRun?.CommitSha,
        Summary = EmployeeSummary(a),
        Skills = a.Skills.Where(s => s.Score.HasValue)
            .OrderBy(s => SkillNames.TryParse(s.Skill, out var o) ? (int)o : 99)
            .Select(s => new { s.Skill, s.FindingCount, s.PositiveCount }),
        RuleAdvice = evidence.Select(e => e.RuleId).Distinct().ToDictionary(r => r, r => RuleCatalog.Advice(r)),
        Evidence = evidence.Select(e => new
        {
            e.Id, e.RuleId, Rule = RuleCatalog.Title(e.RuleId), e.Skill, e.Severity, e.IsPositive, e.FilePath, e.Line, e.Message, e.Snippet
        }),
        Recommendations = a.Recommendations.OrderBy(r => r.Priority == "High" ? 0 : r.Priority == "Medium" ? 1 : 2)
            .Select(r => new
            {
                r.Id, r.Skill, r.Priority, Title = EmployeeTitle(r), Detail = EmployeeDetail(r.Detail), r.Completed,
                Source = r.Source == RecommendationSources.Rater ? RecommendationSources.Rater : RecommendationSources.Rule, r.FilePath, r.Line
            })
    };

    /// <summary>Review notes for the employee: sentences about levels, scores or AI usage removed; empty notes dropped.</summary>
    private static IEnumerable<ReviewNote> EmployeeNotes(IEnumerable<ReviewNote> notes) => notes
        .Select(n => n with { Text = EmployeeText.Clean(n.Text), Learn = EmployeeText.Clean(n.Learn) is { Length: > 0 } l ? l : null })
        .Where(n => n.Text.Length > 0);

    private static string EmployeeTitle(Recommendation r)
    {
        var title = EmployeeText.Clean(r.Title);
        if (title.Length > 0) return title;
        return SkillNames.TryParse(r.Skill, out var sk) ? $"{SkillNames.Label(sk)}: gelişim adımı" : "Gelişim adımı";
    }

    private static readonly System.Text.RegularExpressions.Regex TargetSentence =
        new(@"^Skor \d+, hedef \d+ \(fark \d+\)\.\s*", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Rule-based plan items start with "Skor X, hedef Y (fark Z)." – the target comes from the level criteria, so employees do not see it.</summary>
    internal static string EmployeeDetail(string detail)
    {
        var cleaned = EmployeeText.Clean(TargetSentence.Replace(detail, ""));
        return cleaned.Length > 0 ? cleaned : "Ayrıntılar için Hatalarım sekmesindeki ilgili bulgulara bakın.";
    }

    /// <summary>Plain feedback sentence for the employee: strongest and weakest areas, without scores or level comparisons.</summary>
    internal static string EmployeeSummary(Assessment a)
    {
        var scored = a.Skills.Where(s => s.Score.HasValue).OrderByDescending(s => s.Score).ToList();
        if (scored.Count == 0) return "Henüz yeterli kod analiz edilemedi; daha fazla kod katkısından sonra değerlendirme oluşacak.";
        string L(string skill) => SkillNames.TryParse(skill, out var sk) ? SkillNames.Label(sk) : skill;
        var strong = scored.Take(2).Select(s => L(s.Skill));
        var weak = scored.AsEnumerable().Reverse().Take(2).Where(s => !scored.Take(2).Contains(s)).Select(s => L(s.Skill)).ToList();
        return $"Kodunda en güçlü olduğun alanlar: {string.Join(", ", strong)}." +
               (weak.Count > 0 ? $" Üzerinde çalışman önerilen alanlar: {string.Join(", ", weak)}." : "") +
               " Aşağıda hata yaptığın yerleri satır satır ve sana özel tavsiyeleri görebilirsin.";
    }

    internal static Dictionary<string, int> ParseCounts(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, int>();
        try { return JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? new Dictionary<string, int>(); }
        catch (JsonException) { return new Dictionary<string, int>(); }
    }

    /// <summary>Claude code review of this assessment: status, the code pieces that were sent and the validated result.</summary>
    [HttpGet("{id:int}/code-review")]
    public async Task<IActionResult> GetCodeReview(int id, [FromServices] CodeReviewService reviews, CancellationToken ct)
    {
        var a = await _db.Assessments.AsNoTracking().Include(x => x.Skills).Include(x => x.Employee).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a == null) return NotFound();
        if (!User.CanViewEmployee(a.EmployeeId)) return Forbid();
        var cfg = await reviews.GetConfigAsync(ct);
        var r = await _db.CodeReviews.AsNoTracking().FirstOrDefaultAsync(x => x.AssessmentId == id, ct);
        CodeReviewResult? result = null;
        if (r?.ResultJson != null)
        {
            try { result = JsonSerializer.Deserialize<CodeReviewResult>(r.ResultJson, CodeReviewService.Json); }
            catch (JsonException) { result = null; }
        }
        var snippets = r == null ? new List<ReviewSnippet>() : JsonSerializer.Deserialize<List<ReviewSnippet>>(r.SnippetsJson, CodeReviewService.Json) ?? new();
        var agreement = result == null ? ((double?)null, (IReadOnlyList<string>)Array.Empty<string>())
            : CodeReviewValidator.Compare(result, a.Skills.ToDictionary(s => s.Skill, s => s.Score));
        await _audit.LogAsync("ViewCodeReview", "Assessment", id, ct);
        if (!User.IsManagerOrAdmin())
        {
            // Employees see the opinions about their code (summary, strengths, improvements with code lines) – no level
            // estimate, no scores and no comparison with the level criteria.
            return Ok(new
            {
                Active = cfg.Enabled && cfg.KeyConfigured, cfg.RequireConsent, Consent = a.Employee?.AiReviewConsent ?? false,
                Review = r == null ? null : new
                {
                    r.Status, r.CompletedAt, r.SnippetCount, r.LinesSent, r.Redactions,
                    Snippets = snippets.Select(s => new { s.Path, s.Language, s.StartLine, s.EndLine })
                },
                Result = result == null ? null : new
                {
                    Summary = EmployeeText.Clean(result.Summary),
                    Skills = result.Skills.Select(s => new { s.Skill, Rationale = EmployeeText.Clean(s.Rationale) }).Where(s => s.Rationale.Length > 0),
                    Strengths = EmployeeNotes(result.Strengths),
                    Improvements = EmployeeNotes(result.Improvements)
                }
            });
        }
        return Ok(new
        {
            cfg.Enabled, Configured = cfg.KeyConfigured, cfg.RequireConsent, Consent = a.Employee?.AiReviewConsent ?? false,
            Review = r == null ? null : new
            {
                r.Id, r.Status, r.Error, r.CreatedAt, r.CompletedAt, r.SnippetCount, r.LinesSent, r.Redactions,
                Reused = r.ReusedFromId != null, r.InputTokens, r.OutputTokens,
                Snippets = snippets.Select(s => new { s.Path, s.Language, s.StartLine, s.EndLine, s.Reason, s.AiLines, s.OwnedLines, s.IsTest })
            },
            Result = result,
            Agreement = new { MeanDifference = agreement.Item1, Disagreements = agreement.Item2 }
        });
    }

    /// <summary>Queues (again) the Claude review of this assessment.</summary>
    [HttpPost("{id:int}/code-review")]
    [Authorize(Policy = Policies.Manager)]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting(RateLimitPolicies.Llm)]
    public async Task<IActionResult> RequestCodeReview(int id, [FromServices] CodeReviewService reviews, [FromServices] CodeReviewQueue queue, CancellationToken ct)
    {
        var r = await _db.CodeReviews.FirstOrDefaultAsync(x => x.AssessmentId == id, ct);
        if (r == null)
            return Conflict(new { message = "Bu değerlendirme için kod örneği hazırlanmamış. Rater (EvalOps) değerlendirmesini açıp (Entegrasyonlar) repoyu yeniden analiz edin." });
        var cfg = await reviews.GetConfigAsync(ct);
        if (!cfg.Enabled || !cfg.KeyConfigured) return BadRequest(new { message = "Rater (EvalOps) değerlendirmesi kapalı veya değerlendirme motoru anahtarı tanımlı değil (Entegrasyonlar sayfası)." });
        if (r.Status is ReviewStatus.Pending or ReviewStatus.Running) return Accepted(new { r.Id, r.Status });
        r.Status = ReviewStatus.Pending;
        r.Error = null;
        // the previous result (and its plan items) stays visible until the new one replaces it
        r.ReusedFromId = null;
        r.Attempts = 0;
        r.CompletedAt = null;
        await _db.SaveChangesAsync(ct);
        queue.Enqueue(r.Id);
        await _audit.LogAsync("RequestCodeReview", "Assessment", id, ct);
        return Accepted(new { r.Id, r.Status });
    }

    /// <summary>Personal development narrative (evidence-based template; Claude rewrite when configured and requested).</summary>
    [HttpGet("{id:int}/coach")]
    [Authorize(Policy = Policies.Manager)]
    public async Task<IActionResult> Coach(int id, [FromServices] CoachService coach, [FromQuery] bool llm = false, CancellationToken ct = default)
    {
        var a = await _db.Assessments.AsNoTracking().Include(x => x.Employee).Include(x => x.Benchmark).Include(x => x.Skills)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a?.Employee == null) return NotFound();
        if (!User.CanViewEmployee(a.EmployeeId)) return Forbid();
        var evidence = await _db.EvidenceItems.AsNoTracking().Where(e => e.AssessmentId == id).ToListAsync(ct);
        var result = await coach.BuildAsync(a, a.Employee, evidence, llm, ct);
        await _audit.LogAsync(llm ? "CoachLlm" : "Coach", "Assessment", id, ct);
        return Ok(new { result.Source, result.Sections, result.Note, LlmAvailable = await coach.LlmEnabledAsync(ct) });
    }

    /// <summary>
    /// Findings of an assessment as SARIF 2.1.0 (OASIS standard) for GitHub Code Scanning, Azure DevOps, SonarQube and IDEs.
    /// </summary>
    [HttpGet("{id:int}/sarif")]
    [Authorize(Policy = Policies.Manager)]
    public async Task<IActionResult> Sarif(int id, CancellationToken ct)
    {
        var a = await _db.Assessments.AsNoTracking().Include(x => x.Employee).Include(x => x.AnalysisRun!).ThenInclude(r => r.Repository)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a == null) return NotFound();
        if (!User.CanViewEmployee(a.EmployeeId)) return Forbid();
        var evidence = await _db.EvidenceItems.AsNoTracking().Where(e => e.AssessmentId == id && !e.IsPositive).ToListAsync(ct);
        await _audit.LogAsync("ExportSarif", "Assessment", id, ct);

        static string Level(string severity) => severity switch { "Critical" or "Major" => "error", "Minor" => "warning", _ => "note" };
        var ruleIds = evidence.Select(e => e.RuleId).Distinct().OrderBy(r => r).ToList();
        var sarif = new Dictionary<string, object?>
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new object[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = "Developer Intelligence Platform",
                            semanticVersion = "1.0.0",
                            rules = ruleIds.Select(r => RuleCatalog.Rules.TryGetValue(r, out var info)
                                ? new { id = r, name = info.Title, shortDescription = new { text = info.Title }, help = new { text = info.Advice },
                                        properties = new { tags = new[] { info.Skill.ToString(), info.Languages } } }
                                : new { id = r, name = r, shortDescription = new { text = r }, help = new { text = "" }, properties = new { tags = Array.Empty<string>() } })
                        }
                    },
                    automationDetails = new { id = $"dip/{a.Employee?.FullName}/{a.Id}" },
                    versionControlProvenance = a.AnalysisRun?.Repository?.Url == null ? Array.Empty<object>() : new object[]
                    {
                        new { repositoryUri = a.AnalysisRun.Repository.Url, revisionId = a.AnalysisRun.CommitSha }
                    },
                    results = evidence.Select(e => new
                    {
                        ruleId = e.RuleId,
                        ruleIndex = ruleIds.IndexOf(e.RuleId),
                        level = Level(e.Severity),
                        message = new { text = e.Message },
                        locations = new[]
                        {
                            new
                            {
                                physicalLocation = new
                                {
                                    artifactLocation = new { uri = e.FilePath.Replace('\\', '/') },
                                    region = new { startLine = Math.Max(1, e.Line), snippet = new { text = e.Snippet } }
                                }
                            }
                        },
                        properties = new { severity = e.Severity, skill = e.Skill, aiGenerated = e.IsAiLine }
                    })
                }
            }
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(sarif, new JsonSerializerOptions { WriteIndented = true });
        return File(bytes, "application/sarif+json", $"dip-assessment-{id}.sarif");
    }

    [HttpPost("recommendations/{id:int}/toggle")]
    public async Task<IActionResult> ToggleRecommendation(int id, CancellationToken ct)
    {
        var r = await _db.Recommendations.FindAsync(new object[] { id }, ct);
        if (r == null) return NotFound();
        var employeeId = await _db.Assessments.Where(a => a.Id == r.AssessmentId).Select(a => a.EmployeeId).FirstAsync(ct);
        if (!User.CanViewEmployee(employeeId)) return Forbid();
        r.Completed = !r.Completed;
        await _db.SaveChangesAsync(ct);
        return Ok(new { r.Id, r.Completed });
    }
}

[ApiController]
[Route("api/benchmarks")]
[Authorize(Policy = Policies.Manager)]   // level criteria are not shown to employees
public class BenchmarksController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AuditService _audit;

    public BenchmarksController(DipDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var list = await _db.Benchmarks.AsNoTracking().ToListAsync(ct);
        return Ok(list.OrderBy(b => b.Specialty).ThenBy(b => Array.IndexOf(Levels.Ordered, b.Level)).Select(b => new
        {
            b.Id, b.Name, b.Specialty, b.Level, b.TargetScore,
            Weights = JsonSerializer.Deserialize<Dictionary<string, double>>(b.WeightsJson)
        }));
    }

    [HttpGet("skills")]
    public IActionResult Skills() => Ok(Enum.GetNames<Skill>());

    [HttpPut("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Update(int id, BenchmarkRequest req, CancellationToken ct)
    {
        var b = await _db.Benchmarks.FindAsync(new object[] { id }, ct);
        if (b == null) return NotFound();
        var clean = new Dictionary<string, double>();
        foreach (var (k, v) in req.Weights ?? new Dictionary<string, double>())
        {
            if (!SkillNames.TryParse(k, out var skill)) return BadRequest(new { message = $"Bilinmeyen alan: {k}" });
            if (v < 0 || v > 100) return BadRequest(new { message = "Ağırlıklar 0-100 arasında olmalı." });
            clean[skill.ToString()] = v;
        }
        if (clean.Values.Sum() <= 0) return BadRequest(new { message = "En az bir alanın ağırlığı sıfırdan büyük olmalı." });
        b.Name = req.Name.Trim();
        b.TargetScore = req.TargetScore;
        b.WeightsJson = JsonSerializer.Serialize(clean);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("UpdateBenchmark", "Benchmark", id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/dashboard")]
[Authorize(Policy = Policies.Manager)]
public class DashboardController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AuditService _audit;

    public DashboardController(DipDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var latestIds = await _db.Assessments.GroupBy(a => a.EmployeeId).Select(g => g.Max(a => a.Id)).ToListAsync(ct);
        var latest = await _db.Assessments.AsNoTracking().Include(a => a.Employee!).ThenInclude(e => e.Team)
            .Include(a => a.Skills).Where(a => latestIds.Contains(a.Id)).AsSplitQuery().ToListAsync(ct);
        // Anonymized external (open-source) contributors are a comparison group: they appear in the team table, heatmap and chart,
        // but company KPIs, skill averages, risks, training needs and the trend are computed for the company's own people only.
        var external = latest.Where(a => a.Employee?.Team?.Name == AuthorAnonymizer.ExternalTeam).ToList();
        var all = latest;
        latest = latest.Except(external).ToList();
        var internalIds = latest.Select(a => a.Id).ToList();
        var externalEmployees = await _db.Employees.CountAsync(e => e.Team != null && e.Team.Name == AuthorAnonymizer.ExternalTeam, ct);

        var skillAverages = latest.SelectMany(a => a.Skills).Where(s => s.Score.HasValue)
            .GroupBy(s => s.Skill)
            .Select(g => new { Skill = g.Key, Average = Math.Round(g.Average(s => s.Score!.Value), 1), Count = g.Count() })
            .OrderBy(x => x.Skill).ToList();

        var teamSummary = all.GroupBy(a => a.Employee?.Team?.Name ?? "Takımsız")
            .Select(g => new
            {
                Team = g.Key,
                Employees = g.Count(),
                AvgQuality = Avg(g.Select(a => (double?)a.CodeQualityScore)),
                AvgFit = Avg(g.Select(a => (double?)a.BenchmarkFit)),
                AvgAiUsage = Avg(g.Select(a => a.AiUsageRatio)),
                Weakest = g.SelectMany(a => a.Skills).Where(s => s.Score.HasValue).GroupBy(s => s.Skill)
                    .OrderBy(s => s.Average(x => x.Score!.Value)).Select(s => s.Key).FirstOrDefault()
            }).ToList();

        var riskFindings = await _db.EvidenceItems.AsNoTracking()
            .Where(e => internalIds.Contains(e.AssessmentId) && !e.IsPositive && (e.Severity == "Critical" || e.Severity == "Major"))
            .GroupBy(e => new { e.RuleId, e.Severity }).Select(g => new { g.Key.RuleId, g.Key.Severity, Count = g.Count() })
            .OrderByDescending(x => x.Count).Take(10).ToListAsync(ct);

        var trainingNeeds = await _db.Recommendations.AsNoTracking()
            .Where(r => internalIds.Contains(r.AssessmentId) && !r.Completed)
            .GroupBy(r => r.Skill).Select(g => new { Skill = g.Key, Count = g.Count(), High = g.Count(r => r.Priority == "High") })
            .OrderByDescending(x => x.High).ThenByDescending(x => x.Count).ToListAsync(ct);

        var monthly = await _db.Assessments.AsNoTracking()
            .Where(a => a.Employee!.Team == null || a.Employee.Team.Name != AuthorAnonymizer.ExternalTeam)
            .GroupBy(a => new { a.CreatedAt.Year, a.CreatedAt.Month })
            .Select(g => new
            {
                g.Key.Year, g.Key.Month,
                AvgQuality = g.Average(a => (double?)a.CodeQualityScore),
                AvgFit = g.Average(a => (double?)a.BenchmarkFit),
                AvgAiUsage = g.Average(a => a.AiUsageRatio)
            }).OrderBy(x => x.Year).ThenBy(x => x.Month).ToListAsync(ct);

        await _audit.LogAsync("ViewDashboard", "Dashboard", null, ct);
        return Ok(new
        {
            Totals = new
            {
                Employees = await _db.Employees.CountAsync(ct) - externalEmployees,
                ExternalEmployees = externalEmployees,
                Repositories = await _db.Repositories.CountAsync(ct),
                Assessed = latest.Count,
                AvgQuality = Avg(latest.Select(a => (double?)a.CodeQualityScore)),
                AvgFit = Avg(latest.Select(a => (double?)a.BenchmarkFit)),
                AvgAiUsage = Avg(latest.Select(a => a.AiUsageRatio)),
                HighAiDependency = latest.Count(a => a.AiDependency == "High"),
                AvgAiCodeScore = Avg(latest.Select(a => (double?)a.AiCodeScore)),
                AvgHumanCodeScore = Avg(latest.Select(a => (double?)a.HumanCodeScore))
            },
            // Section 9 of the concept: AI usage vs technical competence as independent dimensions
            AiVsCompetence = all.Select(a => new
            {
                a.EmployeeId, Name = a.Employee?.FullName, Level = a.Employee?.Level, AiUsage = a.AiUsageRatio,
                Competence = a.BenchmarkWeightedScore, a.BenchmarkFit, a.AiDependency, a.Confidence, a.AiCodeScore, a.HumanCodeScore
            }),
            SkillAverages = skillAverages,
            Heatmap = all.Where(a => a.Skills.Any(s => s.Score.HasValue)).OrderBy(a => a.Employee?.FullName).Select(a => new
            {
                a.EmployeeId, Name = a.Employee?.FullName, Level = a.Employee?.Level, Team = a.Employee?.Team?.Name,
                a.CodeQualityScore, a.BenchmarkFit,
                Language = AssessmentsController.ParseCounts(a.LanguagesJson).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault(),
                Skills = a.Skills.ToDictionary(s => s.Skill, s => s.Score)
            }),
            Teams = teamSummary,
            Risks = riskFindings.Select(r => new { r.RuleId, Rule = RuleCatalog.Title(r.RuleId), r.Severity, r.Count }),
            TrainingNeeds = trainingNeeds,
            Trend = monthly.Select(m => new
            {
                Period = $"{m.Year}-{m.Month:00}",
                AvgQuality = m.AvgQuality.HasValue ? Math.Round(m.AvgQuality.Value, 1) : (double?)null,
                AvgFit = m.AvgFit.HasValue ? Math.Round(m.AvgFit.Value, 1) : (double?)null,
                AvgAiUsage = m.AvgAiUsage.HasValue ? Math.Round(m.AvgAiUsage.Value, 3) : (double?)null
            })
        });
    }

    private static double? Avg(IEnumerable<double?> values)
    {
        var list = values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
        return list.Count == 0 ? null : Math.Round(list.Average(), 2);
    }
}

[ApiController]
[Route("api/audit")]
[Authorize(Policy = Policies.Admin)]
public class AuditController : ControllerBase
{
    private readonly DipDbContext _db;
    public AuditController(DipDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int take = 200, CancellationToken ct = default) =>
        Ok(await _db.AuditLogs.AsNoTracking().OrderByDescending(a => a.Id).Take(Math.Clamp(take, 1, 1000)).ToListAsync(ct));
}
