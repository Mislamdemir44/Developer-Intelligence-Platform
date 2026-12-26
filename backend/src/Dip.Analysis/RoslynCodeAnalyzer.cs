using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Dip.Analysis;

/// <summary>
/// Syntax-level static analysis of C# sources with Roslyn. Produces objective signals (findings, metrics) and
/// attributes each of them to the author that owns the relevant line (git blame).
/// The analysis is intentionally syntax-only so it works on any repository without restoring/compiling it.
/// </summary>
public sealed class RoslynCodeAnalyzer
{
    private static readonly Regex SecretName = new(
        "(password|passwd|pwd|secret|apikey|api_key|accesskey|access_key|privatekey|private_key|connectionstring|clientsecret|token)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ConnStringWithPassword = new(
        @"(Password|Pwd)\s*=\s*[^;{\s]{3,}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> RawSqlMethods = new(StringComparer.Ordinal)
    {
        "FromSqlRaw", "ExecuteSqlRaw", "ExecuteSqlRawAsync", "SqlQueryRaw"
    };

    private static readonly HashSet<string> SqlCommandTypes = new(StringComparer.Ordinal)
    {
        "SqlCommand", "NpgsqlCommand", "MySqlCommand", "SqliteCommand", "OracleCommand"
    };

    private static readonly HashSet<string> DbCallsInLoop = new(StringComparer.Ordinal)
    {
        "ToListAsync", "ToArrayAsync", "FirstOrDefaultAsync", "FirstAsync", "SingleOrDefaultAsync", "SingleAsync",
        "AnyAsync", "CountAsync", "FindAsync", "Find", "SaveChanges", "SaveChangesAsync", "ExecuteSqlRawAsync",
        "ExecuteSqlInterpolatedAsync", "ExecuteUpdateAsync", "ExecuteDeleteAsync"
    };

    private static readonly HashSet<string> LinqAfterMaterialize = new(StringComparer.Ordinal)
    {
        "Where", "Select", "First", "FirstOrDefault", "Single", "SingleOrDefault", "Count", "Any", "OrderBy",
        "OrderByDescending", "Take", "Skip", "Sum"
    };

    private static readonly HashSet<string> WeakCrypto = new(StringComparer.Ordinal)
    {
        "MD5", "SHA1", "DES", "TripleDES", "RC2", "MD5CryptoServiceProvider", "SHA1Managed",
        "SHA1CryptoServiceProvider", "DESCryptoServiceProvider", "RC2CryptoServiceProvider"
    };

    private static readonly HashSet<string> TestAttributes = new(StringComparer.Ordinal)
    {
        "Fact", "Theory", "Test", "TestMethod", "TestCase", "TestCaseSource", "DataTestMethod"
    };

    private static readonly Regex DependencySuffix = new(
        "(Service|Repository|Manager|Provider|Gateway|Client)$", RegexOptions.Compiled);

    public int ComplexityWarn { get; init; } = 10;
    public int ComplexityMajor { get; init; } = 20;
    public int LongMethodWarn { get; init; } = 60;
    public int LongMethodMajor { get; init; } = 120;
    public int MaxParameters { get; init; } = 5;
    public int MaxNesting { get; init; } = 4;
    public int GodClassLines { get; init; } = 500;
    public int GodClassMethods { get; init; } = 25;
    public int DuplicateMinStatements { get; init; } = 5;

    private ISet<string> _aiCommits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <param name="files">Sources with blame information.</param>
    /// <param name="aiCommits">SHAs of AI-assisted commits; lines last changed by them are marked as AI lines.</param>
    public CodeAnalysisResult Analyze(IEnumerable<SourceFileInput> files, ISet<string>? aiCommits = null)
    {
        _aiCommits = aiCommits ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new CodeAnalysisResult();
        var duplicates = new Dictionary<string, List<(SourceFileInput File, MethodMetric Method)>>();

        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file.Content)) continue;
            AnalyzeFile(file, result, duplicates);
        }

        // Structural duplicates across the whole repository.
        foreach (var group in duplicates.Values.Where(g => g.Count > 1))
        {
            for (var i = 0; i < group.Count; i++)
            {
                var (file, method) = group[i];
                var other = group[i == 0 ? 1 : 0];
                Add(result, new Finding("DIP005", Skill.CodeQuality, Severity.Minor, file.Path, method.Line,
                    $"'{method.TypeName}.{method.Name}' gövdesi {other.File.Path}:{other.Method.Line} ('{other.Method.Name}') ile yapısal olarak aynı ({group.Count} kopya).",
                    $"{method.TypeName}.{method.Name}", method.Author, IsAiLine: IsAi(file, method.Line)));
            }
        }

        return result;
    }

    private void AnalyzeFile(SourceFileInput file, CodeAnalysisResult result,
        Dictionary<string, List<(SourceFileInput, MethodMetric)>> duplicates)
    {
        var tree = CSharpSyntaxTree.ParseText(file.Content, path: file.Path);
        var root = tree.GetCompilationUnitRoot();
        var text = file.Content;
        var lineCount = text.Split('\n').Length;

        var isTestFile = file.IsTest || text.Contains("[Fact") || text.Contains("[Theory") ||
                         text.Contains("[Test") || text.Contains("[TestMethod");
        var isAspNet = text.Contains("Microsoft.AspNetCore") || text.Contains("ControllerBase") ||
                       text.Contains("WebApplication") || text.Contains("[Http");
        var isEf = text.Contains("DbContext") || text.Contains("DbSet<") || text.Contains("IQueryable") ||
                   text.Contains("EntityFrameworkCore") || text.Contains("FromSql") || text.Contains("SqlCommand");
        var fileName = System.IO.Path.GetFileName(file.Path);
        var isCompositionRoot = fileName.Equals("Program.cs", StringComparison.OrdinalIgnoreCase) ||
                                fileName.Equals("Startup.cs", StringComparison.OrdinalIgnoreCase);

        result.FilesAnalyzed++;
        result.TotalLines += lineCount;

        // --- line ownership --------------------------------------------------------------------
        foreach (var r in file.LineAuthors)
        {
            var p = result.Author(r.Email);
            var n = r.End - r.Start + 1;
            if (isTestFile) p.TestLines += n;
            else
            {
                p.ProductionLines += n;
                p.Languages["C#"] = p.Languages.GetValueOrDefault("C#") + n;
            }
            if (r.Sha != null && _aiCommits.Contains(r.Sha))
            {
                p.AiLines += n;
                if (!isTestFile) p.AiProductionLines += n;
            }
            if (isAspNet && !isTestFile)
            {
                p.FrameworkLines += n;
                p.Frameworks["ASP.NET Core"] = p.Frameworks.GetValueOrDefault("ASP.NET Core") + n;
            }
            if (isEf && !isTestFile) p.DataLines += n;
            p.Files.Add(file.Path);
        }

        // --- types -----------------------------------------------------------------------------
        foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            var typeLine = LineOf(type);
            var typeEnd = EndLineOf(type);
            var typeAuthor = file.MajorityAuthor(typeLine, typeEnd);
            if (typeAuthor != null && !isTestFile) result.Author(typeAuthor).Classes++;

            if (char.IsLower(type.Identifier.ValueText.FirstOrDefault()))
            {
                Add(result, F("DIP007", Skill.CodeQuality, Severity.Info, file, type.Identifier.GetLocation(),
                    $"Tip adı PascalCase değil: '{type.Identifier.ValueText}'.", type.Identifier.ValueText,
                    file.AuthorAt(typeLine)));
            }

            var methodCount = type.Members.OfType<MethodDeclarationSyntax>().Count();
            if (!isTestFile && (typeEnd - typeLine + 1 > GodClassLines || methodCount > GodClassMethods))
            {
                Add(result, F("DIP033", Skill.Architecture, Severity.Major, file, type.Identifier.GetLocation(),
                    $"'{type.Identifier.ValueText}' {typeEnd - typeLine + 1} satır ve {methodCount} metot içeriyor.",
                    type.Identifier.ValueText, typeAuthor));
            }

            if (type is ClassDeclarationSyntax cls)
            {
                AnalyzeClass(cls, file, result, isTestFile);
            }
        }

        // --- methods ---------------------------------------------------------------------------
        foreach (var m in root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
        {
            AnalyzeMethod(m, file, result, duplicates, isTestFile);
        }

        // --- statements & expressions ---------------------------------------------------------
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case CatchClauseSyntax c:
                    AnalyzeCatch(c, file, result);
                    break;
                case ThrowStatementSyntax t:
                    AnalyzeThrow(t, file, result);
                    break;
                case InvocationExpressionSyntax inv:
                    AnalyzeInvocation(inv, file, result, isEf, isCompositionRoot, isTestFile);
                    break;
                case ObjectCreationExpressionSyntax oc:
                    AnalyzeObjectCreation(oc, file, result, isCompositionRoot, isTestFile);
                    break;
                case MemberAccessExpressionSyntax ma:
                    AnalyzeMemberAccess(ma, file, result);
                    break;
                case AssignmentExpressionSyntax asg:
                    AnalyzeAssignment(asg, file, result, isTestFile);
                    break;
                case VariableDeclaratorSyntax v when !isTestFile:
                    CheckSecret(v.Identifier.ValueText, v.Initializer?.Value, v, file, result);
                    break;
                case PropertyDeclarationSyntax prop when !isTestFile:
                    CheckSecret(prop.Identifier.ValueText, prop.Initializer?.Value, prop, file, result);
                    break;
                case FieldDeclarationSyntax fd when !isTestFile:
                    if (fd.Modifiers.Any(SyntaxKind.StaticKeyword) && !fd.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) &&
                        !fd.Modifiers.Any(SyntaxKind.ConstKeyword))
                    {
                        Add(result, F("DIP034", Skill.Architecture, Severity.Minor, file, fd.GetLocation(),
                            "Statik ve readonly olmayan alan: paylaşılan değiştirilebilir durum thread-safety ve test edilebilirlik riskidir.",
                            Trim(fd.ToString())));
                    }
                    break;
            }
        }
    }

    // ================================================================================================
    private void AnalyzeClass(ClassDeclarationSyntax cls, SourceFileInput file, CodeAnalysisResult result, bool isTestFile)
    {
        if (isTestFile) return;
        var name = cls.Identifier.ValueText;
        var baseTypes = cls.BaseList?.Types.Select(t => t.Type.ToString()).ToList() ?? new List<string>();
        var isController = name.EndsWith("Controller", StringComparison.Ordinal) ||
                           baseTypes.Any(b => b.EndsWith("Controller", StringComparison.Ordinal) || b.EndsWith("ControllerBase", StringComparison.Ordinal));

        var ctorParamTypes = cls.Members.OfType<ConstructorDeclarationSyntax>()
            .SelectMany(c => c.ParameterList.Parameters)
            .Select(p => p.Type?.ToString() ?? "")
            .Concat(cls.ParameterList?.Parameters.Select(p => p.Type?.ToString() ?? "") ?? Enumerable.Empty<string>()) // primary ctor
            .ToList();
        var fieldTypes = cls.Members.OfType<FieldDeclarationSyntax>().Select(f => f.Declaration.Type.ToString()).ToList();

        var abstractions = ctorParamTypes.Count(t => Regex.IsMatch(t, "^I[A-Z]"));
        if (abstractions > 0)
        {
            Add(result, F("DIP035", Skill.Architecture, Severity.Info, file, cls.Identifier.GetLocation(),
                $"'{name}' {abstractions} bağımlılığı interface üzerinden constructor injection ile alıyor.", name,
                null, positive: true));
        }

        if (!isController) return;

        var dbType = ctorParamTypes.Concat(fieldTypes).FirstOrDefault(t =>
            t.EndsWith("DbContext", StringComparison.Ordinal) || t.EndsWith("DataContext", StringComparison.Ordinal));
        if (dbType != null)
        {
            Add(result, F("DIP030", Skill.Architecture, Severity.Major, file, cls.Identifier.GetLocation(),
                $"'{name}' controller'ı '{dbType}' bağımlılığını doğrudan kullanıyor; veri erişimi ve iş mantığı HTTP katmanına sızmış.",
                name));
        }

        var attrs = AttributeNames(cls.AttributeLists);
        var hasActions = cls.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Modifiers.Any(SyntaxKind.PublicKeyword));
        var isAbstract = cls.Modifiers.Any(SyntaxKind.AbstractKeyword) || !hasActions; // base controllers expose no endpoints
        var methodAttrs = cls.Members.OfType<MethodDeclarationSyntax>().SelectMany(m => AttributeNames(m.AttributeLists));
        if (!isAbstract && !attrs.Any(a => a is "Authorize" or "AllowAnonymous") && !methodAttrs.Any(a => a is "Authorize"))
        {
            Add(result, F("DIP052", Skill.Security, Severity.Minor, file, cls.Identifier.GetLocation(),
                $"'{name}' için [Authorize] veya [AllowAnonymous] tanımlı değil; erişim politikası açık değil.", name));
        }

        foreach (var m in cls.Members.OfType<MethodDeclarationSyntax>())
        {
            if (!m.Modifiers.Any(SyntaxKind.PublicKeyword)) continue;
            var start = LineOf(m);
            var end = EndLineOf(m);
            var cc = Cyclomatic(m);
            if (end - start + 1 > 30 || cc > 6)
            {
                Add(result, F("DIP031", Skill.Architecture, Severity.Major, file, m.Identifier.GetLocation(),
                    $"'{name}.{m.Identifier.ValueText}' action'ı {end - start + 1} satır, complexity {cc}: controller içinde iş mantığı var.",
                    $"{name}.{m.Identifier.ValueText}", file.MajorityAuthor(start, end)));
            }

            if (m.Modifiers.Any(SyntaxKind.AsyncKeyword))
            {
                var hasCt = m.ParameterList.Parameters.Any(p => (p.Type?.ToString() ?? "").Contains("CancellationToken"));
                if (hasCt)
                    Add(result, F("DIP091", Skill.Framework, Severity.Info, file, m.Identifier.GetLocation(),
                        "Async action CancellationToken kabul ediyor.", m.Identifier.ValueText, file.MajorityAuthor(start, end), positive: true));
                else
                    Add(result, F("DIP025", Skill.Framework, Severity.Info, file, m.Identifier.GetLocation(),
                        $"Async action '{m.Identifier.ValueText}' CancellationToken almıyor; iptal edilen istekler sunucuda çalışmaya devam eder.",
                        m.Identifier.ValueText, file.MajorityAuthor(start, end)));
            }
        }
    }

    private void AnalyzeMethod(BaseMethodDeclarationSyntax m, SourceFileInput file, CodeAnalysisResult result,
        Dictionary<string, List<(SourceFileInput, MethodMetric)>> duplicates, bool isTestFile)
    {
        var start = LineOf(m);
        var end = EndLineOf(m);
        var author = file.MajorityAuthor(start, end);
        var typeName = (m.Parent as BaseTypeDeclarationSyntax)?.Identifier.ValueText ?? "?";
        var (name, nameLocation) = m switch
        {
            MethodDeclarationSyntax md => (md.Identifier.ValueText, md.Identifier.GetLocation()),
            ConstructorDeclarationSyntax cd => (cd.Identifier.ValueText + ".ctor", cd.Identifier.GetLocation()),
            _ => (m.Kind().ToString(), m.GetLocation())
        };
        var cc = Cyclomatic(m);
        var nesting = MaxNestingDepth(m);
        var metric = new MethodMetric(file.Path, typeName, name, start, end - start + 1, cc, nesting, author);
        result.Methods.Add(metric);
        if (author != null) result.Author(author).Methods.Add(metric);

        var attrs = AttributeNames(m.AttributeLists).ToList();
        var isTestMethod = attrs.Any(a => TestAttributes.Contains(a));
        if (isTestMethod)
        {
            var body = m.Body?.ToString() ?? m.ExpressionBody?.ToString() ?? "";
            var hasAssert = Regex.IsMatch(body, @"\bAssert\.|\.Should\(|\.Verify\(|\bExpect\(|\.Received\(|Assert\(");
            if (author != null)
            {
                var p = result.Author(author);
                p.TestMethods++;
                if (hasAssert) p.TestMethodsWithAssert++;
            }
            if (hasAssert)
                Add(result, F("DIP071", Skill.Testing, Severity.Info, file, nameLocation, $"Test '{name}' davranışı assertion ile doğruluyor.",
                    name, author, positive: true));
            else
                Add(result, F("DIP070", Skill.Testing, Severity.Minor, file, nameLocation, $"Test '{name}' hiçbir assertion içermiyor.",
                    name, author));
            return; // metric rules below are not applied to test methods
        }

        if (isTestFile) return;

        if (m is MethodDeclarationSyntax method && char.IsLower(method.Identifier.ValueText.FirstOrDefault()) &&
            method.Modifiers.Any(SyntaxKind.PublicKeyword))
        {
            Add(result, F("DIP007", Skill.CodeQuality, Severity.Info, file, nameLocation,
                $"Public metot adı PascalCase değil: '{name}'.", name, author));
        }

        if (cc > ComplexityWarn)
            Add(result, F("DIP001", Skill.CodeQuality, cc > ComplexityMajor ? Severity.Major : Severity.Minor, file, nameLocation,
                $"'{typeName}.{name}' cyclomatic complexity = {cc} (eşik {ComplexityWarn}).", $"{typeName}.{name}", author));

        var lines = end - start + 1;
        if (lines > LongMethodWarn)
            Add(result, F("DIP002", Skill.CodeQuality, lines > LongMethodMajor ? Severity.Major : Severity.Minor, file, nameLocation,
                $"'{typeName}.{name}' {lines} satır (eşik {LongMethodWarn}).", $"{typeName}.{name}", author));

        if (m.ParameterList.Parameters.Count > MaxParameters)
            Add(result, F("DIP003", Skill.CodeQuality, Severity.Minor, file, nameLocation,
                $"'{typeName}.{name}' {m.ParameterList.Parameters.Count} parametre alıyor (eşik {MaxParameters}).", $"{typeName}.{name}", author));

        if (nesting > MaxNesting)
            Add(result, F("DIP004", Skill.CodeQuality, Severity.Minor, file, nameLocation,
                $"'{typeName}.{name}' iç içe blok derinliği {nesting} (eşik {MaxNesting}).", $"{typeName}.{name}", author));

        if (m is MethodDeclarationSyntax md2 && md2.Modifiers.Any(SyntaxKind.AsyncKeyword))
        {
            var isVoid = md2.ReturnType is PredefinedTypeSyntax pt && pt.Keyword.IsKind(SyntaxKind.VoidKeyword);
            var isEventHandler = md2.ParameterList.Parameters.Count == 2 &&
                                 (md2.ParameterList.Parameters[1].Type?.ToString() ?? "").EndsWith("EventArgs", StringComparison.Ordinal);
            if (isVoid && !isEventHandler)
                Add(result, F("DIP020", Skill.Language, Severity.Major, file, nameLocation,
                    $"'{name}' async void: exception'lar yakalanamaz ve çağıran taraf bekleyemez.", name, author));

            var hasAwait = md2.DescendantNodes().OfType<AwaitExpressionSyntax>().Any() ||
                           md2.DescendantNodes().OfType<ForEachStatementSyntax>().Any(f => f.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)) ||
                           md2.DescendantNodes().OfType<UsingStatementSyntax>().Any(u => u.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)) ||
                           md2.DescendantNodes().OfType<LocalDeclarationStatementSyntax>().Any(l => l.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword));
            if (!hasAwait)
                Add(result, F("DIP021", Skill.Language, Severity.Minor, file, nameLocation,
                    $"'{name}' async olarak işaretli fakat await içermiyor.", name, author));

            if (md2.ParameterList.Parameters.Any(p => (p.Type?.ToString() ?? "").Contains("CancellationToken")))
                Add(result, F("DIP090", Skill.Language, Severity.Info, file, nameLocation,
                    $"'{name}' iptal (CancellationToken) desteği sunuyor.", name, author, positive: true));
        }

        // duplicate detection on normalized token stream
        SyntaxNode? bodyNode = m.Body ?? (SyntaxNode?)m.ExpressionBody;
        var statementCount = m.Body?.DescendantNodes().OfType<StatementSyntax>().Count() ?? 0;
        var onlyAssignments = m.Body != null && m.Body.Statements.All(st =>
            st is ExpressionStatementSyntax es && es.Expression is AssignmentExpressionSyntax);
        if (bodyNode != null && statementCount >= DuplicateMinStatements && m is not ConstructorDeclarationSyntax && !onlyAssignments)
        {
            var hash = NormalizedHash(bodyNode);
            if (!duplicates.TryGetValue(hash, out var list))
            {
                list = new List<(SourceFileInput, MethodMetric)>();
                duplicates[hash] = list;
            }
            list.Add((file, metric));
        }
    }

    private void AnalyzeCatch(CatchClauseSyntax c, SourceFileInput file, CodeAnalysisResult result)
    {
        if (c.Block.Statements.Count == 0)
        {
            Add(result, F("DIP010", Skill.Language, Severity.Major, file, c.CatchKeyword.GetLocation(),
                "Boş catch bloğu: hata sessizce yutuluyor.", Trim(c.ToString())));
            return;
        }

        var typeName = c.Declaration?.Type.ToString();
        var isGeneral = typeName is null or "Exception" or "System.Exception";
        if (!isGeneral || c.Filter != null) return;
        var rethrows = c.Block.DescendantNodes().Any(n => n is ThrowStatementSyntax or ThrowExpressionSyntax);
        var logs = c.Block.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Any(i => Regex.IsMatch(i.Expression.ToString(), "(?i)log|trace|telemetry|console\\.error"));
        var exVar = c.Declaration?.Identifier.ValueText;
        var usesException = !string.IsNullOrEmpty(exVar) && c.Block.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Any(i => i.Identifier.ValueText == exVar);
        if (!rethrows && !logs && !usesException)
        {
            Add(result, F("DIP011", Skill.Language, Severity.Minor, file, c.CatchKeyword.GetLocation(),
                "Genel Exception yakalanıyor, loglanmadan/yeniden fırlatılmadan yutuluyor.", Trim(c.ToString())));
        }
    }

    private void AnalyzeThrow(ThrowStatementSyntax t, SourceFileInput file, CodeAnalysisResult result)
    {
        if (t.Expression is not IdentifierNameSyntax id) return;
        var catchClause = t.Ancestors().OfType<CatchClauseSyntax>().FirstOrDefault();
        var caught = catchClause?.Declaration?.Identifier.ValueText;
        if (!string.IsNullOrEmpty(caught) && caught == id.Identifier.ValueText)
        {
            Add(result, F("DIP012", Skill.Language, Severity.Major, file, t.GetLocation(),
                $"'throw {caught};' orijinal stack trace'i siler; 'throw;' kullanılmalı.", Trim(t.ToString())));
        }
    }

    private void AnalyzeInvocation(InvocationExpressionSyntax inv, SourceFileInput file, CodeAnalysisResult result,
        bool isEf, bool isCompositionRoot, bool isTestFile)
    {
        var memberName = inv.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            IdentifierNameSyntax idn => idn.Identifier.ValueText,
            GenericNameSyntax gn => gn.Identifier.ValueText,
            _ => null
        };
        if (memberName == null) return;
        var args = inv.ArgumentList.Arguments;

        // SQL injection through raw SQL APIs
        if (RawSqlMethods.Contains(memberName) && args.Count > 0 && IsDynamicString(args[0].Expression))
        {
            Add(result, F("DIP040", Skill.Security, Severity.Critical, file, inv.GetLocation(),
                $"{memberName} dinamik oluşturulmuş SQL ile çağrılıyor: SQL injection riski.", Trim(inv.ToString())));
        }
        if (memberName is "FromSqlInterpolated" or "ExecuteSqlInterpolated" or "ExecuteSqlInterpolatedAsync" or "FromSql" or "SqlQuery"
            || (memberName == "AddWithValue"))
        {
            Add(result, F("DIP054", Skill.Security, Severity.Info, file, inv.GetLocation(),
                "Parametreli SQL kullanımı.", Trim(inv.ToString()), positive: true));
        }

        // Service locator
        if (!isCompositionRoot && !isTestFile && memberName is "GetService" or "GetRequiredService")
        {
            var inStaticClass = inv.Ancestors().OfType<ClassDeclarationSyntax>().Any(c => c.Modifiers.Any(SyntaxKind.StaticKeyword));
            if (!inStaticClass)
                Add(result, F("DIP026", Skill.Framework, Severity.Minor, file, inv.GetLocation(),
                    "IServiceProvider üzerinden service locator kullanımı; bağımlılıklar gizleniyor.", Trim(inv.ToString())));
        }

        // Database access inside loops (N+1)
        if (DbCallsInLoop.Contains(memberName) && IsInsideLoop(inv) && (isEf || memberName.EndsWith("Async", StringComparison.Ordinal)))
        {
            Add(result, F("DIP041", Skill.DataAccess, Severity.Major, file, inv.GetLocation(),
                $"Döngü içinde '{memberName}' çağrısı: her iterasyonda veritabanına gidiliyor (N+1).", Trim(inv.ToString())));
        }

        // Materialization before filtering (only in files that use EF)
        if (isEf && LinqAfterMaterialize.Contains(memberName) && inv.Expression is MemberAccessExpressionSyntax outer &&
            outer.Expression is InvocationExpressionSyntax innerInv && innerInv.Expression is MemberAccessExpressionSyntax innerMa &&
            innerMa.Name.Identifier.ValueText is "ToList" or "ToArray" or "AsEnumerable")
        {
            Add(result, F("DIP042", Skill.DataAccess, Severity.Minor, file, inv.GetLocation(),
                $"'{innerMa.Name.Identifier.ValueText}()' sonrası '{memberName}': filtreleme bellekte yapılıyor.", Trim(inv.ToString())));
        }

        if (isEf && memberName == "AsNoTracking")
        {
            Add(result, F("DIP043", Skill.DataAccess, Severity.Info, file, inv.GetLocation(),
                "Salt okunur sorguda AsNoTracking kullanılmış.", Trim(inv.ToString()), positive: true));
        }

        // Sync over async: .Wait() and .GetAwaiter().GetResult()
        if (memberName == "Wait" && args.Count == 0 && inv.Expression is MemberAccessExpressionSyntax waitMa && LooksLikeTask(waitMa.Expression))
        {
            Add(result, F("DIP060", Skill.Performance, Severity.Major, file, inv.GetLocation(),
                "Task üzerinde senkron .Wait() çağrısı (sync-over-async).", Trim(inv.ToString())));
        }
        if (memberName == "GetResult" && inv.Expression is MemberAccessExpressionSyntax grMa &&
            grMa.Expression is InvocationExpressionSyntax awaiterInv && awaiterInv.Expression is MemberAccessExpressionSyntax awMa &&
            awMa.Name.Identifier.ValueText == "GetAwaiter")
        {
            Add(result, F("DIP060", Skill.Performance, Severity.Major, file, inv.GetLocation(),
                ".GetAwaiter().GetResult() ile senkron bekleme (sync-over-async).", Trim(inv.ToString())));
        }

        // Weak crypto factory: MD5.Create(), SHA1.Create()
        if (memberName == "Create" && inv.Expression is MemberAccessExpressionSyntax cma && WeakCrypto.Contains(cma.Expression.ToString()))
        {
            Add(result, F("DIP051", Skill.Security, Severity.Major, file, inv.GetLocation(),
                $"Zayıf algoritma: {cma.Expression}.", Trim(inv.ToString())));
        }
        if (memberName is "HashData" && inv.Expression is MemberAccessExpressionSyntax hma && WeakCrypto.Contains(hma.Expression.ToString()))
        {
            Add(result, F("DIP051", Skill.Security, Severity.Major, file, inv.GetLocation(),
                $"Zayıf algoritma: {hma.Expression}.", Trim(inv.ToString())));
        }
    }

    private void AnalyzeObjectCreation(ObjectCreationExpressionSyntax oc, SourceFileInput file, CodeAnalysisResult result,
        bool isCompositionRoot, bool isTestFile)
    {
        var typeName = oc.Type switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            GenericNameSyntax g => g.Identifier.ValueText,
            IdentifierNameSyntax i => i.Identifier.ValueText,
            _ => oc.Type.ToString()
        };

        if (typeName == "HttpClient" && !isTestFile && !isCompositionRoot && !IsInsideDiRegistration(oc))
        {
            Add(result, F("DIP062", Skill.Framework, Severity.Major, file, oc.GetLocation(),
                "HttpClient doğrudan 'new' ile oluşturuluyor.", Trim(oc.ToString())));
            return;
        }

        if (SqlCommandTypes.Contains(typeName) && oc.ArgumentList is { Arguments.Count: > 0 } al && IsDynamicString(al.Arguments[0].Expression))
        {
            Add(result, F("DIP040", Skill.Security, Severity.Critical, file, oc.GetLocation(),
                $"{typeName} dinamik oluşturulmuş SQL metni ile oluşturuluyor: SQL injection riski.", Trim(oc.ToString())));
        }

        if (WeakCrypto.Contains(typeName))
        {
            Add(result, F("DIP051", Skill.Security, Severity.Major, file, oc.GetLocation(),
                $"Zayıf algoritma: {typeName}.", Trim(oc.ToString())));
        }

        if (!isCompositionRoot && !isTestFile && DependencySuffix.IsMatch(typeName) && typeName != "HttpClient" &&
            !typeName.StartsWith("Smtp", StringComparison.Ordinal) && !typeName.EndsWith("Exception", StringComparison.Ordinal))
        {
            var inStaticClass = oc.Ancestors().OfType<ClassDeclarationSyntax>().Any(c => c.Modifiers.Any(SyntaxKind.StaticKeyword));
            if (!inStaticClass)
                Add(result, F("DIP032", Skill.Architecture, Severity.Minor, file, oc.GetLocation(),
                    $"'{typeName}' bağımlılığı 'new' ile oluşturuluyor; soyutlama yerine somut tipe bağımlılık (Dependency Inversion ihlali).",
                    Trim(oc.ToString())));
        }
    }

    private void AnalyzeMemberAccess(MemberAccessExpressionSyntax ma, SourceFileInput file, CodeAnalysisResult result)
    {
        if (ma.Name.Identifier.ValueText != "Result") return;
        if (ma.Parent is InvocationExpressionSyntax) return; // .Result(...) is a method call, not Task.Result
        if (!LooksLikeTask(ma.Expression)) return;
        if (IsAwaitedByWhenAll(ma)) return; // task already completed: `await Task.WhenAll(t1, t2); t1.Result`
        Add(result, F("DIP060", Skill.Performance, Severity.Major, file, ma.GetLocation(),
            "Task.Result ile senkron bekleme (sync-over-async).", Trim(ma.ToString())));
    }

    private void AnalyzeAssignment(AssignmentExpressionSyntax asg, SourceFileInput file, CodeAnalysisResult result, bool isTestFile)
    {
        if (asg.IsKind(SyntaxKind.AddAssignmentExpression) && IsInsideLoop(asg) &&
            (asg.Right is InterpolatedStringExpressionSyntax ||
             (asg.Right is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) ||
             (asg.Right is BinaryExpressionSyntax b && b.IsKind(SyntaxKind.AddExpression) && ContainsStringLiteral(b))))
        {
            Add(result, F("DIP061", Skill.Performance, Severity.Minor, file, asg.GetLocation(),
                "Döngü içinde string '+=' birleştirme.", Trim(asg.ToString())));
        }

        if (asg.IsKind(SyntaxKind.SimpleAssignmentExpression))
        {
            var leftName = asg.Left switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => null
            };
            if (leftName == "CommandText" && IsDynamicString(asg.Right))
            {
                Add(result, F("DIP040", Skill.Security, Severity.Critical, file, asg.GetLocation(),
                    "CommandText dinamik oluşturulmuş SQL ile atanıyor: SQL injection riski.", Trim(asg.ToString())));
            }
            else if (!isTestFile && leftName != null)
            {
                CheckSecret(leftName, asg.Right, asg, file, result);
            }
        }
    }

    private void CheckSecret(string name, ExpressionSyntax? value, SyntaxNode node, SourceFileInput file, CodeAnalysisResult result)
    {
        if (value is not LiteralExpressionSyntax lit || !lit.IsKind(SyntaxKind.StringLiteralExpression)) return;
        var s = lit.Token.ValueText;
        var nameMatches = SecretName.IsMatch(name) && s.Length >= 6 && !s.Contains(' ') &&
                          !Regex.IsMatch(name, "(?i)(key|name|header|path|url|claim|type|field|endpoint)$");
        var looksLikeConn = ConnStringWithPassword.IsMatch(s);
        if (!nameMatches && !looksLikeConn) return;
        Add(result, F("DIP050", Skill.Security, Severity.Critical, file, node.GetLocation(),
            $"'{name}' için kod içine gömülü gizli değer tespit edildi.", $"{name} = \"***\""));
    }

    // ================================================================================================
    // helpers
    private static bool IsDynamicString(ExpressionSyntax e) =>
        e is InterpolatedStringExpressionSyntax ||
        (e is BinaryExpressionSyntax b && b.IsKind(SyntaxKind.AddExpression)) ||
        (e is InvocationExpressionSyntax i && i.Expression.ToString() is "string.Format" or "String.Format" or "string.Concat");

    private static bool ContainsStringLiteral(SyntaxNode n) =>
        n.DescendantNodesAndSelf().Any(x => x.IsKind(SyntaxKind.StringLiteralExpression) || x is InterpolatedStringExpressionSyntax);

    private static bool LooksLikeTask(ExpressionSyntax e)
    {
        if (e is InvocationExpressionSyntax inv)
        {
            var n = inv.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => ""
            };
            return n.EndsWith("Async", StringComparison.Ordinal) || n is "Run" or "WhenAll" or "WhenAny" or "StartNew";
        }
        var text = e is MemberAccessExpressionSyntax me ? me.Name.Identifier.ValueText : e.ToString();
        return text.EndsWith("Task", StringComparison.OrdinalIgnoreCase) || text.EndsWith("Async", StringComparison.Ordinal);
    }

    /// <summary>True for e.g. services.AddScoped(sp => new HttpClient { ... }) where the container owns the lifetime.</summary>
    private static bool IsInsideDiRegistration(SyntaxNode n) =>
        n.Ancestors().OfType<InvocationExpressionSyntax>().Any(i =>
            i.Expression is MemberAccessExpressionSyntax m &&
            Regex.IsMatch(m.Name.Identifier.ValueText, "^(Add(Scoped|Singleton|Transient|HttpClient)|TryAdd\\w*)$"));

    private static bool IsAwaitedByWhenAll(MemberAccessExpressionSyntax ma)
    {
        var name = ma.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
            _ => null
        };
        if (name == null) return false;
        var body = ma.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax);
        if (body == null) return false;
        var position = ma.SpanStart;
        return body.DescendantNodes().OfType<AwaitExpressionSyntax>().Any(aw =>
            aw.SpanStart < position &&
            aw.Expression.ToString().Contains("WhenAll", StringComparison.Ordinal) &&
            (aw.Expression.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == name)));
    }

    private static bool IsInsideLoop(SyntaxNode n)
    {
        foreach (var a in n.Ancestors())
        {
            if (a is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax) return true;
            if (a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax) return false;
        }
        return false;
    }

    public static int Cyclomatic(SyntaxNode method)
    {
        var cc = 1;
        foreach (var n in method.DescendantNodes())
        {
            switch (n.Kind())
            {
                case SyntaxKind.IfStatement:
                case SyntaxKind.ConditionalExpression:
                case SyntaxKind.CaseSwitchLabel:
                case SyntaxKind.CasePatternSwitchLabel:
                case SyntaxKind.SwitchExpressionArm:
                case SyntaxKind.WhileStatement:
                case SyntaxKind.ForStatement:
                case SyntaxKind.ForEachStatement:
                case SyntaxKind.DoStatement:
                case SyntaxKind.CatchClause:
                case SyntaxKind.LogicalAndExpression:
                case SyntaxKind.LogicalOrExpression:
                case SyntaxKind.CoalesceExpression:
                case SyntaxKind.ConditionalAccessExpression:
                    cc++;
                    break;
            }
        }
        return cc;
    }

    public static int MaxNestingDepth(SyntaxNode method)
    {
        var max = 0;
        foreach (var n in method.DescendantNodes().Where(IsNestingNode))
        {
            var depth = 1 + n.Ancestors().TakeWhile(a => a != method).Count(IsNestingNode);
            if (depth > max) max = depth;
        }
        return max;
    }

    private static bool IsNestingNode(SyntaxNode n) =>
        n is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or SwitchStatementSyntax
            or TryStatementSyntax or UsingStatementSyntax or LockStatementSyntax ||
        (n is IfStatementSyntax && n.Parent is not ElseClauseSyntax);

    private static string NormalizedHash(SyntaxNode body)
    {
        var sb = new StringBuilder();
        foreach (var t in body.DescendantTokens())
        {
            sb.Append(t.Kind() switch
            {
                SyntaxKind.IdentifierToken => "id",
                SyntaxKind.NumericLiteralToken => "num",
                SyntaxKind.StringLiteralToken => "str",
                SyntaxKind.CharacterLiteralToken => "chr",
                SyntaxKind.InterpolatedStringTextToken => "istr",
                _ => t.Text
            });
            sb.Append(' ');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static IEnumerable<string> AttributeNames(SyntaxList<AttributeListSyntax> lists) =>
        lists.SelectMany(l => l.Attributes).Select(a =>
        {
            var n = a.Name.ToString();
            var dot = n.LastIndexOf('.');
            if (dot >= 0) n = n[(dot + 1)..];
            return n.EndsWith("Attribute", StringComparison.Ordinal) ? n[..^"Attribute".Length] : n;
        });

    private static int LineOf(SyntaxNode n) => n.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    private static int EndLineOf(SyntaxNode n) => n.GetLocation().GetLineSpan().EndLinePosition.Line + 1;

    private static string Trim(string s)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 200 ? s[..200] + "…" : s;
    }

    private Finding F(string rule, Skill skill, Severity sev, SourceFileInput file, Location loc, string message,
        string snippet, string? author = null, bool positive = false)
    {
        var line = loc.GetLineSpan().StartLinePosition.Line + 1;
        return new Finding(rule, skill, sev, file.Path, line, message, snippet, author ?? file.AuthorAt(line), positive, IsAi(file, line));
    }

    private bool IsAi(SourceFileInput file, int line)
    {
        var sha = file.RangeAt(line)?.Sha;
        return sha != null && _aiCommits.Contains(sha);
    }

    private static void Add(CodeAnalysisResult result, Finding f)
    {
        result.Findings.Add(f);
        if (f.Author != null) result.Author(f.Author).Findings.Add(f);
    }
}
