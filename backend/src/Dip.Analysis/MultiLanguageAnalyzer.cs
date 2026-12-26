namespace Dip.Analysis;

/// <summary>
/// Entry point for code analysis of a repository snapshot in any supported language:
/// C# files are analysed here with Roslyn, every other language arrives pre-analysed from the analysis service
/// (<see cref="SourceFileInput.External"/>) and is attributed to authors with the same git-blame ownership rules.
/// </summary>
public sealed class MultiLanguageAnalyzer
{
    public CodeAnalysisResult Analyze(IEnumerable<SourceFileInput> files, ISet<string>? aiCommits = null)
    {
        var ai = aiCommits ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = files.ToList();
        var result = new RoslynCodeAnalyzer().Analyze(
            list.Where(f => f.External == null && f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)), ai);
        foreach (var f in list.Where(f => f.External != null))
        {
            ExternalAnalysisIntegrator.Integrate(result, f, ai);
        }
        return result;
    }
}

/// <summary>Maps a non-C# file analysis onto authors (line ownership, metrics, findings).</summary>
public static class ExternalAnalysisIntegrator
{
    public static void Integrate(CodeAnalysisResult result, SourceFileInput file, ISet<string> aiCommits)
    {
        var a = file.External!;
        var isTest = a.IsTest || file.IsTest;
        var language = string.IsNullOrWhiteSpace(a.Language) ? file.Language : a.Language;
        result.FilesAnalyzed++;
        result.TotalLines += file.Content.Split('\n').Length;

        bool IsAi(int line)
        {
            var sha = file.RangeAt(line)?.Sha;
            return sha != null && aiCommits.Contains(sha);
        }

        // --- line ownership -------------------------------------------------------------------------
        foreach (var r in file.LineAuthors)
        {
            var p = result.Author(r.Email);
            var n = r.End - r.Start + 1;
            if (isTest) p.TestLines += n;
            else
            {
                p.ProductionLines += n;
                p.Languages[language] = p.Languages.GetValueOrDefault(language) + n;
                if (a.Framework)
                {
                    p.FrameworkLines += n;
                    var fw = string.IsNullOrWhiteSpace(a.FrameworkName) ? language : a.FrameworkName;
                    p.Frameworks[fw] = p.Frameworks.GetValueOrDefault(fw) + n;
                }
                if (a.Data) p.DataLines += n;
            }
            if (r.Sha != null && aiCommits.Contains(r.Sha))
            {
                p.AiLines += n;
                if (!isTest) p.AiProductionLines += n;
            }
            p.Files.Add(file.Path);
        }

        // --- types and functions ----------------------------------------------------------------------
        if (!isTest)
        {
            foreach (var c in a.Classes)
            {
                var owner = file.MajorityAuthor(c.Line, Math.Max(c.Line, c.End));
                if (owner != null) result.Author(owner).Classes++;
            }
        }

        foreach (var fn in a.Functions)
        {
            var end = Math.Max(fn.Line, fn.End);
            var owner = file.MajorityAuthor(fn.Line, end);
            if (fn.IsTest)
            {
                if (owner != null)
                {
                    var p = result.Author(owner);
                    p.TestMethods++;
                    if (fn.HasAssert) p.TestMethodsWithAssert++;
                }
                continue;
            }
            if (isTest) continue;
            var metric = new MethodMetric(file.Path, fn.Type, fn.Name, fn.Line, end - fn.Line + 1, fn.Cyclomatic, fn.Nesting, owner);
            result.Methods.Add(metric);
            if (owner != null) result.Author(owner).Methods.Add(metric);
        }

        // --- findings -----------------------------------------------------------------------------------
        var functionRules = new HashSet<string> { "DIP001", "DIP002", "DIP003", "DIP004", "DIP005", "DIP031", "DIP070", "DIP071", "DIP190" };
        foreach (var x in a.Findings)
        {
            var skill = RuleCatalog.Rules.TryGetValue(x.Rule, out var info) ? info.Skill
                : SkillNames.TryParse(x.Skill, out var s) ? s : Skill.CodeQuality;
            var severity = Enum.TryParse<Severity>(x.Severity, true, out var sev) ? sev : Severity.Minor;
            string? author;
            if (functionRules.Contains(x.Rule))
            {
                // metric findings belong to whoever owns most of the function
                var fn = a.Functions.FirstOrDefault(f => f.Line == x.Line);
                author = fn != null ? file.MajorityAuthor(fn.Line, Math.Max(fn.Line, fn.End)) : file.AuthorAt(x.Line);
            }
            else
            {
                author = file.AuthorAt(x.Line);
            }
            var finding = new Finding(x.Rule, skill, severity, file.Path, x.Line, x.Message, x.Snippet ?? "", author, x.Positive, IsAi(x.Line));
            result.Findings.Add(finding);
            if (author != null) result.Author(author).Findings.Add(finding);
        }
    }
}
