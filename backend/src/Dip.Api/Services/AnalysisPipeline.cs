using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Dip.Analysis;
using Dip.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Services;

/// <summary>In-memory queue of analysis run ids.</summary>
public sealed class AnalysisQueue
{
    private readonly Channel<int> _channel = Channel.CreateUnbounded<int>();
    public ValueTask EnqueueAsync(int runId, CancellationToken ct = default) => _channel.Writer.WriteAsync(runId, ct);
    public IAsyncEnumerable<int> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>Background worker executing queued analysis runs one by one.</summary>
public sealed class AnalysisWorker : BackgroundService
{
    private readonly AnalysisQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AnalysisWorker> _logger;

    public AnalysisWorker(AnalysisQueue queue, IServiceScopeFactory scopes, ILogger<AnalysisWorker> logger)
    {
        _queue = queue;
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Runs left in Queued/Running state by a previous process are re-queued / failed.
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DipDbContext>();
            var stale = await db.AnalysisRuns.Where(r => r.Status == RunStatus.Running).ToListAsync(stoppingToken);
            foreach (var r in stale)
            {
                r.Status = RunStatus.Failed;
                r.Error = "Interrupted by service restart";
            }
            await db.SaveChangesAsync(stoppingToken);
            var queued = await db.AnalysisRuns.Where(r => r.Status == RunStatus.Queued).Select(r => r.Id).ToListAsync(stoppingToken);
            foreach (var id in queued) await _queue.EnqueueAsync(id, stoppingToken);
        }

        await foreach (var runId in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var pipeline = scope.ServiceProvider.GetRequiredService<AnalysisPipeline>();
                await pipeline.RunAsync(runId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Analysis run {RunId} crashed", runId);
            }
        }
    }
}

/// <summary>
/// Collector → Raw events → Normalization → Analysis → Evidence → Assessment (report section 12).
/// </summary>
public sealed class AnalysisPipeline
{
    private readonly DipDbContext _db;
    private readonly AnalysisServiceClient _client;
    private readonly ILogger<AnalysisPipeline> _logger;
    private readonly IConfiguration _config;
    private readonly RepoSecretProtector _secrets;
    private readonly SettingsService _settings;
    private readonly GitHubClient _github;
    private readonly CodeReviewService _reviews;
    private readonly CodeReviewQueue _reviewQueue;

    public AnalysisPipeline(DipDbContext db, AnalysisServiceClient client, ILogger<AnalysisPipeline> logger, IConfiguration config,
        RepoSecretProtector secrets, SettingsService settings, GitHubClient github, CodeReviewService reviews, CodeReviewQueue reviewQueue)
    {
        _db = db;
        _client = client;
        _logger = logger;
        _config = config;
        _secrets = secrets;
        _settings = settings;
        _github = github;
        _reviews = reviews;
        _reviewQueue = reviewQueue;
    }

    public async Task RunAsync(int runId, CancellationToken ct)
    {
        var run = await _db.AnalysisRuns.Include(r => r.Repository).FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run?.Repository == null || run.Status != RunStatus.Queued) return;

        run.Status = RunStatus.Running;
        run.StartedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        try
        {
            await ExecuteAsync(run, run.Repository, ct);
            run.Status = RunStatus.Completed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Analysis run {RunId} failed", run.Id);
            run.Status = RunStatus.Failed;
            run.Error = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
        }
        run.CompletedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task ExecuteAsync(AnalysisRun run, GitRepository repo, CancellationToken ct)
    {
        // 1. Collect
        var git = await _client.AnalyzeGitAsync(repo.Url, repo.LocalPath, repo.Branch, ct, _secrets.Unprotect(repo.AccessTokenProtected));
        run.CommitSha = git.Repository.Head;
        run.Commits = git.Commits.Count;
        run.Files = git.Files.Count;
        run.Authors = git.Authors.Count;

        // 2. Normalize identities: git e-mail -> employee (e-mails, GitHub no-reply addresses, AI account, GitHub API discovery)
        var employees = await _db.Employees.ToListAsync(ct);
        await DiscoverGitHubEmailsAsync(repo, employees, ct);
        var emailToEmployee = new Dictionary<string, Employee>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in employees)
            foreach (var mail in e.AllEmails())
                emailToEmployee.TryAdd(mail, e);

        string Key(string email) => emailToEmployee.TryGetValue(email, out var emp) ? EmployeeKey(emp.Id) : email.ToLowerInvariant();

        // 3. Static analysis with line ownership mapped to employees
        var files = git.Files.Select(f => new SourceFileInput
        {
            Path = f.Path,
            Content = f.Content,
            IsTest = f.IsTest,
            Language = f.Language ?? "C#",
            External = f.Analysis?.ToModel(),
            LineAuthors = f.LineAuthors.Select(r => new LineRange(r.Start, r.End, Key(r.Email), r.Sha)).ToList()
        }).ToList();
        var aiShas = git.Commits.Where(c => c.IsAiAssisted).Select(c => c.Sha).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var code = new MultiLanguageAnalyzer().Analyze(files, aiShas);
        var overrides = (await _db.RuleSettings.AsNoTracking().ToListAsync(ct)).ToDictionary(
            r => r.RuleId,
            r => new RuleOverride(r.Enabled, Enum.TryParse<Severity>(r.SeverityOverride, out var sev) ? sev : null));
        RuleSettingsApplier.Apply(code, overrides);
        run.Lines = code.TotalLines;

        // 4. Persist raw author stats (names of external repositories' authors are stored as pseudonyms)
        string Display(string name, string email) => repo.AnonymizeAuthors ? AuthorAlias.For(name, email) : name;
        foreach (var a in git.Authors)
        {
            emailToEmployee.TryGetValue(a.Email, out var emp);
            _db.GitAuthorStats.Add(new GitAuthorStat
            {
                AnalysisRunId = run.Id,
                EmployeeId = emp?.Id,
                Email = a.Email,
                Name = Display(a.Name, a.Email),
                Commits = a.Commits,
                AiCommits = a.AiCommits,
                LinesAdded = a.LinesAdded,
                LinesDeleted = a.LinesDeleted,
                AiLinesAdded = a.AiLinesAdded,
                TestLinesAdded = a.TestLinesAdded,
                FilesTouched = a.FilesTouched,
                AiCommitsFollowedUp = a.AiCommitsFollowedUp,
                CodeLinesAdded = a.CodeLinesAdded,
                AiCodeLinesAdded = a.AiCodeLinesAdded,
                ChurnedLines = a.ChurnedLines,
                AiChurnedLines = a.AiChurnedLines
            });
        }

        var unmatched = git.Authors.Where(a => !emailToEmployee.ContainsKey(a.Email))
            .Select(a => new { a.Email, Name = Display(a.Name, a.Email), a.Commits, a.LinesAdded })
            .ToList();
        run.UnmatchedAuthorsJson = JsonSerializer.Serialize(unmatched);

        // 5. Assess each matched employee
        var benchmarks = await _db.Benchmarks.ToListAsync(ct);
        var engine = new SkillEngine
        {
            MinProductionLines = _config.GetValue("Assessment:MinProductionLines", 100),
            MinSpecificLines = _config.GetValue("Assessment:MinSpecificLines", 25)
        };
        var matched = employees.Where(e =>
            code.Authors.ContainsKey(EmployeeKey(e.Id)) ||
            git.Authors.Any(a => emailToEmployee.TryGetValue(a.Email, out var m) && m.Id == e.Id)).ToList();

        var reviewConfig = await _reviews.GetConfigAsync(ct);
        var newReviews = new List<CodeReview>();
        foreach (var emp in matched)
        {
            var profile = code.Authors.TryGetValue(EmployeeKey(emp.Id), out var p) ? p : new AuthorCodeProfile(EmployeeKey(emp.Id));
            var authorStats = git.Authors.Where(a => emailToEmployee.TryGetValue(a.Email, out var m) && m.Id == emp.Id).ToList();

            var sessions = await _db.ClaudeSessions
                .Where(s => s.EmployeeId == emp.Id && s.Project != null && s.Project.ToLower() == repo.Name.ToLower())
                .ToListAsync(ct);

            var ai = new AiUsageInput(
                Commits: authorStats.Sum(a => a.Commits),
                AiCommits: authorStats.Sum(a => a.AiCommits),
                LinesAdded: authorStats.Sum(a => a.LinesAdded),
                AiLinesAdded: authorStats.Sum(a => a.AiLinesAdded),
                AiCommitsFollowedUp: authorStats.Sum(a => a.AiCommitsFollowedUp),
                ClaudeSessions: sessions.Count,
                ClaudePrompts: sessions.Sum(s => s.Prompts),
                ClaudeAiLinesWritten: sessions.Sum(s => s.AiLinesWritten),
                OwnedLines: profile.ProductionLines + profile.TestLines,
                AiOwnedLines: profile.AiLines,
                AiCsLinesAdded: git.Commits
                    .Where(c => c.IsAiAssisted && emailToEmployee.TryGetValue(c.AuthorEmail, out var ce) && ce.Id == emp.Id)
                    .SelectMany(c => c.Files)
                    .Where(f => RuleCatalog.IsSourceFile(f.Path))
                    .Sum(f => f.Added),
                CodeLinesAdded: authorStats.Sum(a => a.CodeLinesAdded),
                AiCodeLinesAdded: authorStats.Sum(a => a.AiCodeLinesAdded),
                ChurnedLines: authorStats.Sum(a => a.ChurnedLines),
                AiChurnedLines: authorStats.Sum(a => a.AiChurnedLines));

            // Benchmark of the employee's specialty; when none is set, derive it from the languages actually written.
            var specialtyKey = string.IsNullOrWhiteSpace(emp.Specialty) || emp.Specialty.Equals(Specialties.Auto, StringComparison.OrdinalIgnoreCase)
                ? SpecialtyFromLanguages(profile) : emp.Specialty;
            var specialty = benchmarks.Where(b => b.Specialty.Equals(specialtyKey, StringComparison.OrdinalIgnoreCase)).ToList();
            if (specialty.Count == 0)
                specialty = benchmarks.Where(b => b.Specialty.Equals(SpecialtyFromLanguages(profile), StringComparison.OrdinalIgnoreCase)).ToList();
            var benchmark = specialty.FirstOrDefault(b => b.Level.Equals(emp.Level, StringComparison.OrdinalIgnoreCase))
                            ?? specialty.FirstOrDefault(b => b.Level == Levels.Senior)
                            ?? benchmarks.FirstOrDefault(b => b.Level.Equals(emp.Level, StringComparison.OrdinalIgnoreCase))
                            ?? benchmarks.FirstOrDefault();

            var assessment = AssessmentBuilder.Build(emp, run, profile, benchmark, specialty, ai, engine);
            await CarryOverCompletedRecommendationsAsync(assessment, emp.Id, repo.Id, run.CommitSha, ct);
            _db.Assessments.Add(assessment);
            run.AssessmentsCreated++;

            // Claude code review (background): redacted samples of the person's own code
            if (reviewConfig.Enabled && reviewConfig.KeyConfigured && (!reviewConfig.RequireConsent || emp.AiReviewConsent) &&
                profile.ProductionLines >= engine.MinProductionLines)
            {
                var redactions = 0;
                var snippets = CodeReviewSampler.Select(files, code, EmployeeKey(emp.Id), aiShas, reviewConfig.MaxSnippets, onRedactions: n => redactions += n);
                if (snippets.Count > 0) newReviews.Add(await _reviews.PrepareAsync(assessment, emp, snippets, redactions, ct));
            }
        }

        // 6. Repository insights: hotspots, code health, knowledge distribution, churn
        try
        {
            var authorInfo = new Dictionary<string, InsightAuthor>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in employees) authorInfo[EmployeeKey(e.Id)] = new InsightAuthor(EmployeeKey(e.Id), e.FullName, true);
            foreach (var a in git.Authors)
                if (!emailToEmployee.ContainsKey(a.Email)) authorInfo.TryAdd(a.Email.ToLowerInvariant(), new InsightAuthor(a.Email, Display(a.Name, a.Email), false));
            var insightCommits = git.Commits.Select(c => new InsightCommit(
                DateTimeOffset.TryParse(c.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var cd) ? cd.UtcDateTime : DateTime.UtcNow,
                Key(c.AuthorEmail),
                c.Files.Select(f => new InsightFileChange(f.Path, f.Added, f.Deleted)).ToList())).ToList();
            var insights = RepositoryInsightsBuilder.Build(files, code, insightCommits, authorInfo);
            insights.Churn = git.Authors
                .Where(a => a.CodeLinesAdded >= 50)
                .GroupBy(a => emailToEmployee.TryGetValue(a.Email, out var emp) ? $"{emp.FullName}\u0001E" : $"{Display(a.Name, a.Email)}\u0001X")
                .Select(g =>
                {
                    var added = g.Sum(x => x.CodeLinesAdded);
                    var aiAdded = g.Sum(x => x.AiCodeLinesAdded);
                    var churned = g.Sum(x => x.ChurnedLines);
                    var aiChurned = g.Sum(x => x.AiChurnedLines);
                    var parts = g.Key.Split('\u0001');
                    return new ChurnRow(parts[0], parts[1] == "E", added, churned, Rate(churned, added, 50), aiAdded,
                        Rate(aiChurned, aiAdded, 30), Rate(churned - aiChurned, added - aiAdded, 30));
                })
                .OrderByDescending(r => r.CodeLinesAdded).Take(40).ToList();
            run.InsightsJson = JsonSerializer.Serialize(insights, WebJson);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Run {RunId}: repository insights could not be computed", run.Id);
        }

        // 7. Activity timeline: replace this repository's commits of known employees
        await _db.CommitRecords.Where(x => x.RepositoryId == repo.Id).ExecuteDeleteAsync(ct);
        foreach (var c in git.Commits)
        {
            if (!emailToEmployee.TryGetValue(c.AuthorEmail, out var author)) continue;
            _db.CommitRecords.Add(new CommitRecord
            {
                RepositoryId = repo.Id,
                AnalysisRunId = run.Id,
                EmployeeId = author.Id,
                Sha = c.Sha,
                Date = DateTimeOffset.TryParse(c.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.UtcDateTime : DateTime.UtcNow,
                Title = FirstLine(c.Message),
                AiTool = c.AiTool,
                LinesAdded = c.LinesAdded,
                LinesDeleted = c.LinesDeleted,
                FilesChanged = c.Files.Count,
                TestFilesChanged = c.Files.Count(f => f.Path.Contains("test", StringComparison.OrdinalIgnoreCase))
            });
        }

        repo.LastAnalyzedAt = DateTime.UtcNow;
        repo.LastCommitSha = run.CommitSha;
        await _db.SaveChangesAsync(ct);
        foreach (var r in newReviews.Where(r => r.Status == ReviewStatus.Pending)) _reviewQueue.Enqueue(r.Id);
        _logger.LogInformation("Run {RunId}: {Files} files, {Commits} commits, {Assessments} assessments",
            run.Id, run.Files, run.Commits, run.AssessmentsCreated);
    }

    private static string EmployeeKey(int id) => $"employee:{id}";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static double? Rate(int part, int total, int minTotal) =>
        total >= minTotal ? Math.Round((double)Math.Max(0, part) / total, 3) : null;

    /// <summary>Maps the dominant language of an author's code to a benchmark specialty.</summary>
    /// <summary>
    /// For GitHub repositories, asks the GitHub API which e-mails each employee (by GitHub username) committed with, so that
    /// commits made with private or old addresses are attributed correctly. Failures never stop the analysis.
    /// </summary>
    private async Task DiscoverGitHubEmailsAsync(GitRepository repo, List<Employee> employees, CancellationToken ct)
    {
        var gh = GitHubClient.ParseRepo(repo.Url);
        var withLogin = employees.Where(e => GitHubClient.IsValidLogin(e.GitHubUsername)).Take(100).ToList();
        if (gh == null || withLogin.Count == 0) return;
        var token = _secrets.Unprotect(repo.AccessTokenProtected) ?? await _settings.GetAsync(SettingKeys.GitHubToken, ct);
        foreach (var e in withLogin)
        {
            try
            {
                var found = await _github.GetCommitEmailsAsync(gh.Value.Owner, gh.Value.Repo, e.GitHubUsername!, token, ct);
                var known = e.AllEmails().ToHashSet(StringComparer.OrdinalIgnoreCase);
                var added = found.Where(x => !known.Contains(x)).ToList();
                if (added.Count == 0) continue;
                var all = e.DiscoveredEmails.Split(',', StringSplitOptions.RemoveEmptyEntries).Concat(added).Distinct(StringComparer.OrdinalIgnoreCase).Take(30);
                e.DiscoveredEmails = string.Join(",", all);
                _logger.LogInformation("GitHub: {Count} commit e-mail(s) discovered for employee {Id}", added.Count, e.Id);
            }
            catch (IntegrationException ex)
            {
                _logger.LogWarning("GitHub e-mail discovery skipped: {Message}", ex.Message);
                if (!ex.Retryable) break;
            }
        }
    }

    /// <summary>
    /// Keeps the "completed" ticks of the development plan when the same commit is analysed again (e.g. scheduled runs without
    /// new commits). After new commits the plan is evaluated afresh, because the evidence may have changed.
    /// </summary>
    private async Task CarryOverCompletedRecommendationsAsync(Assessment assessment, int employeeId, int repositoryId, string? commitSha, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(commitSha)) return;
        var done = await _db.Recommendations.AsNoTracking()
            .Where(r => r.Completed)
            .Join(_db.Assessments.Where(a => a.EmployeeId == employeeId && a.AnalysisRun!.RepositoryId == repositoryId && a.AnalysisRun.CommitSha == commitSha),
                r => r.AssessmentId, a => a.Id, (r, a) => r.Title)
            .Distinct()
            .ToListAsync(ct);
        if (done.Count == 0) return;
        var set = new HashSet<string>(done, StringComparer.OrdinalIgnoreCase);
        foreach (var rec in assessment.Recommendations)
            if (set.Contains(rec.Title)) rec.Completed = true;
    }

    public static string SpecialtyFromLanguages(AuthorCodeProfile profile)
    {
        if (profile.Languages.Count == 0) return "general";
        var top = profile.Languages.OrderByDescending(kv => kv.Value).First().Key;
        return top switch
        {
            "C#" => "dotnet",
            "Java" or "Kotlin" => profile.Frameworks.GetValueOrDefault("Android") > profile.Frameworks.GetValueOrDefault("Spring") ? "android" : "java",
            "Python" => "python",
            "JavaScript" or "TypeScript" => "frontend",
            "Swift" => "ios",
            "Dart" => "mobile",
            "Go" => "go",
            _ => "general"
        };
    }

    private static string FirstLine(string message)
    {
        var line = message.Split('\n', 2)[0].Trim();
        return line.Length > 300 ? line[..300] : line;
    }
}
