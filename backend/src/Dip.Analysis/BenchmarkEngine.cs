namespace Dip.Analysis;

public sealed class BenchmarkDefinition
{
    public string Name { get; init; } = "";
    public string Level { get; init; } = "Senior";
    public int TargetScore { get; init; } = 75;
    public IReadOnlyDictionary<Skill, double> Weights { get; init; } = new Dictionary<Skill, double>();

    /// <summary>Default backend weights from the concept report (section 7).</summary>
    public static IReadOnlyDictionary<Skill, double> DefaultDotNetWeights => W(15, 20, 15, 10, 10, 10, 10, 10);

    /// <summary>
    /// Default weights per specialty. Keys match Employee.Specialty; "dotnet" is kept for existing data.
    /// Order: Language, Framework, Architecture, DataAccess, Testing, Security, Performance, CodeQuality.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Title, IReadOnlyDictionary<Skill, double> Weights)> Specialties =
        new Dictionary<string, (string, IReadOnlyDictionary<Skill, double>)>(StringComparer.OrdinalIgnoreCase)
        {
            ["dotnet"] = (".NET Developer", W(15, 20, 15, 10, 10, 10, 10, 10)),
            ["java"] = ("Java / Kotlin Backend Developer", W(15, 20, 15, 10, 10, 10, 10, 10)),
            ["python"] = ("Python Developer", W(15, 15, 15, 10, 15, 10, 10, 10)),
            ["android"] = ("Android Developer", W(20, 25, 15, 5, 10, 10, 10, 5)),
            ["ios"] = ("iOS / Swift Developer", W(20, 25, 15, 5, 10, 10, 10, 5)),
            ["mobile"] = ("Mobil Developer (Flutter / React Native)", W(20, 25, 15, 5, 10, 10, 10, 5)),
            ["frontend"] = ("Frontend Developer (JS / TS)", W(20, 25, 15, 0, 15, 10, 5, 10)),
            ["fullstack"] = ("Full-stack Developer", W(15, 20, 15, 10, 10, 10, 10, 10)),
            ["go"] = ("Go Developer", W(20, 15, 15, 10, 15, 10, 10, 5)),
            ["general"] = ("Software Developer", W(20, 15, 15, 10, 10, 10, 10, 10)),
        };

    private static IReadOnlyDictionary<Skill, double> W(double language, double framework, double architecture, double data,
        double testing, double security, double performance, double quality) => new Dictionary<Skill, double>
    {
        [Skill.Language] = language,
        [Skill.Framework] = framework,
        [Skill.Architecture] = architecture,
        [Skill.DataAccess] = data,
        [Skill.Testing] = testing,
        [Skill.Security] = security,
        [Skill.Performance] = performance,
        [Skill.CodeQuality] = quality,
    };
}

public sealed record SkillGap(Skill Skill, int? Score, int Target, int? Gap, double Weight);

public sealed record BenchmarkResult(
    string Status,
    int? WeightedScore,
    int? Fit,
    double Coverage,
    IReadOnlyList<SkillGap> Gaps,
    string Explanation);

public static class BenchmarkEngine
{
    /// <summary>Minimum share of benchmark weight that must be backed by evidence to compute a fit.</summary>
    public const double MinCoverage = 0.5;

    /// <summary>
    /// Fit = weighted average of min(1, score / target). Exceeding the target in one skill does not compensate for
    /// a gap in another. Skills without evidence are excluded and reduce <see cref="BenchmarkResult.Coverage"/>.
    /// </summary>
    public static BenchmarkResult Evaluate(BenchmarkDefinition benchmark, IEnumerable<SkillResult> skills)
    {
        var byskill = skills.ToDictionary(s => s.Skill);
        var totalWeight = benchmark.Weights.Values.Sum();
        var gaps = new List<SkillGap>();
        double coveredWeight = 0, fitSum = 0, scoreSum = 0;

        foreach (var (skill, weight) in benchmark.Weights)
        {
            if (weight <= 0) continue;
            byskill.TryGetValue(skill, out var r);
            var score = r?.Score;
            gaps.Add(new SkillGap(skill, score, benchmark.TargetScore, score.HasValue ? benchmark.TargetScore - score.Value : null, weight));
            if (!score.HasValue) continue;
            coveredWeight += weight;
            fitSum += weight * Math.Min(1.0, (double)score.Value / benchmark.TargetScore);
            scoreSum += weight * score.Value;
        }

        var coverage = totalWeight <= 0 ? 0 : Math.Round(coveredWeight / totalWeight, 2);
        gaps = gaps.OrderByDescending(g => (g.Gap ?? int.MinValue) * g.Weight).ToList();
        if (coveredWeight <= 0 || coverage < MinCoverage)
        {
            return new BenchmarkResult(AssessmentStatus.InsufficientEvidence, null, null, coverage, gaps,
                $"Benchmark ağırlığının yalnızca %{coverage * 100:0}'i kanıtla desteklenebildi (en az %{MinCoverage * 100:0} gerekli).");
        }

        var weighted = (int)Math.Round(scoreSum / coveredWeight);
        var fit = (int)Math.Round(100 * fitSum / coveredWeight);
        var below = gaps.Where(g => g.Gap > 0).Select(g => $"{SkillNames.Label(g.Skill)} ({g.Score}/{g.Target})").ToList();
        var explanation = $"{benchmark.Name}: ağırlıklı skor {weighted}, hedef {benchmark.TargetScore}. " +
                          $"Kapsam %{coverage * 100:0}. " +
                          (below.Count > 0 ? $"Hedefin altındaki alanlar: {string.Join(", ", below)}." : "Tüm ölçülen alanlar hedefte.");
        return new BenchmarkResult(AssessmentStatus.Ok, weighted, fit, coverage, gaps, explanation);
    }
}
