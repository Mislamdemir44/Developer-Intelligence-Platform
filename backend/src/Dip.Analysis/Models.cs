namespace Dip.Analysis;

/// <summary>
/// Technical skill areas measured by the platform (see benchmark weights). They are language independent:
/// <see cref="Language"/> is mastery of the programming language used (C#, Java, Kotlin, Python, TypeScript ...),
/// <see cref="Framework"/> the application framework / platform (ASP.NET Core, Spring, Android, Django, React ...),
/// <see cref="DataAccess"/> databases and ORMs (EF Core, JPA/Room, SQLAlchemy, Prisma, raw SQL ...).
/// </summary>
public enum Skill
{
    Language,
    Framework,
    Architecture,
    DataAccess,
    Testing,
    Security,
    Performance,
    CodeQuality
}

public static class SkillNames
{
    /// <summary>Names used before skills became language independent (stored data, old benchmark JSON).</summary>
    public static readonly IReadOnlyDictionary<string, Skill> Legacy = new Dictionary<string, Skill>(StringComparer.OrdinalIgnoreCase)
    {
        ["CSharp"] = Skill.Language,
        ["AspNetCore"] = Skill.Framework,
        ["EfCoreSql"] = Skill.DataAccess,
    };

    public static bool TryParse(string? name, out Skill skill)
    {
        if (name != null && Legacy.TryGetValue(name, out skill)) return true;
        return Enum.TryParse(name, true, out skill);
    }

    public static string Label(Skill skill) => skill switch
    {
        Skill.Language => "Dil Hakimiyeti",
        Skill.Framework => "Framework / Platform",
        Skill.DataAccess => "Veri Erişimi / SQL",
        Skill.CodeQuality => "Kod Kalitesi",
        Skill.Architecture => "Mimari",
        Skill.Testing => "Test",
        Skill.Security => "Güvenlik",
        Skill.Performance => "Performans",
        _ => skill.ToString()
    };

    public static string Label(string skill) => TryParse(skill, out var s) ? Label(s) : skill;
}

public enum Severity
{
    Info = 0,
    Minor = 1,
    Major = 2,
    Critical = 3
}

public static class AssessmentStatus
{
    public const string Ok = "OK";
    public const string InsufficientEvidence = "INSUFFICIENT_EVIDENCE";
}

/// <summary>A contiguous block of lines last modified by one author (from git blame).</summary>
public sealed record LineRange(int Start, int End, string Email, string? Sha = null);

public sealed class SourceFileInput
{
    public string Path { get; init; } = "";
    public string Content { get; init; } = "";
    public bool IsTest { get; init; }
    /// <summary>Display name of the language (C#, Java, Kotlin, Python ...).</summary>
    public string Language { get; init; } = "C#";
    /// <summary>Static analysis produced by the analysis service for non-C# files; null for C# (analysed with Roslyn).</summary>
    public ExternalFileAnalysis? External { get; init; }
    public IReadOnlyList<LineRange> LineAuthors { get; init; } = Array.Empty<LineRange>();

    public LineRange? RangeAt(int line)
    {
        foreach (var r in LineAuthors)
        {
            if (line >= r.Start && line <= r.End) return r;
        }
        return null;
    }

    public string? AuthorAt(int line)
    {
        foreach (var r in LineAuthors)
        {
            if (line >= r.Start && line <= r.End) return r.Email;
        }
        return null;
    }

    /// <summary>Author owning most of the lines in [start, end].</summary>
    public string? MajorityAuthor(int start, int end)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in LineAuthors)
        {
            var s = Math.Max(start, r.Start);
            var e = Math.Min(end, r.End);
            if (e < s) continue;
            counts[r.Email] = counts.GetValueOrDefault(r.Email) + (e - s + 1);
        }
        return counts.Count == 0 ? null : counts.OrderByDescending(kv => kv.Value).First().Key;
    }
}

/// <summary>One piece of evidence: a problem (IsPositive = false) or a good practice (IsPositive = true).</summary>
public sealed record Finding(
    string RuleId,
    Skill Skill,
    Severity Severity,
    string FilePath,
    int Line,
    string Message,
    string Snippet,
    string? Author,
    bool IsPositive = false,
    bool IsAiLine = false);

public sealed record MethodMetric(
    string FilePath,
    string TypeName,
    string Name,
    int Line,
    int Lines,
    int Cyclomatic,
    int MaxNesting,
    string? Author);

/// <summary>Everything the code analyzer learned about a single author.</summary>
public sealed class AuthorCodeProfile
{
    public AuthorCodeProfile(string email) => Email = email;

    public string Email { get; }
    public int ProductionLines { get; set; }
    public int TestLines { get; set; }
    /// <summary>Production lines in files that use an application framework (ASP.NET Core, Spring, Android, Django, React ...).</summary>
    public int FrameworkLines { get; set; }
    /// <summary>Production lines in files that access a database (EF Core, JPA, Room, SQLAlchemy, Prisma, SQL ...).</summary>
    public int DataLines { get; set; }
    /// <summary>Owned production lines per language.</summary>
    public Dictionary<string, int> Languages { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Owned production lines per detected framework / platform (ASP.NET Core, Spring, Android, React ...).</summary>
    public Dictionary<string, int> Frameworks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Classes { get; set; }
    public int TestMethods { get; set; }
    public int TestMethodsWithAssert { get; set; }
    /// <summary>Lines (production + test) whose last change comes from an AI-assisted commit.</summary>
    public int AiLines { get; set; }
    /// <summary>Production lines whose last change comes from an AI-assisted commit.</summary>
    public int AiProductionLines { get; set; }
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<MethodMetric> Methods { get; } = new();
    public List<Finding> Findings { get; } = new();
}

public sealed class CodeAnalysisResult
{
    public Dictionary<string, AuthorCodeProfile> Authors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Finding> Findings { get; } = new();
    public List<MethodMetric> Methods { get; } = new();
    public int FilesAnalyzed { get; set; }
    public int TotalLines { get; set; }

    public AuthorCodeProfile Author(string email)
    {
        if (!Authors.TryGetValue(email, out var p))
        {
            p = new AuthorCodeProfile(email);
            Authors[email] = p;
        }
        return p;
    }
}

/// <summary>How much one rule contributed to a skill's penalty.</summary>
public sealed record PenaltyItem(string RuleId, string Title, Severity Severity, int Count, double Penalty);

public sealed record SkillResult(
    Skill Skill,
    int? Score,
    double Confidence,
    string Status,
    string Explanation,
    int FindingCount,
    int PositiveCount,
    IReadOnlyList<PenaltyItem>? Breakdown = null,
    int OpportunityLines = 0,
    double? Density = null,
    double Bonus = 0);

// ---- analysis results produced by the Python analysis service for non-C# languages --------------------

public sealed class ExternalFileAnalysis
{
    public string Language { get; init; } = "";
    public bool IsTest { get; init; }
    public bool Framework { get; init; }
    public string FrameworkName { get; init; } = "";
    public bool Data { get; init; }
    public IReadOnlyList<ExternalFunction> Functions { get; init; } = Array.Empty<ExternalFunction>();
    public IReadOnlyList<ExternalClass> Classes { get; init; } = Array.Empty<ExternalClass>();
    public IReadOnlyList<ExternalFinding> Findings { get; init; } = Array.Empty<ExternalFinding>();
}

public sealed record ExternalFunction(string Name, string Type, int Line, int End, int Cyclomatic, int Nesting, int Params,
    bool IsTest, bool HasAssert);

public sealed record ExternalClass(string Name, int Line, int End, int Methods);

public sealed record ExternalFinding(string Rule, string Skill, string Severity, int Line, string Message, string Snippet, bool Positive);
