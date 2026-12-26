using Dip.Analysis;
using Xunit;

namespace Dip.Analysis.Tests;

public class AnalyzerTests
{
    private static SourceFileInput File(string path, string code, string author = "dev@x.com", bool isTest = false)
    {
        var lines = code.Split('\n').Length;
        return new SourceFileInput
        {
            Path = path,
            Content = code,
            IsTest = isTest,
            LineAuthors = new[] { new LineRange(1, lines, author) }
        };
    }

    private static CodeAnalysisResult Analyze(params SourceFileInput[] files) => new RoslynCodeAnalyzer().Analyze(files);

    [Fact]
    public void Detects_controller_using_dbcontext_and_missing_authorize()
    {
        const string code = """
            using Microsoft.AspNetCore.Mvc;
            public class OrdersController : ControllerBase
            {
                private readonly AppDbContext _db;
                public OrdersController(AppDbContext db) { _db = db; }

                [HttpGet]
                public async Task<IActionResult> Get(int id)
                {
                    var o = await _db.Orders.FindAsync(id);
                    return Ok(o);
                }
            }
            """;
        var r = Analyze(File("src/OrdersController.cs", code));
        Assert.Contains(r.Findings, f => f.RuleId == "DIP030" && f.Author == "dev@x.com");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP052");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP025");
    }

    [Fact]
    public void Detects_exception_handling_problems()
    {
        const string code = """
            public class Svc
            {
                public void A() { try { B(); } catch { } }
                public void B() { try { A(); } catch (Exception ex) { throw ex; } }
                public void C() { try { A(); } catch (Exception) { var x = 1; } }
            }
            """;
        var r = Analyze(File("src/Svc.cs", code));
        Assert.Contains(r.Findings, f => f.RuleId == "DIP010");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP012");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP011");
    }

    [Fact]
    public void Detects_security_and_async_issues()
    {
        const string code = """
            public class Repo
            {
                private const string Password = "SuperSecret123";
                public async void Fire() { await Task.Delay(1); }
                public List<User> Find(AppDbContext db, string name)
                {
                    var data = db.GetDataAsync().Result;
                    return db.Users.FromSqlRaw("SELECT * FROM Users WHERE Name = '" + name + "'").ToList();
                }
                public string Hash(byte[] b) => Convert.ToHexString(MD5.Create().ComputeHash(b));
            }
            """;
        var r = Analyze(File("src/Repo.cs", code));
        Assert.Contains(r.Findings, f => f.RuleId == "DIP050" && f.Severity == Severity.Critical);
        Assert.Contains(r.Findings, f => f.RuleId == "DIP020");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP060");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP040");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP051");
    }

    [Fact]
    public void Detects_n_plus_one_and_complexity()
    {
        const string code = """
            public class Report
            {
                public async Task Run(AppDbContext db, List<int> ids, int a, int b, int c, int d)
                {
                    foreach (var id in ids)
                    {
                        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
                        if (u != null && a > 1 || b > 2) { if (c > 3) { if (d > 4) { if (a > b) { if (b > c) { } } } } }
                        if (a == 1) { } else if (a == 2) { } else if (a == 3) { } else if (a == 4) { }
                    }
                }
            }
            """;
        var r = Analyze(File("src/Report.cs", code));
        Assert.Contains(r.Findings, f => f.RuleId == "DIP041");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP001");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP003");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP004");
    }

    [Fact]
    public void Test_methods_are_counted_and_attributed()
    {
        const string code = """
            public class SvcTests
            {
                [Fact] public void Works() { Assert.True(true); }
                [Fact] public void Empty() { var x = 1; }
            }
            """;
        var r = Analyze(File("tests/SvcTests.cs", code, "t@x.com", isTest: true));
        var p = r.Authors["t@x.com"];
        Assert.Equal(2, p.TestMethods);
        Assert.Equal(1, p.TestMethodsWithAssert);
        Assert.True(p.TestLines > 0);
        Assert.Equal(0, p.ProductionLines);
        Assert.Contains(r.Findings, f => f.RuleId == "DIP070");
    }

    [Fact]
    public void Findings_are_attributed_to_line_owner()
    {
        const string code = "public class A\n{\n    public void M() { try { } catch { } }\n}\n";
        var file = new SourceFileInput
        {
            Path = "A.cs",
            Content = code,
            LineAuthors = new[] { new LineRange(1, 2, "a@x.com"), new LineRange(3, 5, "b@x.com") }
        };
        var r = Analyze(file);
        var f = Assert.Single(r.Findings, x => x.RuleId == "DIP010");
        Assert.Equal("b@x.com", f.Author);
    }

    [Fact]
    public void Marks_findings_on_ai_lines_and_counts_ai_ownership()
    {
        const string code = "public class A\n{\n    public void M() { try { } catch { } }\n    public void N() { try { } catch { } }\n}\n";
        var file = new SourceFileInput
        {
            Path = "A.cs",
            Content = code,
            LineAuthors = new[] { new LineRange(1, 3, "dev@x.com", "aaa"), new LineRange(4, 6, "dev@x.com", "bbb") }
        };
        var r = new RoslynCodeAnalyzer().Analyze(new[] { file }, new HashSet<string> { "aaa" });
        var findings = r.Findings.Where(f => f.RuleId == "DIP010").OrderBy(f => f.Line).ToList();
        Assert.Equal(2, findings.Count);
        Assert.True(findings[0].IsAiLine);
        Assert.False(findings[1].IsAiLine);
        Assert.Equal(3, r.Authors["dev@x.com"].AiProductionLines);
        Assert.Equal(6, r.Authors["dev@x.com"].ProductionLines);
    }

    [Fact]
    public void Real_world_false_positives_are_suppressed()
    {
        const string program = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri("http://x") });
            """;
        const string svc = """
            public class CatalogService
            {
                public async Task<int> Load()
                {
                    var typeTask = GetAsync(); var itemTask = GetAsync();
                    await Task.WhenAll(typeTask, itemTask);
                    return typeTask.Result + itemTask.Result;
                }
                public void Handle() { try { Run(); } catch (Exception ex) { Handle(ex); } }
                public string Token() => new JwtSecurityTokenHandler().WriteToken(null);
            }
            public abstract class BaseApiController : ControllerBase { }
            public class Holder
            {
                private readonly A _a; private readonly B _b; private readonly C _c; private readonly D _d; private readonly E _e;
                public Holder(A a, B b, C c, D d, E e) { _a = a; _b = b; _c = c; _d = d; _e = e; }
            }
            public class Holder2
            {
                private readonly A _a; private readonly B _b; private readonly C _c; private readonly D _d; private readonly E _e;
                public Holder2(A a, B b, C c, D d, E e) { _a = a; _b = b; _c = c; _d = d; _e = e; }
            }
            """;
        var r = Analyze(File("src/Program.cs", program), File("src/CatalogService.cs", svc));
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "DIP062");
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "DIP060");
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "DIP011");
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "DIP032");
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "DIP052");
        Assert.DoesNotContain(r.Findings, f => f.RuleId == "DIP005");
    }

    [Fact]
    public void Still_detects_true_positives_outside_safe_patterns()
    {
        const string code = """
            public class HealthCheck
            {
                public async Task<bool> Check() { var c = new HttpClient(); return (await c.GetAsync("x")).IsSuccessStatusCode; }
                public int Sync() => LoadAsync().Result;
            }
            """;
        var r = Analyze(File("src/HealthCheck.cs", code));
        Assert.Contains(r.Findings, f => f.RuleId == "DIP062");
        Assert.Contains(r.Findings, f => f.RuleId == "DIP060");
    }

    [Fact]
    public void Detects_structural_duplicates()
    {
        const string body = "{ var a = 1; var b = 2; var c = a + b; Console.WriteLine(c); Console.WriteLine(a); }";
        var code = $"public class D {{ public void X() {body} public void Y() {body.Replace("1", "5")} }}";
        var r = Analyze(File("D.cs", code));
        Assert.Equal(2, r.Findings.Count(f => f.RuleId == "DIP005"));
    }
}

public class EngineTests
{
    private static AuthorCodeProfile Profile(int prodLines, params Finding[] findings)
    {
        var p = new AuthorCodeProfile("dev@x.com") { ProductionLines = prodLines, FrameworkLines = prodLines, DataLines = prodLines, Classes = 10 };
        for (var i = 0; i < 20; i++) p.Methods.Add(new MethodMetric("a.cs", "T", "M" + i, i, 10, 2, 1, "dev@x.com"));
        p.Findings.AddRange(findings);
        return p;
    }

    private static Finding F(string rule, Skill s, Severity sev) => new(rule, s, sev, "a.cs", 1, "", "", "dev@x.com");

    [Fact]
    public void Insufficient_evidence_when_too_little_code()
    {
        var results = new SkillEngine().Evaluate(Profile(50));
        Assert.All(results, r => Assert.Equal(AssessmentStatus.InsufficientEvidence, r.Status));
        Assert.All(results, r => Assert.Null(r.Score));
    }

    [Fact]
    public void More_findings_lower_the_score_and_explanation_mentions_rules()
    {
        var engine = new SkillEngine();
        var clean = engine.Evaluate(Profile(2000)).Single(r => r.Skill == Skill.Architecture);
        var dirty = engine.Evaluate(Profile(2000,
            F("DIP030", Skill.Architecture, Severity.Major), F("DIP030", Skill.Architecture, Severity.Major),
            F("DIP031", Skill.Architecture, Severity.Major), F("DIP032", Skill.Architecture, Severity.Minor)))
            .Single(r => r.Skill == Skill.Architecture);
        Assert.Equal(100, clean.Score);
        Assert.True(dirty.Score < clean.Score);
        Assert.Contains("DIP030", dirty.Explanation);
        Assert.Equal(1.0, dirty.Confidence);
    }

    [Fact]
    public void Benchmark_fit_and_recommendations()
    {
        var skills = Enum.GetValues<Skill>().Select(s => new SkillResult(s, s == Skill.Testing ? 30 : 80, 1, AssessmentStatus.Ok, "", 0, 0)).ToList();
        var bench = new BenchmarkDefinition { Name = "Senior .NET", TargetScore = 75, Weights = BenchmarkDefinition.DefaultDotNetWeights };
        var result = BenchmarkEngine.Evaluate(bench, skills);
        Assert.Equal(AssessmentStatus.Ok, result.Status);
        Assert.Equal(1.0, result.Coverage);
        Assert.Equal(94, result.Fit); // 90% * 1 + 10% * 0.4 = 0.94
        var recs = RecommendationEngine.Build(result, skills, Array.Empty<Finding>());
        var top = Assert.Single(recs);
        Assert.Equal(Skill.Testing, top.Skill);
        Assert.Equal("High", top.Priority);
    }

    [Fact]
    public void Ai_vs_human_comparison_detects_worse_ai_code()
    {
        var p = new AuthorCodeProfile("dev@x.com") { ProductionLines = 1000, AiProductionLines = 500 };
        for (var i = 0; i < 5; i++) p.Findings.Add(new Finding("DIP030", Skill.Architecture, Severity.Major, "a.cs", i, "", "", "dev@x.com", IsAiLine: true));
        p.Findings.Add(new Finding("DIP002", Skill.CodeQuality, Severity.Minor, "b.cs", 1, "", "", "dev@x.com"));
        var c = AiCodeComparison.Compare(p);
        Assert.Equal(AssessmentStatus.Ok, c.Status);
        Assert.Equal(5, c.AiFindings);
        Assert.Equal(1, c.HumanFindings);
        Assert.True(c.AiScore < c.HumanScore);
        Assert.Contains("daha sorunlu", c.Explanation);
    }

    [Fact]
    public void Ai_vs_human_comparison_needs_enough_code()
    {
        var c = AiCodeComparison.Compare(new AuthorCodeProfile("x") { ProductionLines = 30, AiProductionLines = 10 });
        Assert.Equal(AssessmentStatus.InsufficientEvidence, c.Status);
        Assert.Null(c.AiScore);
    }

    [Fact]
    public void Overall_quality_is_weighted_over_quality_skills()
    {
        var skills = new[]
        {
            new SkillResult(Skill.CodeQuality, 100, 1, AssessmentStatus.Ok, "", 0, 0),
            new SkillResult(Skill.Security, 0, 1, AssessmentStatus.Ok, "", 0, 0),
            new SkillResult(Skill.Testing, 10, 1, AssessmentStatus.Ok, "", 0, 0),
        };
        // CodeQuality (0.30) + Security (0.20) = 0.50 weight -> (0.30*100 + 0.20*0) / 0.50 = 60; Testing is ignored
        Assert.Equal(60, SkillEngine.OverallQuality(skills));
        Assert.Null(SkillEngine.OverallQuality(skills.Take(1)));
    }

    [Fact]
    public void Benchmark_requires_coverage()
    {
        var skills = new[] { new SkillResult(Skill.Language, 80, 1, AssessmentStatus.Ok, "", 0, 0) };
        var bench = new BenchmarkDefinition { Name = "Senior .NET", TargetScore = 75, Weights = BenchmarkDefinition.DefaultDotNetWeights };
        var result = BenchmarkEngine.Evaluate(bench, skills);
        Assert.Equal(AssessmentStatus.InsufficientEvidence, result.Status);
        Assert.Null(result.Fit);
    }
}

public class RuleSettingsTests
{
    [Fact]
    public void Disabled_rules_are_removed_and_severity_overridden()
    {
        var r = new CodeAnalysisResult();
        var p = r.Author("dev@x.com");
        Finding F(string rule, Severity s) => new(rule, Skill.Language, s, "a.cs", 1, "", "", "dev@x.com");
        foreach (var f in new[] { F("DIP025", Severity.Info), F("DIP010", Severity.Major), F("DIP011", Severity.Minor) })
        {
            r.Findings.Add(f);
            p.Findings.Add(f);
        }
        RuleSettingsApplier.Apply(r, new Dictionary<string, RuleOverride>
        {
            ["DIP025"] = new(false, null),
            ["DIP011"] = new(true, Severity.Critical),
        });
        Assert.Equal(new[] { "DIP010", "DIP011" }, p.Findings.Select(f => f.RuleId).ToArray());
        Assert.Equal(Severity.Critical, p.Findings.Single(f => f.RuleId == "DIP011").Severity);
        Assert.Equal(2, r.Findings.Count);
    }
}

public class MultiLanguageTests
{
    private static SourceFileInput Kotlin(ExternalFileAnalysis analysis, string aiSha = "ai1")
    {
        var content = string.Join("\n", Enumerable.Range(1, 200).Select(i => $"line {i}"));
        return new SourceFileInput
        {
            Path = "app/src/main/java/com/x/MainActivity.kt",
            Content = content,
            Language = "Kotlin",
            External = analysis,
            LineAuthors = new List<LineRange> { new(1, 150, "ayse@x.com", aiSha), new(151, 200, "mehmet@x.com", "h1") }
        };
    }

    [Fact]
    public void External_analysis_is_attributed_with_blame_ownership()
    {
        var analysis = new ExternalFileAnalysis
        {
            Language = "Kotlin", Framework = true, FrameworkName = "Android", Data = true,
            Functions = new List<ExternalFunction>
            {
                new("onCreate", "MainActivity", 10, 90, 14, 3, 1, false, false),
                new("helper", "MainActivity", 160, 170, 2, 1, 0, false, false),
            },
            Classes = new List<ExternalClass> { new("MainActivity", 5, 200, 2) },
            Findings = new List<ExternalFinding>
            {
                new("DIP131", "Framework", "Major", 20, "GlobalScope", "GlobalScope.launch { }", false),
                new("DIP001", "CodeQuality", "Minor", 10, "complexity", "fun onCreate()", false),
                new("DIP102", "Language", "Minor", 160, "!!", "x!!", false),
                new("DIP139", "Framework", "Info", 165, "scope", "viewModelScope", true),
            }
        };
        var result = new MultiLanguageAnalyzer().Analyze(new[] { Kotlin(analysis) }, new HashSet<string> { "ai1" });

        var ayse = result.Authors["ayse@x.com"];
        Assert.Equal(150, ayse.ProductionLines);
        Assert.Equal(150, ayse.Languages["Kotlin"]);
        Assert.Equal(150, ayse.Frameworks["Android"]);
        Assert.Equal(150, ayse.DataLines);
        Assert.Equal(150, ayse.AiProductionLines);
        Assert.Equal(1, ayse.Classes);
        Assert.Single(ayse.Methods);
        Assert.Contains(ayse.Findings, f => f.RuleId == "DIP131" && f.Skill == Skill.Framework && f.Severity == Severity.Major && f.IsAiLine);
        Assert.Contains(ayse.Findings, f => f.RuleId == "DIP001");

        var mehmet = result.Authors["mehmet@x.com"];
        Assert.Equal(50, mehmet.Languages["Kotlin"]);
        Assert.Contains(mehmet.Findings, f => f.RuleId == "DIP102" && !f.IsAiLine);
        Assert.Contains(mehmet.Findings, f => f.RuleId == "DIP139" && f.IsPositive);
    }

    [Fact]
    public void Skills_are_scored_for_non_csharp_code()
    {
        var functions = Enumerable.Range(0, 8).Select(i => new ExternalFunction($"f{i}", "A", 10 + i * 15, 20 + i * 15, 2, 1, 1, false, false)).ToList();
        var analysis = new ExternalFileAnalysis { Language = "Kotlin", Framework = true, FrameworkName = "Android", Functions = functions,
            Classes = new List<ExternalClass> { new("A", 1, 60, 3), new("B", 61, 120, 3), new("C", 121, 200, 2) } };
        var file = Kotlin(analysis);
        var result = new MultiLanguageAnalyzer().Analyze(new[] { file }, new HashSet<string>());
        var skills = new SkillEngine().Evaluate(result.Authors["ayse@x.com"]);
        Assert.NotNull(skills.Single(s => s.Skill == Skill.Language).Score);
        Assert.NotNull(skills.Single(s => s.Skill == Skill.Framework).Score);
        Assert.Equal(AssessmentStatus.InsufficientEvidence, skills.Single(s => s.Skill == Skill.DataAccess).Status);
    }

    [Fact]
    public void Legacy_skill_names_are_understood()
    {
        Assert.True(SkillNames.TryParse("CSharp", out var a) && a == Skill.Language);
        Assert.True(SkillNames.TryParse("EfCoreSql", out var b) && b == Skill.DataAccess);
        Assert.True(SkillNames.TryParse("security", out var c) && c == Skill.Security);
        Assert.Equal("Framework / Platform", SkillNames.Label("AspNetCore"));
    }

    [Fact]
    public void Every_rule_has_title_and_languages()
    {
        Assert.All(RuleCatalog.Rules.Values, r => Assert.False(string.IsNullOrWhiteSpace(r.Title) || string.IsNullOrWhiteSpace(r.Languages)));
        Assert.True(RuleCatalog.IsSourceFile("app/Main.kt") && RuleCatalog.IsSourceFile("x.py") && !RuleCatalog.IsSourceFile("README.md"));
    }
}

public class RepositoryInsightsTests
{
    private static SourceFileInput F(string path, params (int Start, int End, string Owner)[] owners) => new()
    {
        Path = path,
        Content = string.Join("\n", Enumerable.Range(1, owners.Max(o => o.End)).Select(i => $"l{i}")),
        Language = "Kotlin",
        LineAuthors = owners.Select(o => new LineRange(o.Start, o.End, o.Owner)).ToList()
    };

    [Fact]
    public void Health_drops_with_finding_density_and_complexity()
    {
        Assert.Equal(10, RepositoryInsightsBuilder.Health(0, 400, 5, 30));
        var sick = RepositoryInsightsBuilder.Health(40, 400, 30, 150);
        Assert.InRange(sick, 1, 4);
        Assert.True(RepositoryInsightsBuilder.Health(3, 400, 5, 30) > RepositoryInsightsBuilder.Health(12, 400, 5, 30));
    }

    [Fact]
    public void Hotspots_bus_factor_and_knowledge_islands()
    {
        var files = new[]
        {
            F("app/Big.kt", (1, 300, "employee:1")),                          // island, changed often, unhealthy
            F("app/Shared.kt", (1, 60, "employee:1"), (61, 120, "employee:2")),
            F("app/Legacy.kt", (1, 100, "gone@old.dev")),                     // orphan island
        };
        var code = new CodeAnalysisResult();
        for (var i = 0; i < 6; i++)
            code.Findings.Add(new Finding("DIP041", Skill.DataAccess, Severity.Major, "app/Big.kt", 10 + i, "", "", "employee:1"));
        code.Methods.Add(new MethodMetric("app/Big.kt", "Big", "run", 5, 140, 25, 5, "employee:1"));
        var commits = Enumerable.Range(0, 5).Select(i => new InsightCommit(DateTime.UtcNow, "employee:1",
                new[] { new InsightFileChange("app/Big.kt", 10, 2) }))
            .Append(new InsightCommit(DateTime.UtcNow, "employee:2", new[] { new InsightFileChange("app/Shared.kt", 5, 0), new InsightFileChange("app/Big.kt", 1, 1) }))
            .ToList();
        var authors = new Dictionary<string, InsightAuthor>
        {
            ["employee:1"] = new("employee:1", "Elif", true),
            ["employee:2"] = new("employee:2", "Mert", true),
            ["gone@old.dev"] = new("gone@old.dev", "Eski Geliştirici", false),
        };

        var r = RepositoryInsightsBuilder.Build(files, code, commits, authors);

        Assert.Equal(520, r.TotalLines);
        Assert.Equal(1, r.BusFactor);                      // Elif owns 360/520 lines
        Assert.Equal(2, r.KnowledgeIslands);                // Big.kt (Elif) and Legacy.kt (orphan)
        Assert.Equal(Math.Round(100.0 / 520, 3), r.OrphanShare);
        var hot = Assert.Single(r.Hotspots.Where(h => h.Path == "app/Big.kt"));
        Assert.Equal(6, hot.Changes);
        Assert.Equal(2, hot.Authors);
        Assert.True(hot.Health < 8);
        Assert.Equal("app/Big.kt", r.Hotspots[0].Path);
        Assert.False(r.KnowledgeRisks[0].TopOwnerIsEmployee); // orphaned code is listed first
        Assert.Equal(520, r.Languages["Kotlin"]);
    }
}
