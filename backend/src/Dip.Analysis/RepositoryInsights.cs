namespace Dip.Analysis;

/// <summary>A commit reduced to what repository insights need (author key = employee key or raw e-mail).</summary>
public sealed record InsightCommit(DateTime Date, string AuthorKey, IReadOnlyList<InsightFileChange> Files);

public sealed record InsightFileChange(string Path, int Added, int Deleted);

public sealed record InsightAuthor(string Key, string Name, bool IsEmployee);

/// <summary>Per-file view: code health (1-10), change frequency and knowledge ownership.</summary>
public sealed record FileInsight(
    string Path,
    string Language,
    int Lines,
    int Changes,
    int Authors,
    string? TopOwner,
    bool TopOwnerIsEmployee,
    double TopOwnerShare,
    int Findings,
    double Penalty,
    int MaxComplexity,
    double Health,
    double HotspotScore);

public sealed record OwnerShare(string Name, bool IsEmployee, int Lines, double Share);

public sealed record ChurnRow(string Name, bool IsEmployee, int CodeLinesAdded, int ChurnedLines, double? ChurnRate,
    int AiCodeLinesAdded, double? AiChurnRate, double? HumanChurnRate);

public sealed class RepositoryInsights
{
    public int TotalLines { get; init; }
    public int Files { get; init; }
    public Dictionary<string, int> Languages { get; init; } = new();
    public int? BusFactor { get; init; }
    public IReadOnlyList<OwnerShare> TopOwners { get; init; } = Array.Empty<OwnerShare>();
    /// <summary>Share of current lines last written by people who are not (or no longer) employees.</summary>
    public double OrphanShare { get; init; }
    /// <summary>Files (≥ 50 lines) where a single person owns ≥ 80 % of the lines.</summary>
    public int KnowledgeIslands { get; init; }
    public double AverageHealth { get; init; }
    public int HealthyShare { get; init; }
    public IReadOnlyList<FileInsight> Hotspots { get; init; } = Array.Empty<FileInsight>();
    public IReadOnlyList<FileInsight> KnowledgeRisks { get; init; } = Array.Empty<FileInsight>();
    public IReadOnlyList<FileInsight> LowestHealth { get; init; } = Array.Empty<FileInsight>();
    public IReadOnlyList<ChurnRow> Churn { get; set; } = Array.Empty<ChurnRow>();
    public int CommitsAnalyzed { get; init; }
}

/// <summary>
/// Behavioural code analysis in the spirit of CodeScene: technical debt matters most where code is both unhealthy and
/// changed often (hotspots); knowledge concentrated in one person is a delivery risk (bus factor, knowledge islands).
/// </summary>
public static class RepositoryInsightsBuilder
{
    public const int IslandMinLines = 50;
    public const double IslandShare = 0.8;

    /// <summary>Code health 1-10 from finding density, the most complex function and the longest function.</summary>
    public static double Health(double penalty, int lines, int maxComplexity, int longestFunction)
    {
        var density = penalty / Math.Max(lines / 1000.0, 0.1);
        var health = 10 - 9 * density / (density + 40);
        if (maxComplexity > 15) health -= Math.Min(2, (maxComplexity - 15) / 10.0);
        if (longestFunction > 120) health -= 0.5;
        return Math.Round(Math.Clamp(health, 1, 10), 1);
    }

    public static RepositoryInsights Build(
        IReadOnlyList<SourceFileInput> files,
        CodeAnalysisResult code,
        IReadOnlyList<InsightCommit> commits,
        IReadOnlyDictionary<string, InsightAuthor> authors,
        int top = 20)
    {
        string NameOf(string key) => authors.TryGetValue(key, out var a) ? a.Name : key;
        bool IsEmployee(string key) => authors.TryGetValue(key, out var a) && a.IsEmployee;

        var changes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var touchers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in commits)
        {
            foreach (var f in c.Files)
            {
                changes[f.Path] = changes.GetValueOrDefault(f.Path) + 1;
                if (!touchers.TryGetValue(f.Path, out var set)) touchers[f.Path] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(c.AuthorKey);
            }
        }

        var findingsByFile = code.Findings.Where(f => !f.IsPositive).GroupBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var methodsByFile = code.Methods.GroupBy(m => m.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var ownerLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var languages = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var insights = new List<FileInsight>();
        var totalLines = 0;
        foreach (var file in files)
        {
            var isTest = file.External?.IsTest ?? file.IsTest;
            var perOwner = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in file.LineAuthors)
                perOwner[r.Email] = perOwner.GetValueOrDefault(r.Email) + (r.End - r.Start + 1);
            var lines = perOwner.Values.Sum();
            if (lines == 0) continue;
            totalLines += lines;
            var language = string.IsNullOrWhiteSpace(file.External?.Language) ? file.Language : file.External!.Language;
            languages[language] = languages.GetValueOrDefault(language) + lines;
            foreach (var (k, v) in perOwner) ownerLines[k] = ownerLines.GetValueOrDefault(k) + v;
            if (isTest) continue;

            var fileFindings = findingsByFile.GetValueOrDefault(file.Path) ?? new List<Finding>();
            var methods = methodsByFile.GetValueOrDefault(file.Path) ?? new List<MethodMetric>();
            var penalty = fileFindings.Sum(f => SkillEngine.Weight(f.Severity));
            var maxCc = methods.Count == 0 ? 0 : methods.Max(m => m.Cyclomatic);
            var longest = methods.Count == 0 ? 0 : methods.Max(m => m.Lines);
            var health = Health(penalty, lines, maxCc, longest);
            var (topKey, topLines) = perOwner.OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value)).First();
            var changeCount = changes.GetValueOrDefault(file.Path);
            insights.Add(new FileInsight(file.Path, language, lines, changeCount, touchers.GetValueOrDefault(file.Path)?.Count ?? 0,
                NameOf(topKey), IsEmployee(topKey), Math.Round((double)topLines / lines, 3), fileFindings.Count, Math.Round(penalty, 1),
                maxCc, health, Math.Round(changeCount * (10.5 - health), 1)));
        }

        var owners = ownerLines.OrderByDescending(kv => kv.Value).ToList();
        int? busFactor = null;
        if (totalLines > 0)
        {
            var cumulative = 0;
            var count = 0;
            foreach (var (_, v) in owners)
            {
                cumulative += v;
                count++;
                if (cumulative * 2 > totalLines) break;
            }
            busFactor = count;
        }

        var orphanLines = owners.Where(kv => !IsEmployee(kv.Key)).Sum(kv => kv.Value);
        var productionLines = insights.Sum(i => i.Lines);
        var islands = insights.Where(i => i.Lines >= IslandMinLines && i.TopOwnerShare >= IslandShare).ToList();

        return new RepositoryInsights
        {
            TotalLines = totalLines,
            Files = files.Count,
            Languages = languages.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value),
            BusFactor = busFactor,
            TopOwners = owners.Take(8).Select(kv => new OwnerShare(NameOf(kv.Key), IsEmployee(kv.Key), kv.Value,
                Math.Round((double)kv.Value / Math.Max(1, totalLines), 3))).ToList(),
            OrphanShare = totalLines == 0 ? 0 : Math.Round((double)orphanLines / totalLines, 3),
            KnowledgeIslands = islands.Count,
            AverageHealth = productionLines == 0 ? 10 : Math.Round(insights.Sum(i => i.Health * i.Lines) / productionLines, 1),
            HealthyShare = productionLines == 0 ? 100 : (int)Math.Round(100.0 * insights.Where(i => i.Health >= 8).Sum(i => i.Lines) / productionLines),
            Hotspots = insights.Where(i => i.Changes >= 2 && i.Health < 9.5).OrderByDescending(i => i.HotspotScore).ThenBy(i => i.Health).Take(top).ToList(),
            KnowledgeRisks = islands.OrderBy(i => i.TopOwnerIsEmployee).ThenByDescending(i => i.Lines).Take(top).ToList(),
            LowestHealth = insights.Where(i => i.Health < 8).OrderBy(i => i.Health).ThenByDescending(i => i.Lines).Take(top).ToList(),
            CommitsAnalyzed = commits.Count,
        };
    }
}
