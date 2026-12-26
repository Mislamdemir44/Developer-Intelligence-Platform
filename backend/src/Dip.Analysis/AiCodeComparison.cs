using System.Globalization;

namespace Dip.Analysis;

/// <summary>Finding density of AI-generated vs human-written code of one author.</summary>
public sealed record AiHumanComparison(
    int AiLines,
    int HumanLines,
    int AiFindings,
    int HumanFindings,
    double? AiDensity,
    double? HumanDensity,
    int? AiScore,
    int? HumanScore,
    string Status,
    string Explanation);

/// <summary>
/// Compares the quality of code that is still owned by AI-assisted commits with the code the developer wrote
/// (or rewrote) themselves. Uses the same penalty weights as the skill engine; test-related rules are excluded.
/// </summary>
public static class AiCodeComparison
{
    public const int MinLines = 40;
    /// <summary>Penalty per KLOC at which the score halves (score = 100 / (1 + density / HalfScoreDensity)).</summary>
    private const double HalfScoreDensity = 40;

    public static AiHumanComparison Compare(AuthorCodeProfile p, int minLines = MinLines)
    {
        var inv = CultureInfo.InvariantCulture;
        var aiLines = p.AiProductionLines;
        var humanLines = Math.Max(0, p.ProductionLines - p.AiProductionLines);
        var problems = p.Findings.Where(f => !f.IsPositive && f.Skill != Skill.Testing).ToList();
        var ai = problems.Where(f => f.IsAiLine).ToList();
        var human = problems.Where(f => !f.IsAiLine).ToList();

        (double? density, int? score) Side(List<Finding> fs, int lines)
        {
            if (lines < minLines) return (null, null);
            var d = fs.Sum(f => SkillEngine.Weight(f.Severity)) / Math.Max(lines / 1000.0, 0.05);
            return (Math.Round(d, 1), (int)Math.Round(100 / (1 + d / HalfScoreDensity)));
        }

        var (aiDensity, aiScore) = Side(ai, aiLines);
        var (humanDensity, humanScore) = Side(human, humanLines);

        if (aiScore == null && humanScore == null)
        {
            return new AiHumanComparison(aiLines, humanLines, ai.Count, human.Count, null, null, null, null,
                AssessmentStatus.InsufficientEvidence,
                string.Format(inv, "Karşılaştırma için yeterli kod yok (AI: {0} satır, elle: {1} satır; her biri için en az {2} satır gerekli).",
                    aiLines, humanLines, minLines));
        }

        string text;
        if (aiScore != null && humanScore != null)
        {
            var diff = aiScore.Value - humanScore.Value;
            var verdict = Math.Abs(diff) < 10
                ? "AI ile üretilen kod ve elle yazılan kod benzer kalitede."
                : diff < 0
                    ? "AI ile üretilen kod, geliştiricinin elle yazdığı koddan belirgin şekilde daha sorunlu: AI çıktısı yeterince incelenmeden kabul ediliyor olabilir."
                    : "AI ile üretilen kod, elle yazılan koddan daha az sorunlu: geliştirici AI'ı iyi yönlendiriyor, kendi yazdığı kodda gelişim alanı var.";
            text = string.Format(inv,
                "AI commit'lerinden gelen {0} satırda {1} bulgu ({2:0.#}/KLOC → {3}), elle yazılan {4} satırda {5} bulgu ({6:0.#}/KLOC → {7}). {8}",
                aiLines, ai.Count, aiDensity, aiScore, humanLines, human.Count, humanDensity, humanScore, verdict);
        }
        else if (aiScore != null)
        {
            text = string.Format(inv, "Kodun neredeyse tamamı AI commit'lerinden geliyor: {0} satırda {1} bulgu ({2:0.#}/KLOC → {3}). Elle yazılan kod karşılaştırma için yetersiz ({4} satır).",
                aiLines, ai.Count, aiDensity, aiScore, humanLines);
        }
        else
        {
            text = string.Format(inv, "AI commit'lerinden kalan kod karşılaştırma için yetersiz ({0} satır). Elle yazılan {1} satırda {2} bulgu ({3:0.#}/KLOC → {4}).",
                aiLines, humanLines, human.Count, humanDensity, humanScore);
        }

        return new AiHumanComparison(aiLines, humanLines, ai.Count, human.Count, aiDensity, humanDensity, aiScore, humanScore,
            AssessmentStatus.Ok, text);
    }
}
