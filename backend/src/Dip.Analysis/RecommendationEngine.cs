namespace Dip.Analysis;

public sealed record RecommendationItem(Skill Skill, string Priority, string Title, string Detail);

/// <summary>Builds a prioritised, evidence-linked development plan from skill gaps.</summary>
public static class RecommendationEngine
{
    private static readonly IReadOnlyDictionary<Skill, string> SkillAdvice = new Dictionary<Skill, string>
    {
        [Skill.Language] = "Kullandığınız dilin hata yönetimi, null güvenliği, async/coroutine modeli ve deyimsel (idiomatic) kullanımı üzerine odaklı pratik yapın.",
        [Skill.Framework] = "Kullandığınız framework'ün (ASP.NET Core, Spring, Android Jetpack, Django/FastAPI, React ...) DI, yaşam döngüsü ve önerilen mimari kalıplarını çalışın.",
        [Skill.Architecture] = "Katmanlı / Clean Architecture, SOLID (özellikle SRP ve DIP) ve UI/controller katmanını ince tutma pratiği yapın.",
        [Skill.DataAccess] = "ORM sorgu davranışı (lazy/eager loading), N+1 problemi, projeksiyon ve indeks kullanımını inceleyin.",
        [Skill.Testing] = "Yazdığınız kod için birim testleri (assertion içeren) ve kritik akışlar için entegrasyon testleri ekleyin.",
        [Skill.Security] = "OWASP Top 10, parametreli sorgular, secret yönetimi, güvenli deserialization ve yetkilendirme konularını çalışın.",
        [Skill.Performance] = "Async en iyi pratikleri, bloklayan çağrılar, bellek tahsisi ve sorgu performansını inceleyin.",
        [Skill.CodeQuality] = "Refactoring teknikleri (Extract Method, guard clause) ve Clean Code prensiplerini uygulayın.",
    };

    public static IReadOnlyList<RecommendationItem> Build(BenchmarkResult benchmark, IReadOnlyList<SkillResult> skills,
        IEnumerable<Finding> findings, int max = 6)
    {
        var findingList = findings.Where(f => !f.IsPositive).ToList();
        var items = new List<RecommendationItem>();

        foreach (var gap in benchmark.Gaps.Where(g => g.Gap is > 0).OrderByDescending(g => g.Gap!.Value * g.Weight))
        {
            var priority = gap.Gap >= 20 ? "High" : gap.Gap >= 10 ? "Medium" : "Low";
            var topRules = findingList.Where(f => f.Skill == gap.Skill)
                .GroupBy(f => f.RuleId)
                .OrderByDescending(g => g.Sum(f => SkillEngine.Weight(f.Severity)))
                .Take(3)
                .ToList();
            var detail = $"Skor {gap.Score}, hedef {gap.Target} (fark {gap.Gap}). ";
            if (topRules.Count > 0)
            {
                detail += "Öncelikli düzeltmeler: " + string.Join(" ", topRules.Select(g =>
                    $"[{g.Key}] {RuleCatalog.Title(g.Key)} — {g.Count()} yer. {RuleCatalog.Advice(g.Key)}"));
                detail += " ";
            }
            detail += SkillAdvice.GetValueOrDefault(gap.Skill, "");
            items.Add(new RecommendationItem(gap.Skill, priority, $"{SkillNames.Label(gap.Skill)} alanını güçlendirin", detail.Trim()));
        }

        // Critical findings always produce a recommendation, even if the skill score is above target.
        foreach (var g in findingList.Where(f => f.Severity == Severity.Critical).GroupBy(f => f.RuleId))
        {
            if (items.Any(i => i.Skill == g.First().Skill && i.Priority == "High")) continue;
            var sample = g.First();
            items.Insert(0, new RecommendationItem(sample.Skill, "High", $"Kritik: {RuleCatalog.Title(g.Key)}",
                $"{g.Count()} kritik bulgu (ör. {sample.FilePath}:{sample.Line}). {RuleCatalog.Advice(g.Key)}"));
        }

        foreach (var s in skills.Where(s => s.Status == AssessmentStatus.InsufficientEvidence && s.Skill is Skill.Testing))
        {
            items.Add(new RecommendationItem(s.Skill, "Low", "Test kanıtı oluşturun", s.Explanation));
        }

        return items.Take(max).ToList();
    }
}
