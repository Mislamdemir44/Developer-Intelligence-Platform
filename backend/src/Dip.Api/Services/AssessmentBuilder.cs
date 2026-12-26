using System.Globalization;
using System.Text.Json;
using Dip.Analysis;
using Dip.Api.Data;

namespace Dip.Api.Services;

public static class BenchmarkMapper
{
    public static BenchmarkDefinition ToDefinition(Benchmark b)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, double>>(b.WeightsJson) ?? new Dictionary<string, double>();
        var weights = new Dictionary<Skill, double>();
        foreach (var (k, v) in raw)
        {
            if (SkillNames.TryParse(k, out var skill)) weights[skill] = v;
        }
        return new BenchmarkDefinition { Name = b.Name, Level = b.Level, TargetScore = b.TargetScore, Weights = weights };
    }
}

/// <summary>AI usage signals for one employee within one analysis run.</summary>
public sealed record AiUsageInput(
    int Commits,
    int AiCommits,
    int LinesAdded,
    int AiLinesAdded,
    int AiCommitsFollowedUp,
    int ClaudeSessions,
    int ClaudePrompts,
    int ClaudeAiLinesWritten,
    int OwnedLines = 0,
    int AiOwnedLines = 0,
    int AiCsLinesAdded = 0,
    int CodeLinesAdded = 0,
    int AiCodeLinesAdded = 0,
    int ChurnedLines = 0,
    int AiChurnedLines = 0);

public sealed record AiUsageResult(double? UsageRatio, double? ReviewRatio, double? RetentionRatio, string Dependency, string Explanation,
    double? ChurnRate = null, double? AiChurnRate = null, double? HumanChurnRate = null);

/// <summary>Combines code analysis, benchmark and AI signals into a persisted, explainable Assessment.</summary>
public static class AssessmentBuilder
{
    public const int MaxEvidencePerRule = 30;
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static AiUsageResult EvaluateAi(AiUsageInput i)
    {
        var inv = CultureInfo.InvariantCulture;
        if (i.LinesAdded <= 0 && i.ClaudeSessions == 0 && i.OwnedLines <= 0)
            return new AiUsageResult(null, null, null, "Unknown", "Bu çalışmada commit veya Claude Code oturumu bulunamadı.");

        // Candidate usage signals; the strongest evidence wins.
        var candidates = new List<double>();
        if (i.LinesAdded > 0) candidates.Add((double)i.AiLinesAdded / i.LinesAdded);                       // AI commits' share of added lines
        if (i.LinesAdded > 0 && i.ClaudeAiLinesWritten > 0) candidates.Add(Math.Min(1, (double)i.ClaudeAiLinesWritten / i.LinesAdded)); // Claude Code logs
        if (i.OwnedLines > 0) candidates.Add((double)i.AiOwnedLines / i.OwnedLines);                     // AI share of current code (blame)
        double? usage = candidates.Count == 0 ? null : candidates.Max();

        double? review = i.AiCommits > 0 ? (double)i.AiCommitsFollowedUp / i.AiCommits : null;
        double? retention = i.AiCsLinesAdded >= 20 ? Math.Min(1, (double)i.AiOwnedLines / i.AiCsLinesAdded) : null;

        var dependency = "Unknown";
        if (usage.HasValue)
        {
            // Review signal: explicit follow-up edits; otherwise how much of the AI code was reworked (1 - retention).
            var r = review ?? (retention.HasValue ? 1 - retention.Value : 0.5);
            dependency = usage >= 0.6 && r < 0.3 ? "High"
                : usage >= 0.3 && r < 0.5 ? "Medium"
                : "Low";
        }

        var parts = new List<string>();
        if (i.Commits > 0)
            parts.Add(string.Format(inv, "{0}/{1} commit AI destekli olarak işaretli (Co-Authored-By / Claude Code izi); {2}/{3} eklenen satır bu commit'lerde.",
                i.AiCommits, i.Commits, i.AiLinesAdded, i.LinesAdded));
        if (i.OwnedLines > 0)
            parts.Add(string.Format(inv, "Güncel kodunun {0}/{1} satırı (%{2:0}) son olarak AI destekli commit'lerle değişmiş.",
                i.AiOwnedLines, i.OwnedLines, 100.0 * i.AiOwnedLines / i.OwnedLines));
        if (i.ClaudeSessions > 0)
            parts.Add(string.Format(inv, "Claude Code kayıtları: {0} oturum, {1} prompt, AI tarafından yazılan {2} satır.",
                i.ClaudeSessions, i.ClaudePrompts, i.ClaudeAiLinesWritten));
        if (review.HasValue)
            parts.Add(string.Format(inv, "AI commit'lerinin %{0:0}'inden sonra geliştirici aynı dosyaları kendisi düzenlemiş (inceleme/doğrulama sinyali).",
                review.Value * 100));
        if (retention.HasValue)
            parts.Add(string.Format(inv, "AI commit'leriyle eklenen kaynak kod satırlarının %{0:0}'i hâlâ değiştirilmeden duruyor.", retention.Value * 100));
        double? churn = i.CodeLinesAdded >= 50 ? Math.Round((double)i.ChurnedLines / i.CodeLinesAdded, 3) : null;
        double? aiChurn = i.AiCodeLinesAdded >= 30 ? Math.Round((double)i.AiChurnedLines / i.AiCodeLinesAdded, 3) : null;
        var humanAdded = i.CodeLinesAdded - i.AiCodeLinesAdded;
        double? humanChurn = humanAdded >= 30 ? Math.Round((double)Math.Max(0, i.ChurnedLines - i.AiChurnedLines) / humanAdded, 3) : null;
        if (churn.HasValue)
            parts.Add(string.Format(inv, "Eklediği kaynak kod satırlarının %{0:0.#}'i 3 hafta içinde yeniden yazılmış veya silinmiş (churn){1}.",
                churn.Value * 100,
                aiChurn.HasValue && humanChurn.HasValue ? string.Format(inv, "; AI kodunda %{0:0.#}, elle yazılan kodda %{1:0.#}", aiChurn.Value * 100, humanChurn.Value * 100) : ""));
        parts.Add("AI kullanımı teknik yetkinlik skorlarına dahil edilmez; ayrı bir boyut olarak raporlanır.");

        return new AiUsageResult(usage.HasValue ? Math.Round(usage.Value, 3) : null,
            review.HasValue ? Math.Round(review.Value, 3) : null,
            retention.HasValue ? Math.Round(retention.Value, 3) : null,
            dependency, string.Join(" ", parts), churn, aiChurn, humanChurn);
    }

    public static Assessment Build(
        Employee employee,
        AnalysisRun run,
        AuthorCodeProfile profile,
        Benchmark? benchmarkEntity,
        IReadOnlyList<Benchmark> allBenchmarksForSpecialty,
        AiUsageInput ai,
        SkillEngine engine)
    {
        var skills = engine.Evaluate(profile);
        var benchmark = benchmarkEntity != null
            ? BenchmarkMapper.ToDefinition(benchmarkEntity)
            : new BenchmarkDefinition { Name = "Senior Software Developer", TargetScore = 75, Weights = BenchmarkDefinition.Specialties["general"].Weights };
        var bench = BenchmarkEngine.Evaluate(benchmark, skills);
        var recs = RecommendationEngine.Build(bench, skills, profile.Findings);
        var aiResult = EvaluateAi(ai);
        var comparison = AiCodeComparison.Compare(profile);

        // Highest level whose benchmark is met with >= 90% fit.
        string? suggested = null;
        foreach (var b in allBenchmarksForSpecialty.OrderBy(b => Array.IndexOf(Levels.Ordered, b.Level)))
        {
            var r = BenchmarkEngine.Evaluate(BenchmarkMapper.ToDefinition(b), skills);
            if (r.Fit is >= 90) suggested = b.Level;
        }

        var a = new Assessment
        {
            EmployeeId = employee.Id,
            AnalysisRunId = run.Id,
            BenchmarkId = benchmarkEntity?.Id,
            ProductionLines = profile.ProductionLines,
            TestLines = profile.TestLines,
            Methods = profile.Methods.Count,
            Files = profile.Files.Count,
            LanguagesJson = profile.Languages.Count == 0 ? null : JsonSerializer.Serialize(profile.Languages.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value)),
            FrameworksJson = profile.Frameworks.Count == 0 ? null : JsonSerializer.Serialize(profile.Frameworks.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value)),
            CodeQualityScore = SkillEngine.OverallQuality(skills),
            BenchmarkFit = bench.Fit,
            BenchmarkWeightedScore = bench.WeightedScore,
            BenchmarkCoverage = bench.Coverage,
            BenchmarkStatus = bench.Status,
            BenchmarkExplanation = bench.Explanation,
            SuggestedLevel = suggested,
            AiUsageRatio = aiResult.UsageRatio,
            AiReviewRatio = aiResult.ReviewRatio,
            AiDependency = aiResult.Dependency,
            AiExplanation = aiResult.Explanation,
            AiRetentionRatio = aiResult.RetentionRatio,
            ChurnRate = aiResult.ChurnRate,
            AiChurnRate = aiResult.AiChurnRate,
            HumanChurnRate = aiResult.HumanChurnRate,
            AiOwnedLines = profile.AiLines,
            AiCodeScore = comparison.AiScore,
            HumanCodeScore = comparison.HumanScore,
            AiCodeDensity = comparison.AiDensity,
            HumanCodeDensity = comparison.HumanDensity,
            AiComparisonStatus = comparison.Status,
            AiComparisonExplanation = comparison.Explanation,
            Confidence = SkillEngine.OverallConfidence(skills),
        };

        a.Skills.AddRange(skills.Select(s => new SkillAssessment
        {
            Skill = s.Skill.ToString(),
            Score = s.Score,
            Confidence = s.Confidence,
            Status = s.Status,
            Explanation = s.Explanation,
            FindingCount = s.FindingCount,
            PositiveCount = s.PositiveCount,
            BreakdownJson = JsonSerializer.Serialize((s.Breakdown ?? Array.Empty<PenaltyItem>())
                .Select(b => new { b.RuleId, b.Title, Severity = b.Severity.ToString(), b.Count, b.Penalty }), WebJson),
            OpportunityLines = s.OpportunityLines,
            Density = s.Density,
            Bonus = s.Bonus
        }));

        foreach (var group in profile.Findings.GroupBy(f => f.RuleId))
        {
            foreach (var f in group.OrderByDescending(x => x.Severity).Take(MaxEvidencePerRule))
            {
                a.Evidence.Add(new Evidence
                {
                    RuleId = f.RuleId,
                    Skill = f.Skill.ToString(),
                    Severity = f.Severity.ToString(),
                    IsPositive = f.IsPositive,
                    IsAiLine = f.IsAiLine,
                    FilePath = f.FilePath,
                    Line = f.Line,
                    Message = f.Message,
                    Snippet = f.Snippet
                });
            }
        }

        a.Recommendations.AddRange(recs.Select(r => new Recommendation
        {
            Skill = r.Skill.ToString(),
            Priority = r.Priority,
            Title = r.Title,
            Detail = r.Detail
        }));

        var scored = skills.Where(s => s.Score.HasValue).OrderByDescending(s => s.Score).ToList();
        var strong = scored.Take(2).Select(s => $"{SkillNames.Label(s.Skill)} ({s.Score})");
        var weak = scored.AsEnumerable().Reverse().Take(2).Select(s => $"{SkillNames.Label(s.Skill)} ({s.Score})");
        var total = profile.Languages.Values.Sum();
        var languages = total == 0 ? "" : " Diller: " + string.Join(", ", profile.Languages.OrderByDescending(kv => kv.Value).Take(4)
            .Select(kv => $"{kv.Key} %{Math.Round(100.0 * kv.Value / total)}")) + ".";
        a.Summary = scored.Count == 0
            ? $"{employee.FullName} için yeterli kanıt yok (INSUFFICIENT_EVIDENCE): {profile.ProductionLines} satır üretim kodu analiz edilebildi."
            : $"{employee.FullName}: {profile.ProductionLines} satır üretim, {profile.TestLines} satır test kodu analiz edildi.{languages} " +
              $"Güçlü alanlar: {string.Join(", ", strong)}. Gelişim alanları: {string.Join(", ", weak)}. " +
              (bench.Fit.HasValue ? $"{benchmark.Name} uyumu {bench.Fit}/100." : "Benchmark uyumu için yeterli kanıt yok.");
        return a;
    }
}
