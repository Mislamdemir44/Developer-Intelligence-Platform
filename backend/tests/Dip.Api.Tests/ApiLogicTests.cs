using Dip.Analysis;
using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Xunit;

namespace Dip.Api.Tests;

public class PasswordPolicyTests
{
    [Theory]
    [InlineData("short1A!", false)]          // too short
    [InlineData("alllowercaseletters", false)] // one character class
    [InlineData("lowercase123456", false)]   // two classes
    [InlineData("Lowercase123456", true)]    // three classes
    [InlineData("Str0ng-Passw0rd!", true)]
    public void Validates_length_and_character_classes(string password, bool valid) =>
        Assert.Equal(valid, PasswordPolicy.Validate(password) == null);
}

public class AiUsageTests
{
    [Fact]
    public void Unknown_when_no_activity()
    {
        var r = AssessmentBuilder.EvaluateAi(new AiUsageInput(0, 0, 0, 0, 0, 0, 0, 0));
        Assert.Null(r.UsageRatio);
        Assert.Equal("Unknown", r.Dependency);
    }

    [Fact]
    public void High_dependency_when_ai_code_is_kept_unreviewed()
    {
        var r = AssessmentBuilder.EvaluateAi(new AiUsageInput(
            Commits: 10, AiCommits: 9, LinesAdded: 1000, AiLinesAdded: 900, AiCommitsFollowedUp: 0,
            ClaudeSessions: 0, ClaudePrompts: 0, ClaudeAiLinesWritten: 0,
            OwnedLines: 800, AiOwnedLines: 760, AiCsLinesAdded: 800));
        Assert.Equal(0.95, r.UsageRatio);      // blame share (760/800) beats commit share (0.9)
        Assert.Equal(0.95, r.RetentionRatio);  // 760 of 800 AI lines untouched
        Assert.Equal("High", r.Dependency);
    }

    [Fact]
    public void Low_dependency_when_ai_output_is_reworked()
    {
        var r = AssessmentBuilder.EvaluateAi(new AiUsageInput(
            Commits: 10, AiCommits: 8, LinesAdded: 1000, AiLinesAdded: 700, AiCommitsFollowedUp: 6,
            ClaudeSessions: 0, ClaudePrompts: 0, ClaudeAiLinesWritten: 0,
            OwnedLines: 900, AiOwnedLines: 200, AiCsLinesAdded: 700));
        Assert.Equal(0.75, r.ReviewRatio);
        Assert.Equal("Low", r.Dependency);
    }
}

public class BenchmarkMapperTests
{
    [Fact]
    public void Maps_known_skills_and_ignores_unknown_keys()
    {
        var b = new Benchmark { Name = "Senior", Level = Levels.Senior, TargetScore = 75, WeightsJson = "{\"CSharp\":15,\"security\":10,\"Cobol\":99}" };
        var d = BenchmarkMapper.ToDefinition(b);
        Assert.Equal(2, d.Weights.Count);
        Assert.Equal(15, d.Weights[Skill.Language]); // legacy key "CSharp" maps to the language-independent skill
        Assert.Equal(10, d.Weights[Skill.Security]);
    }
}

public class EmployeeTests
{
    [Fact]
    public void All_emails_are_normalized_and_distinct()
    {
        var e = new Employee { Email = "Ahmet@Corp.com", GitEmails = "ahmet@corp.com, 123+ahmet@users.noreply.github.com ,," };
        Assert.Equal(new[] { "ahmet@corp.com", "123+ahmet@users.noreply.github.com" }, e.AllEmails().ToArray());
    }
}

public class SchedulerTests
{
    [Fact]
    public void Repository_is_due_when_interval_elapsed()
    {
        var now = new DateTime(2026, 9, 28, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(RepositoryScheduler.IsDue(new GitRepository { AutoAnalyzeHours = null }, now));
        Assert.True(RepositoryScheduler.IsDue(new GitRepository { AutoAnalyzeHours = 6, LastAnalyzedAt = null }, now));
        Assert.False(RepositoryScheduler.IsDue(new GitRepository { AutoAnalyzeHours = 6, LastAnalyzedAt = now.AddHours(-5) }, now));
        Assert.True(RepositoryScheduler.IsDue(new GitRepository { AutoAnalyzeHours = 6, LastAnalyzedAt = now.AddHours(-6) }, now));
    }
}

public class CoachTests
{
    private static Assessment Sample()
    {
        var a = new Assessment
        {
            ProductionLines = 800, TestLines = 0, CodeQualityScore = 52, BenchmarkFit = 54, Confidence = 0.6,
            AiUsageRatio = 0.9, AiDependency = "High", AiCodeScore = 20, HumanCodeScore = 70, AiRetentionRatio = 1,
            Benchmark = new Benchmark { Level = "Senior", TargetScore = 75 }
        };
        a.Skills.Add(new SkillAssessment { Skill = "Architecture", Score = 31, Status = "OK", PositiveCount = 0 });
        a.Skills.Add(new SkillAssessment { Skill = "Language", Score = 90, Status = "OK", PositiveCount = 3 });
        a.Skills.Add(new SkillAssessment { Skill = "Testing", Score = 10, Status = "OK", Explanation = "Hiç test yok." });
        return a;
    }

    [Fact]
    public void Template_contains_evidence_based_actions_and_plan()
    {
        var evidence = new List<Evidence>
        {
            new() { RuleId = "DIP030", Skill = "Architecture", Severity = "Major", FilePath = "src/OrdersController.cs", Line = 9 },
            new() { RuleId = "DIP030", Skill = "Architecture", Severity = "Major", FilePath = "src/CustomersController.cs", Line = 7 },
        };
        var r = CoachService.BuildTemplate(Sample(), new Employee { FullName = "Ahmet", Level = "Senior" }, evidence);
        Assert.Equal("template", r.Source);
        Assert.Equal(5, r.Sections.Count);
        var focus = string.Join(" ", r.Sections.Single(s => s.Title == "Öncelikli gelişim alanları").Items);
        Assert.Contains("src/OrdersController.cs:9", focus);
        Assert.Contains("×2", focus);
        Assert.Contains("Dil Hakimiyeti: 90/100", string.Join(" ", r.Sections.Single(s => s.Title == "Güçlü yönler").Items));
        Assert.Contains("daha sorunlu", string.Join(" ", r.Sections.Single(s => s.Title == "AI ile çalışma").Items));
        Assert.Contains("2 kritik/major", string.Join(" ", r.Sections.Single(s => s.Title == "30-60-90 gün planı").Items));
    }

    [Fact]
    public void Template_without_evidence_does_not_claim_targets_are_met()
    {
        var a = new Assessment { ProductionLines = 2 };
        a.Skills.Add(new SkillAssessment { Skill = "Language", Score = null, Status = "INSUFFICIENT_EVIDENCE" });
        var r = CoachService.BuildTemplate(a, new Employee { FullName = "Yeni", Level = "Junior" }, new List<Evidence>());
        var all = string.Join(" ", r.Sections.SelectMany(s => s.Items));
        Assert.DoesNotContain("hedefte", all);
        Assert.Contains("Ölçülebilir alan yok", all);
        Assert.Equal(3, r.Sections.Count);
    }

    [Fact]
    public void Markdown_from_llm_is_parsed_into_sections()
    {
        var s = CoachService.ParseMarkdown("## Genel durum\n- Birinci\n- İkinci\n\n## Plan\n* Üçüncü\n");
        Assert.Equal(2, s.Count);
        Assert.Equal(new[] { "Birinci", "İkinci" }, s[0].Items);
        Assert.Equal("Plan", s[1].Title);
    }
}

public class SpecialtyTests
{
    [Theory]
    [InlineData("Kotlin", "Android", "android")]
    [InlineData("Java", "Spring", "java")]
    [InlineData("Python", "", "python")]
    [InlineData("TypeScript", "React", "frontend")]
    [InlineData("C#", "ASP.NET Core", "dotnet")]
    [InlineData("Swift", "", "ios")]
    public void Specialty_is_derived_from_dominant_language(string language, string framework, string expected)
    {
        var p = new AuthorCodeProfile("dev@x.com");
        p.Languages[language] = 500;
        p.Languages["Go"] = 20;
        if (framework.Length > 0) p.Frameworks[framework] = 400;
        Assert.Equal(expected, AnalysisPipeline.SpecialtyFromLanguages(p));
    }

    [Fact]
    public void Every_specialty_has_positive_weights_for_all_scored_skills()
    {
        foreach (var (key, (_, weights)) in BenchmarkDefinition.Specialties)
        {
            Assert.True(weights.Values.Sum() >= 99, key);
            Assert.Equal(Enum.GetValues<Skill>().Length, weights.Count);
        }
    }
}

public class ChurnTests
{
    [Fact]
    public void Churn_rates_are_split_between_ai_and_human_code()
    {
        var r = AssessmentBuilder.EvaluateAi(new AiUsageInput(10, 5, 400, 200, 1, 0, 0, 0, OwnedLines: 300, AiOwnedLines: 150,
            CodeLinesAdded: 400, AiCodeLinesAdded: 200, ChurnedLines: 60, AiChurnedLines: 50));
        Assert.Equal(0.15, r.ChurnRate);
        Assert.Equal(0.25, r.AiChurnRate);
        Assert.Equal(0.05, r.HumanChurnRate);
        Assert.Contains("churn", r.Explanation);
    }

    [Fact]
    public void Churn_needs_enough_code()
    {
        var r = AssessmentBuilder.EvaluateAi(new AiUsageInput(2, 1, 40, 20, 0, 0, 0, 0, OwnedLines: 40, CodeLinesAdded: 40, AiCodeLinesAdded: 20, ChurnedLines: 10));
        Assert.Null(r.ChurnRate);
        Assert.Null(r.AiChurnRate);
    }
}
