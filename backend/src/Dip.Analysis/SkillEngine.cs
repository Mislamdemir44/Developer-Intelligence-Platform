using System.Globalization;
using System.Text;

namespace Dip.Analysis;

/// <summary>
/// Turns an author's objective signals into explainable skill scores.
/// Principles: no score without evidence (INSUFFICIENT_EVIDENCE), every score carries its explanation and confidence.
/// </summary>
public sealed class SkillEngine
{
    /// <summary>Minimum number of production lines owned by an author before any skill is scored.</summary>
    public int MinProductionLines { get; init; } = 100;

    /// <summary>Minimum lines of framework / data-access code needed to score those skills.</summary>
    public int MinSpecificLines { get; init; } = 25;

    /// <summary>
    /// Penalty per KLOC at which a skill score halves: score = 100 / (1 + density / halfScoreDensity).
    /// A hyperbolic curve keeps a single finding in a small code base from collapsing the score to ~0.
    /// </summary>
    public static readonly IReadOnlyDictionary<Skill, double> HalfScoreDensity = new Dictionary<Skill, double>
    {
        [Skill.CodeQuality] = 30,
        [Skill.Language] = 20,
        [Skill.Architecture] = 15,
        [Skill.Framework] = 15,
        [Skill.DataAccess] = 12,
        [Skill.Security] = 12,
        [Skill.Performance] = 12,
    };

    public static double Weight(Severity s) => s switch
    {
        Severity.Info => 0.5,
        Severity.Minor => 1,
        Severity.Major => 3,
        Severity.Critical => 8,
        _ => 1
    };

    public IReadOnlyList<SkillResult> Evaluate(AuthorCodeProfile p)
    {
        var results = new List<SkillResult>();
        foreach (var skill in Enum.GetValues<Skill>())
        {
            results.Add(skill == Skill.Testing ? EvaluateTesting(p) : EvaluateGeneric(p, skill));
        }
        return results;
    }

    private SkillResult EvaluateGeneric(AuthorCodeProfile p, Skill skill)
    {
        var findings = p.Findings.Where(f => f.Skill == skill && !f.IsPositive).ToList();
        var positives = p.Findings.Count(f => f.Skill == skill && f.IsPositive);

        var (opportunityLines, reason) = skill switch
        {
            Skill.Framework => (p.FrameworkLines, "framework / platform kodu"),
            Skill.DataAccess => (p.DataLines, "veri erişimi kodu"),
            _ => (p.ProductionLines, "üretim kodu")
        };

        if (p.ProductionLines < MinProductionLines)
            return Insufficient(skill, $"Yalnızca {p.ProductionLines} satır üretim kodu var (en az {MinProductionLines} gerekli).");
        if (skill is Skill.Framework or Skill.DataAccess && opportunityLines < MinSpecificLines)
            return Insufficient(skill, $"Bu alanda yeterli {reason} yok ({opportunityLines} satır, en az {MinSpecificLines} gerekli).");
        if (skill == Skill.Architecture && p.Classes < 3)
            return Insufficient(skill, $"Mimari değerlendirme için en az 3 tip gerekli ({p.Classes} bulundu).");
        if (skill is Skill.Language or Skill.CodeQuality or Skill.Performance && p.Methods.Count < 5)
            return Insufficient(skill, $"Yalnızca {p.Methods.Count} metot analiz edilebildi (en az 5 gerekli).");

        var kloc = Math.Max(opportunityLines / 1000.0, 0.3);
        var penalty = findings.Sum(f => Weight(f.Severity));
        var density = penalty / kloc;
        var baseScore = 100 / (1 + density / HalfScoreDensity[skill]);
        var bonus = Math.Min(10, 2 * Math.Sqrt(positives));
        var score = (int)Math.Round(Math.Clamp(baseScore + bonus, 0, 100));
        var confidence = Math.Round(Math.Min(1, Math.Sqrt(opportunityLines / 2000.0)), 2);

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{opportunityLines} satır {reason} ve {p.Methods.Count} metot analiz edildi. ");
        if (findings.Count == 0) sb.Append("Bu alanda sorun bulgusu yok. ");
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $"{findings.Count} bulgu: ");
            sb.Append(string.Join(", ", findings.GroupBy(f => f.RuleId).OrderByDescending(g => g.Sum(f => Weight(f.Severity)))
                .Select(g => $"{g.Count()}× {RuleCatalog.Title(g.Key)} ({g.Key})")));
            sb.Append(". ");
        }
        if (positives > 0) sb.Append(CultureInfo.InvariantCulture, $"{positives} olumlu sinyal (+{bonus:0.#} puan). ");
        sb.Append(CultureInfo.InvariantCulture, $"Ceza yoğunluğu {density:0.#} puan/KLOC → skor {score}.");

        var breakdown = findings.GroupBy(f => (f.RuleId, f.Severity))
            .Select(g => new PenaltyItem(g.Key.RuleId, RuleCatalog.Title(g.Key.RuleId), g.Key.Severity, g.Count(),
                Math.Round(g.Count() * Weight(g.Key.Severity), 1)))
            .OrderByDescending(b => b.Penalty)
            .ToList();
        return new SkillResult(skill, score, confidence, AssessmentStatus.Ok, sb.ToString(), findings.Count, positives,
            breakdown, opportunityLines, Math.Round(density, 1), Math.Round(bonus, 1));
    }

    private SkillResult EvaluateTesting(AuthorCodeProfile p)
    {
        if (p.ProductionLines < MinProductionLines)
            return Insufficient(Skill.Testing, $"Yalnızca {p.ProductionLines} satır üretim kodu var (en az {MinProductionLines} gerekli).");

        var ratio = (double)p.TestLines / Math.Max(1, p.ProductionLines);
        var noAssert = p.TestMethods - p.TestMethodsWithAssert;
        double score;
        string detail;
        if (p.TestLines == 0)
        {
            score = 10;
            detail = "Geliştiriciye ait hiç test kodu bulunamadı.";
        }
        else
        {
            // 0.6 test/prod line ratio is considered complete coverage of effort for this heuristic.
            score = 20 + 70 * Math.Min(1, ratio / 0.6);
            if (p.TestMethods > 0) score += 10 * ((double)p.TestMethodsWithAssert / p.TestMethods);
            score -= Math.Min(30, noAssert * 3);
            detail = string.Create(CultureInfo.InvariantCulture,
                $"{p.TestLines} satır test / {p.ProductionLines} satır üretim kodu (oran {ratio:0.00}); {p.TestMethods} test metodu, {p.TestMethodsWithAssert} tanesi assertion içeriyor.");
        }
        var final = (int)Math.Round(Math.Clamp(score, 0, 100));
        // Tests may live in another repository -> confidence is capped.
        var confidence = Math.Round(Math.Min(0.7, Math.Sqrt(p.ProductionLines / 2000.0)), 2);
        var testBreakdown = noAssert > 0
            ? new List<PenaltyItem> { new("DIP070", RuleCatalog.Title("DIP070"), Severity.Minor, noAssert, Math.Min(30, noAssert * 3)) }
            : new List<PenaltyItem>();
        return new SkillResult(Skill.Testing, final, confidence, AssessmentStatus.Ok, $"{detail} → skor {final}.", noAssert,
            p.TestMethodsWithAssert, testBreakdown, p.ProductionLines, null, 0);
    }

    private static SkillResult Insufficient(Skill skill, string why) =>
        new(skill, null, 0, AssessmentStatus.InsufficientEvidence, why, 0, 0);

    /// <summary>Weights of the overall code quality score (report section 8: quality spans several areas).</summary>
    public static readonly IReadOnlyDictionary<Skill, double> QualityWeights = new Dictionary<Skill, double>
    {
        [Skill.CodeQuality] = 0.30,
        [Skill.Language] = 0.20,
        [Skill.Security] = 0.20,
        [Skill.Architecture] = 0.15,
        [Skill.Performance] = 0.15,
    };

    /// <summary>
    /// Overall code quality: weighted average of the quality-related skills that have evidence.
    /// Null when fewer than half of the weight is backed by evidence.
    /// </summary>
    public static int? OverallQuality(IEnumerable<SkillResult> results)
    {
        double sum = 0, weight = 0;
        foreach (var r in results)
        {
            if (!r.Score.HasValue || !QualityWeights.TryGetValue(r.Skill, out var w)) continue;
            sum += w * r.Score.Value;
            weight += w;
        }
        return weight < 0.5 ? null : (int)Math.Round(sum / weight);
    }

    /// <summary>Overall confidence of an assessment: average confidence of scored skills.</summary>
    public static double OverallConfidence(IEnumerable<SkillResult> results)
    {
        var scored = results.Where(r => r.Score.HasValue).ToList();
        return scored.Count == 0 ? 0 : Math.Round(scored.Average(r => r.Confidence), 2);
    }
}
