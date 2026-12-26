using Microsoft.Extensions.Caching.Memory;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Dip.Analysis;
using Dip.Api.Data;

namespace Dip.Api.Services;

public sealed record CoachSection(string Title, IReadOnlyList<string> Items);
public sealed record CoachResult(string Source, IReadOnlyList<CoachSection> Sections, string? Note = null);

/// <summary>
/// Builds a personal development narrative from an assessment. Works fully offline (evidence-driven templates);
/// when Coach:AnthropicApiKey is configured the template output is rewritten by Claude into a more natural text.
/// Only rule summaries and scores are sent to the LLM — never source code.
/// </summary>
public sealed class CoachService
{
    /// <summary>Learning resources per skill and language family ("*" = any language).</summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Resources =
        new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["Language"] = new Dictionary<string, string>
            {
                ["dotnet"] = "Microsoft Learn: 'Exception handling best practices' ve 'Asynchronous programming with async/await'",
                ["jvm"] = "Kitap: Effective Java (Joshua Bloch) / Kotlin: 'Kotlin idioms' ve null safety dokümantasyonu",
                ["python"] = "Kitap: Fluent Python (Luciano Ramalho) ve PEP 8 / PEP 484 (type hints)",
                ["js"] = "TypeScript Handbook (strict mode) ve 'You Don't Know JS Yet' serisi",
                ["go"] = "Effective Go ve 'Go Code Review Comments' (hata yönetimi)",
                ["swift"] = "The Swift Programming Language — Error Handling ve Optionals bölümleri",
                ["dart"] = "Effective Dart (style, usage, design) rehberi",
                ["*"] = "Dilin resmi stil rehberi ve hata yönetimi dokümantasyonu",
            },
            ["Framework"] = new Dictionary<string, string>
            {
                ["dotnet"] = "Microsoft Learn: 'ASP.NET Core fundamentals' (DI yaşam döngüleri, middleware, IHttpClientFactory)",
                ["jvm"] = "Spring Boot referans dokümantasyonu (constructor injection) / Android: 'Guide to app architecture' ve Kotlin Coroutines on Android",
                ["python"] = "Django / FastAPI resmi eğitimleri (dependency injection, settings yönetimi)",
                ["js"] = "react.dev 'Thinking in React' ve 'You Might Not Need an Effect'; Node.js best practices (goldbergyoni)",
                ["swift"] = "Apple: SwiftUI Tutorials ve 'Concurrency' (async/await, MainActor)",
                ["dart"] = "Flutter docs: 'State management' ve 'Architecting Flutter apps'",
                ["*"] = "Kullanılan framework'ün resmi mimari rehberi",
            },
            ["Architecture"] = new Dictionary<string, string>
            {
                ["jvm"] = "Android 'Guide to app architecture' (ViewModel + Repository) / Spring katmanlı mimari örnekleri",
                ["*"] = "Kitap: Clean Architecture (Robert C. Martin) — SRP ve DIP bölümleri",
            },
            ["DataAccess"] = new Dictionary<string, string>
            {
                ["dotnet"] = "Microsoft Learn: 'EF Core performance' (tracking, projection, N+1)",
                ["jvm"] = "Vlad Mihalcea: 'High-Performance Java Persistence' (N+1, JOIN FETCH) / Room: 'Define relationships'",
                ["python"] = "Django: 'Database access optimization' (select_related / prefetch_related) / SQLAlchemy loading techniques",
                ["js"] = "Prisma / TypeORM ilişkili veri yükleme ve sorgu optimizasyonu rehberi",
                ["*"] = "use-the-index-luke.com ve ORM'in ilişkili veri yükleme dokümantasyonu",
            },
            ["Testing"] = new Dictionary<string, string>
            {
                ["dotnet"] = "xUnit + FluentAssertions; 'Integration tests in ASP.NET Core' (WebApplicationFactory)",
                ["jvm"] = "JUnit 5 + AssertJ / MockK; Android: 'Test apps on Android' rehberi",
                ["python"] = "pytest dokümantasyonu (fixtures, parametrize) ve 'Test-Driven Development with Python'",
                ["js"] = "Vitest / Jest + Testing Library; Playwright ile uçtan uca test",
                ["go"] = "Go 'testing' paketi ve table-driven test kalıbı",
                ["*"] = "Kitap: Unit Testing Principles, Practices, and Patterns (Vladimir Khorikov)",
            },
            ["Security"] = new Dictionary<string, string>
            {
                ["jvm"] = "OWASP Top 10 ve OWASP Mobile Top 10 (Android için MASVS)",
                ["*"] = "OWASP Top 10, OWASP Cheat Sheet Series (SQL injection, secrets, deserialization)",
            },
            ["Performance"] = new Dictionary<string, string>
            {
                ["dotnet"] = "Microsoft Docs: 'ASP.NET Core performance best practices' ve BenchmarkDotNet",
                ["jvm"] = "Kotlin Coroutines best practices (Dispatchers, bloklamayan kod) / JMH",
                ["python"] = "asyncio dokümantasyonu (gather, bloklayan çağrılar) ve cProfile",
                ["js"] = "Node.js 'Don't block the event loop' rehberi ve Promise.all kalıpları",
                ["*"] = "Profiler ile sıcak noktaları ölçme alıştırması",
            },
            ["CodeQuality"] = new Dictionary<string, string>
            {
                ["*"] = "Kitap: Refactoring (Martin Fowler) — Extract Method, Replace Conditional; IDE linter'larını CI'da zorunlu kılma",
            },
        };

    private static string Family(Assessment a)
    {
        var top = "";
        if (!string.IsNullOrWhiteSpace(a.LanguagesJson))
        {
            try
            {
                var langs = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(a.LanguagesJson);
                top = langs?.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault() ?? "";
            }
            catch (System.Text.Json.JsonException) { }
        }
        return top switch
        {
            "" or "C#" => "dotnet",
            "Java" or "Kotlin" => "jvm",
            "Python" => "python",
            "JavaScript" or "TypeScript" => "js",
            "Go" => "go",
            "Swift" => "swift",
            "Dart" => "dart",
            _ => "*"
        };
    }

    private static string Resource(string skill, string family)
    {
        if (!Resources.TryGetValue(SkillNames.TryParse(skill, out var s) ? s.ToString() : skill, out var byFamily)) return "";
        return byFamily.TryGetValue(family, out var r) ? r : byFamily.GetValueOrDefault("*", "");
    }

    private readonly IHttpClientFactory _httpFactory;
    private readonly SettingsService _settings;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    private readonly ILogger<CoachService> _logger;

    public CoachService(IHttpClientFactory httpFactory, SettingsService settings, Microsoft.Extensions.Caching.Memory.IMemoryCache cache, ILogger<CoachService> logger)
    {
        _httpFactory = httpFactory;
        _settings = settings;
        _cache = cache;
        _logger = logger;
    }

    public Task<bool> LlmEnabledAsync(CancellationToken ct) => _settings.IsConfiguredAsync(SettingKeys.AnthropicApiKey, ct);

    public async Task<CoachResult> BuildAsync(Assessment a, Employee e, IReadOnlyList<Evidence> evidence, bool useLlm, CancellationToken ct)
    {
        var template = BuildTemplate(a, e, evidence);
        if (!useLlm || !await LlmEnabledAsync(ct)) return template;
        // One paid call per assessment: the rewritten text is cached for a day.
        if (_cache.TryGetValue($"coach:{a.Id}", out CoachResult? cached) && cached != null) return cached;
        try
        {
            var result = await RewriteWithClaudeAsync(template, a, e, ct);
            _cache.Set($"coach:{a.Id}", result, TimeSpan.FromDays(1));
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Claude coach call failed; falling back to template");
            return template with { Note = "Claude API'ye ulaşılamadı; kanıt tabanlı şablon gösteriliyor." };
        }
    }

    public static CoachResult BuildTemplate(Assessment a, Employee e, IReadOnlyList<Evidence> evidence)
    {
        var inv = CultureInfo.InvariantCulture;
        var target = a.Benchmark?.TargetScore ?? 75;
        var scored = a.Skills.Where(s => s.Score.HasValue).ToList();
        var sections = new List<CoachSection>();

        // 1. Overview
        var overview = new List<string>();
        if (scored.Count == 0)
        {
            overview.Add($"{e.FullName} için henüz yeterli kod kanıtı yok ({a.ProductionLines} satır). Değerlendirme, daha fazla kod katkısından sonra anlamlı hale gelecek.");
        }
        else
        {
            overview.Add(string.Format(inv, "{0} ({1}) için {2} satır üretim ve {3} satır test kodu incelendi; genel kod kalitesi {4}/100, {5} benchmark uyumu {6}/100.",
                e.FullName, e.Level, a.ProductionLines, a.TestLines, a.CodeQualityScore?.ToString(inv) ?? "—", a.Benchmark?.Level ?? "hedef", a.BenchmarkFit?.ToString(inv) ?? "—"));
            if (a.SuggestedLevel != null && a.SuggestedLevel != e.Level)
                overview.Add($"Koddan görülen seviye {a.SuggestedLevel}; tanımlı seviye {e.Level}. Bu fark bir sonraki kariyer görüşmesinde konuşulabilir.");
            overview.Add(string.Format(inv, "Değerlendirmenin güven düzeyi %{0:0}. Güven düşükse sonuçları kesin yargı değil, konuşma başlangıcı olarak kullanın.", a.Confidence * 100));
        }
        sections.Add(new CoachSection("Genel durum", overview));

        if (scored.Count == 0)
        {
            // No evidence: do not pretend that everything is on target.
            sections.Add(new CoachSection("Öncelikli gelişim alanları", new List<string>
            {
                "Ölçülebilir alan yok; skorlar en az 100 satır üretim kodu ve 5 metot biriktiğinde hesaplanır.",
                "Çalışanın farklı e-posta adreslerinden commit atıp atmadığını kontrol edin (Depolar → Yazarları içe aktar / çalışan e-postaları).",
            }));
            sections.Add(new CoachSection("30-60-90 gün planı", new List<string>
            {
                "İlk 30 gün: çalışanın kod katkılarının (desteklenen dillerde) analiz edilen depoda olduğundan emin olun.",
                "60 gün: depoyu yeniden analiz edin (otomatik analiz zamanlaması açılabilir).",
                "90 gün: ilk skorlar oluştuğunda bu planı yeniden oluşturun.",
            }));
            return new CoachResult("template", sections);
        }

        // 2. Strengths
        var strengths = scored.Where(s => s.Score >= target).OrderByDescending(s => s.Score).Take(3)
            .Select(s => string.Format(inv, "{0}: {1}/100{2}", Label(s.Skill), s.Score,
                s.PositiveCount > 0 ? $" — {s.PositiveCount} olumlu pratik tespit edildi (ör. soyutlama üzerinden bağımlılık, CancellationToken kullanımı)." : "."))
            .ToList();
        if (strengths.Count == 0) strengths.Add("Hedefin üzerinde olan alan henüz yok; aşağıdaki odak alanlarından biriyle başlamak en hızlı kazanımı sağlar.");
        sections.Add(new CoachSection("Güçlü yönler", strengths));

        // 3. Focus areas with concrete actions
        var focus = new List<string>();
        foreach (var s in scored.Where(s => s.Score < target).OrderBy(s => s.Score).Take(3))
        {
            var rules = evidence.Where(x => x.Skill == s.Skill && !x.IsPositive)
                .GroupBy(x => x.RuleId).OrderByDescending(g => g.Count()).Take(2).ToList();
            var line = string.Format(inv, "{0} ({1}/{2})", Label(s.Skill), s.Score, target);
            if (rules.Count > 0)
            {
                line += ": " + string.Join(" ", rules.Select(g =>
                {
                    var ex = g.First();
                    return $"{RuleCatalog.Title(g.Key)} ×{g.Count()} (ör. {ex.FilePath}:{ex.Line}) → {RuleCatalog.Advice(g.Key)}";
                }));
            }
            else if (s.Skill == nameof(Skill.Testing))
            {
                line += ": " + s.Explanation;
            }
            focus.Add(line);
        }
        if (focus.Count == 0) focus.Add("Tüm ölçülen alanlar hedefte. Bir üst seviyenin benchmark'ını hedef almak için Benchmark sayfasındaki ağırlıklara bakın.");
        sections.Add(new CoachSection("Öncelikli gelişim alanları", focus));

        // 4. AI usage
        var ai = new List<string>();
        if (a.AiUsageRatio is { } usage)
        {
            ai.Add(string.Format(inv, "AI kullanım oranı %{0:0}; AI bağımlılığı: {1}.", usage * 100, a.AiDependency));
            if (a.AiCodeScore is { } aiScore && a.HumanCodeScore is { } humanScore)
            {
                ai.Add(aiScore + 10 < humanScore
                    ? $"AI ile üretilen kod ({aiScore}) elle yazılan koddan ({humanScore}) belirgin şekilde daha sorunlu. AI çıktısını commit etmeden önce: derle, testini yaz, güvenlik ve hata yönetimini kontrol et, gereksiz kodu sil."
                    : aiScore > humanScore + 10
                        ? $"AI ile üretilen kod ({aiScore}) elle yazılan koddan ({humanScore}) daha iyi. AI'ı iyi yönlendiriyorsun; kendi yazdığın kodda da aynı pratikleri uygulamak hızlı bir kazanım olur."
                        : $"AI kodu ({aiScore}) ve elle yazılan kod ({humanScore}) benzer kalitede; AI çıktısı bilinçli şekilde inceleniyor görünüyor.");
            }
            if (a.AiDependency == "High")
                ai.Add("AI önerilerini küçük parçalar halinde iste, her parçayı kendin açıklayabildiğinden emin ol ve kritik kodda (güvenlik, veri erişimi) değişikliği kendin yap.");
            if (a.AiChurnRate is { } aiChurn && a.HumanChurnRate is { } humanChurn && aiChurn > humanChurn + 0.1)
                ai.Add(string.Format(inv, "AI ile yazılan kodun %{0:0}'i 3 hafta içinde yeniden yazılmış (elle yazılan kodda %{1:0}). AI'dan daha küçük ve net tanımlı parçalar isteyip commit öncesi gözden geçirmek bu yeniden işi azaltır.",
                    aiChurn * 100, humanChurn * 100));
            if (a.AiRetentionRatio is > 0.9)
                ai.Add(string.Format(inv, "AI'ın ürettiği satırların %{0:0}'i hiç değiştirilmeden duruyor; review sırasında en az bir iyileştirme turu hedefle.", a.AiRetentionRatio.Value * 100));
        }
        else ai.Add("Bu değerlendirmede AI kullanımı tespit edilmedi.");
        sections.Add(new CoachSection("AI ile çalışma", ai));

        // 5. 30-60-90 plan
        var weakest = scored.Where(s => s.Score < target).OrderBy(s => s.Score).Select(s => s.Skill).Take(2).ToList();
        var critical = evidence.Count(x => !x.IsPositive && x.Severity is "Critical" or "Major");
        var plan = new List<string>
        {
            critical > 0
                ? $"İlk 30 gün: {critical} kritik/major bulguyu (rapordaki 'Kanıtlar' tablosu, önem sırasına göre) düzelt; her düzeltme küçük bir PR olsun."
                : "İlk 30 gün: minor bulguları temizle ve yeni kodda aynı kuralları uygulamak için IDE analyzer'larını aç.",
            weakest.Count > 0
                ? $"60 gün: {string.Join(" ve ", weakest.Select(Label))} üzerine çalış — " +
                  string.Join("; ", weakest.Select(w => Resource(w, Family(a))).Where(r => r.Length > 0))
                : "60 gün: bir üst seviyenin beklentileri için mimari veya güvenlik konusunda derinleş.",
            weakest.Count > 0
                ? $"90 gün: yeniden analiz et; hedef {string.Join(", ", weakest.Select(w => $"{Label(w)} ≥ {target}"))} ve yeni kodda kritik bulgu olmaması."
                : "90 gün: yeniden analiz et ve bir üst seviye benchmark uyumunu hedefle."
        };
        sections.Add(new CoachSection("30-60-90 gün planı", plan));

        return new CoachResult("template", sections);
    }

    private async Task<CoachResult> RewriteWithClaudeAsync(CoachResult template, Assessment a, Employee e, CancellationToken ct)
    {
        var http = _httpFactory.CreateClient("anthropic");
        http.Timeout = TimeSpan.FromSeconds(60);
        var model = await _settings.GetAsync(SettingKeys.AnthropicModel, ct) is { Length: > 0 } m ? m : SettingKeys.DefaultModel;
        var facts = JsonSerializer.Serialize(new
        {
            employee = new { e.FullName, e.Level, e.Position },
            scores = a.Skills.Select(s => new { s.Skill, s.Score, s.Status }),
            a.CodeQualityScore, a.BenchmarkFit, a.SuggestedLevel, a.AiUsageRatio, a.AiDependency, a.AiCodeScore, a.HumanCodeScore,
            draft = template.Sections
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        req.Headers.Add("x-api-key", await _settings.GetAsync(SettingKeys.AnthropicApiKey, ct));
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = JsonContent.Create(new
        {
            model,
            max_tokens = 1500,
            system = "Sen deneyimli, yapıcı bir yazılım mühendisliği koçusun. Türkçe yaz. Sadece verilen gerçeklere dayan, " +
                     "yeni bulgu uydurma. Çıktıyı '## Başlık' ile başlayan bölümler ve '- ' ile başlayan maddeler olarak ver. " +
                     "Bölümler: Genel durum, Güçlü yönler, Öncelikli gelişim alanları, AI ile çalışma, 30-60-90 gün planı.",
            messages = new[] { new { role = "user", content = "Değerlendirme verisi ve taslak:\n" + facts } }
        });
        using var res = await http.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var text = string.Concat(doc.RootElement.GetProperty("content").EnumerateArray()
            .Where(b => b.GetProperty("type").GetString() == "text").Select(b => b.GetProperty("text").GetString()));
        return new CoachResult("claude", ParseMarkdown(text), $"Model: {model}. Yalnızca skorlar ve kural özetleri gönderildi; kaynak kod gönderilmedi.");
    }

    public static IReadOnlyList<CoachSection> ParseMarkdown(string text)
    {
        var sections = new List<CoachSection>();
        string? title = null;
        var items = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#"))
            {
                if (title != null) sections.Add(new CoachSection(title, items));
                title = line.TrimStart('#').Trim();
                items = new List<string>();
            }
            else if (line.Length > 0)
            {
                items.Add(line.TrimStart('-', '*', ' '));
            }
        }
        if (title != null || items.Count > 0) sections.Add(new CoachSection(title ?? "AI Koç", items));
        return sections;
    }

    private static string Label(string skill) => SkillNames.Label(skill);
}
