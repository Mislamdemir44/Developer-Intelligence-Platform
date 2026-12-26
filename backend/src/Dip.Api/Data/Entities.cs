namespace Dip.Api.Data;

public class Department
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Team> Teams { get; set; } = new();
}

public class Team
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int DepartmentId { get; set; }
    public Department? Department { get; set; }
    public List<Employee> Employees { get; set; } = new();
}

public static class Levels
{
    public const string Junior = "Junior";
    public const string Mid = "Mid";
    public const string Senior = "Senior";
    public const string Expert = "Expert";
    public static readonly string[] Ordered = { Junior, Mid, Senior, Expert };
}

/// <summary>Benchmark specialties (see BenchmarkDefinition.Specialties). "auto" derives it from the languages written.</summary>
public static class Specialties
{
    public const string Auto = "auto";
}

public class Employee
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>Comma separated list of additional git author e-mails.</summary>
    public string GitEmails { get; set; } = "";
    public string Position { get; set; } = "";
    public string Level { get; set; } = Levels.Mid;
    public string Specialty { get; set; } = Specialties.Auto;
    public int? TeamId { get; set; }
    public Team? Team { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // --- developer accounts -----------------------------------------------------------------------
    /// <summary>GitHub login; commits are matched through its no-reply addresses and the GitHub API.</summary>
    public string? GitHubUsername { get; set; }
    public long? GitHubUserId { get; set; }
    public DateTime? GitHubVerifiedAt { get; set; }
    /// <summary>Commit e-mails discovered through the GitHub API (comma separated, maintained by the analysis).</summary>
    public string DiscoveredEmails { get; set; } = "";
    /// <summary>AI coding assistant (see <see cref="AiTools"/>) and the account used with it (e-mail / username).</summary>
    public string? AiTool { get; set; }
    public string? AiAccount { get; set; }
    /// <summary>Editor / IDE (see <see cref="Editors"/>) and the account used for activity tracking (e.g. WakaTime username).</summary>
    public string? Editor { get; set; }
    public string? EditorAccount { get; set; }
    /// <summary>Personal WakaTime API key (encrypted with Data Protection). Never returned by the API.</summary>
    public string? WakaTimeKeyProtected { get; set; }
    /// <summary>Consent (KVKK) to send samples of the person's own code to the LLM reviewer.</summary>
    public bool AiReviewConsent { get; set; }
    public DateTime? AiReviewConsentAt { get; set; }
    /// <summary>Opt-in for the weekly summary e-mail (off by default: imported git authors never receive mail).</summary>
    public bool WeeklyDigest { get; set; }

    public IEnumerable<string> AllEmails()
    {
        var list = new List<string> { Email };
        list.AddRange(GitEmails.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        list.AddRange(DiscoveredEmails.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (!string.IsNullOrWhiteSpace(GitHubUsername))
        {
            var login = GitHubUsername.Trim().ToLowerInvariant();
            list.Add($"{login}@users.noreply.github.com");
            if (GitHubUserId is { } id) list.Add($"{id}+{login}@users.noreply.github.com");
        }
        if (!string.IsNullOrWhiteSpace(AiAccount) && AiAccount.Contains('@')) list.Add(AiAccount);
        return list.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim().ToLowerInvariant()).Distinct();
    }
}

public static class AiTools
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["claude-code"] = "Claude Code",
        ["claude"] = "Claude (claude.ai)",
        ["copilot"] = "GitHub Copilot",
        ["cursor"] = "Cursor",
        ["chatgpt"] = "ChatGPT / Codex",
        ["gemini"] = "Gemini Code Assist",
        ["windsurf"] = "Windsurf / Codeium",
        ["jetbrains-ai"] = "JetBrains AI Assistant",
        ["other"] = "Diğer",
        ["none"] = "Kullanmıyor",
    };
}

public static class Editors
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["vscode"] = "Visual Studio Code",
        ["visual-studio"] = "Visual Studio",
        ["jetbrains"] = "JetBrains (IntelliJ, Rider, PyCharm, WebStorm…)",
        ["android-studio"] = "Android Studio",
        ["xcode"] = "Xcode",
        ["cursor"] = "Cursor",
        ["vim"] = "Vim / Neovim",
        ["other"] = "Diğer",
    };
}

/// <summary>Key/value integration settings; secrets are stored encrypted (Data Protection) in ProtectedValue.</summary>
public class IntegrationSetting
{
    public string Key { get; set; } = "";
    public string? Value { get; set; }
    public string? ProtectedValue { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
}

/// <summary>
/// AI tool / editor usage of a person for one day, imported from the vendor's admin API
/// (Claude Code Analytics, GitHub Copilot seats, WakaTime).
/// </summary>
public class AiUsageRecord
{
    public long Id { get; set; }
    public string Source { get; set; } = "";
    public DateTime Date { get; set; }
    /// <summary>Account identity at the vendor (e-mail or login), lower case.</summary>
    public string ActorKey { get; set; } = "";
    public int? EmployeeId { get; set; }
    public int Sessions { get; set; }
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    public int Commits { get; set; }
    public int PullRequests { get; set; }
    public int SuggestionsAccepted { get; set; }
    public int SuggestionsRejected { get; set; }
    public long Tokens { get; set; }
    public decimal CostUsd { get; set; }
    public int CodingSeconds { get; set; }
    public string? Editor { get; set; }
    public DateTime? LastActivityAt { get; set; }
    /// <summary>Small JSON with source specific details (languages, editors, models).</summary>
    public string? DetailsJson { get; set; }
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
}

public static class ReviewStatus
{
    public const string Pending = "Pending";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
}

/// <summary>LLM (Claude) review of a sample of the developer's own code, attached to an assessment.</summary>
public class CodeReview
{
    public int Id { get; set; }
    public int AssessmentId { get; set; }
    public Assessment? Assessment { get; set; }
    public int EmployeeId { get; set; }
    public string Status { get; set; } = ReviewStatus.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    /// <summary>JSON array of the (redacted) snippets that were / will be sent.</summary>
    public string SnippetsJson { get; set; } = "[]";
    public string SnippetHash { get; set; } = "";
    public int SnippetCount { get; set; }
    public int LinesSent { get; set; }
    public int Redactions { get; set; }
    public string? Model { get; set; }
    public string? ResultJson { get; set; }
    public string? Error { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int Attempts { get; set; }
    /// <summary>Set when the result was reused from an earlier review of exactly the same code.</summary>
    public int? ReusedFromId { get; set; }
}

public class AppUser
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "Employee";
    public int? EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Forces a password change before any other API call (seeded / admin-created accounts).</summary>
    public bool MustChangePassword { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEndUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }
    /// <summary>Changes on password / role change; tokens carrying an older stamp are rejected (revocation).</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
}

public class GitRepository
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Url { get; set; }
    public string? LocalPath { get; set; }
    public string? Branch { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastAnalyzedAt { get; set; }
    public string? LastCommitSha { get; set; }
    /// <summary>Automatic re-analysis interval in hours (null = manual only).</summary>
    public int? AutoAnalyzeHours { get; set; }
    /// <summary>Access token for private repositories, encrypted with ASP.NET Core Data Protection. Never returned by the API.</summary>
    public string? AccessTokenProtected { get; set; }
    /// <summary>
    /// External (e.g. open-source) repository: authors who are not employees are shown under stable pseudonyms
    /// ("Katkıcı 3F2A") in insights and imported employees, so real people's names are never displayed next to scores.
    /// </summary>
    public bool AnonymizeAuthors { get; set; }
}

/// <summary>A commit of a known employee from the latest analysis of a repository (activity timeline).</summary>
public class CommitRecord
{
    public long Id { get; set; }
    public int RepositoryId { get; set; }
    public int AnalysisRunId { get; set; }
    public int EmployeeId { get; set; }
    public string Sha { get; set; } = "";
    public DateTime Date { get; set; }
    public string Title { get; set; } = "";
    public string? AiTool { get; set; }
    public int LinesAdded { get; set; }
    public int LinesDeleted { get; set; }
    public int FilesChanged { get; set; }
    public int TestFilesChanged { get; set; }
}

public class RuleSetting
{
    public string RuleId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Info / Minor / Major / Critical, or null to keep the analyzer's severity.</summary>
    public string? SeverityOverride { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
}

public static class RunStatus
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
}

public class AnalysisRun
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public GitRepository? Repository { get; set; }
    public string Status { get; set; } = RunStatus.Queued;
    public string? RequestedBy { get; set; }
    public DateTime QueuedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? Error { get; set; }
    public string? CommitSha { get; set; }
    public int Commits { get; set; }
    public int Files { get; set; }
    public int Lines { get; set; }
    public int Authors { get; set; }
    public int AssessmentsCreated { get; set; }
    /// <summary>JSON array of git authors that could not be matched to an employee.</summary>
    public string UnmatchedAuthorsJson { get; set; } = "[]";
    /// <summary>Repository insights (hotspots, code health, knowledge distribution, churn) as JSON.</summary>
    public string? InsightsJson { get; set; }
}

public class GitAuthorStat
{
    public int Id { get; set; }
    public int AnalysisRunId { get; set; }
    public int? EmployeeId { get; set; }
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public int Commits { get; set; }
    public int AiCommits { get; set; }
    public int LinesAdded { get; set; }
    public int LinesDeleted { get; set; }
    public int AiLinesAdded { get; set; }
    public int TestLinesAdded { get; set; }
    public int FilesTouched { get; set; }
    public int AiCommitsFollowedUp { get; set; }
    public int CodeLinesAdded { get; set; }
    public int AiCodeLinesAdded { get; set; }
    public int ChurnedLines { get; set; }
    public int AiChurnedLines { get; set; }
}

public class ClaudeSession
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public string SessionId { get; set; } = "";
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string? Project { get; set; }
    public string? GitBranch { get; set; }
    public int Prompts { get; set; }
    public int PromptChars { get; set; }
    public int ToolUses { get; set; }
    public int EditToolUses { get; set; }
    public int AiLinesWritten { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public string FilesTouchedJson { get; set; } = "[]";
    public string PromptPreviewsJson { get; set; } = "[]";
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
}

public class Benchmark
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Specialty { get; set; } = "dotnet";
    public string Level { get; set; } = Levels.Senior;
    public int TargetScore { get; set; } = 75;
    /// <summary>JSON object: { "Language": 15, "Framework": 20, ... }</summary>
    public string WeightsJson { get; set; } = "{}";
}

public class Assessment
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int AnalysisRunId { get; set; }
    public AnalysisRun? AnalysisRun { get; set; }
    public int? BenchmarkId { get; set; }
    public Benchmark? Benchmark { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public int ProductionLines { get; set; }
    public int TestLines { get; set; }
    public int Methods { get; set; }
    public int Files { get; set; }
    /// <summary>JSON object: owned production lines per language, e.g. { "Kotlin": 820, "Java": 140 }.</summary>
    public string? LanguagesJson { get; set; }
    /// <summary>JSON object: owned production lines per framework / platform, e.g. { "Android": 700 }.</summary>
    public string? FrameworksJson { get; set; }

    public int? CodeQualityScore { get; set; }
    public int? BenchmarkFit { get; set; }
    public int? BenchmarkWeightedScore { get; set; }
    public double BenchmarkCoverage { get; set; }
    public string BenchmarkStatus { get; set; } = "";
    public string BenchmarkExplanation { get; set; } = "";
    public string? SuggestedLevel { get; set; }

    public double? AiUsageRatio { get; set; }
    public double? AiReviewRatio { get; set; }
    public string AiDependency { get; set; } = "Unknown";
    public string AiExplanation { get; set; } = "";

    /// <summary>Lines of the employee's current code whose last change is an AI-assisted commit.</summary>
    public int AiOwnedLines { get; set; }
    /// <summary>Share of AI-added source lines still present unchanged (1 = kept as generated).</summary>
    public double? AiRetentionRatio { get; set; }
    public int? AiCodeScore { get; set; }
    public int? HumanCodeScore { get; set; }
    public double? AiCodeDensity { get; set; }
    /// <summary>Share of the employee's added source lines rewritten or deleted within ~3 weeks (GitClear-style churn).</summary>
    public double? ChurnRate { get; set; }
    public double? AiChurnRate { get; set; }
    public double? HumanChurnRate { get; set; }
    public double? HumanCodeDensity { get; set; }
    public string AiComparisonStatus { get; set; } = "";
    public string AiComparisonExplanation { get; set; } = "";

    public double Confidence { get; set; }
    public string Summary { get; set; } = "";

    public List<SkillAssessment> Skills { get; set; } = new();
    public List<Evidence> Evidence { get; set; } = new();
    public List<Recommendation> Recommendations { get; set; } = new();
}

public class SkillAssessment
{
    public int Id { get; set; }
    public int AssessmentId { get; set; }
    public string Skill { get; set; } = "";
    public int? Score { get; set; }
    public double Confidence { get; set; }
    public string Status { get; set; } = "";
    public string Explanation { get; set; } = "";
    public int FindingCount { get; set; }
    public int PositiveCount { get; set; }
    /// <summary>JSON array of penalty contributions: [{ruleId,title,severity,count,penalty}].</summary>
    public string BreakdownJson { get; set; } = "[]";
    public int OpportunityLines { get; set; }
    public double? Density { get; set; }
    public double Bonus { get; set; }
}

public class Evidence
{
    public long Id { get; set; }
    public int AssessmentId { get; set; }
    public string RuleId { get; set; } = "";
    public string Skill { get; set; } = "";
    public string Severity { get; set; } = "";
    public bool IsPositive { get; set; }
    public bool IsAiLine { get; set; }
    public string FilePath { get; set; } = "";
    public int Line { get; set; }
    public string Message { get; set; } = "";
    public string Snippet { get; set; } = "";
}

public class Recommendation
{
    public int Id { get; set; }
    public int AssessmentId { get; set; }
    public string Skill { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public bool Completed { get; set; }
    /// <summary>"rule" (rule-based analysis) or "rater" (Rater (EvalOps) review).</summary>
    public string Source { get; set; } = RecommendationSources.Rule;
    /// <summary>Code location the item refers to (Rater items).</summary>
    public string? FilePath { get; set; }
    public int? Line { get; set; }
}

public static class RecommendationSources
{
    public const string Rule = "rule";
    public const string Rater = "rater";
}

public class AuditLog
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public int? UserId { get; set; }
    public string UserEmail { get; set; } = "";
    public string Action { get; set; } = "";
    public string Resource { get; set; } = "";
    public string? ResourceId { get; set; }
    public string? Ip { get; set; }
}
