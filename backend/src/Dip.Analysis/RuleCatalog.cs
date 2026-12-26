namespace Dip.Analysis;

/// <param name="Languages">Languages the rule is evaluated for ("Tümü" = every supported language).</param>
public sealed record RuleInfo(string Id, Skill Skill, string Title, string Advice, string Languages = "C#");

/// <summary>Human readable description and improvement advice for every rule the analyzers emit.</summary>
public static class RuleCatalog
{
    public const string All = "Tümü";
    public const string Brace = "Java, Kotlin, JS/TS, Go, Swift, Dart, PHP";

    /// <summary>Languages supported by the platform (C# via Roslyn, the others via the analysis service).</summary>
    public static readonly IReadOnlyList<string> SupportedLanguages = new[]
    {
        "C#", "Java", "Kotlin", "Python", "JavaScript", "TypeScript", "Go", "Swift", "Dart", "PHP"
    };

    /// <summary>File extensions of analysed source files.</summary>
    public static readonly IReadOnlySet<string> SourceExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".java", ".kt", ".kts", ".py", ".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".mts", ".cts", ".go", ".swift", ".dart", ".php"
    };

    public static bool IsSourceFile(string path) => SourceExtensions.Contains(System.IO.Path.GetExtension(path));

    public static readonly IReadOnlyDictionary<string, RuleInfo> Rules = new Dictionary<string, RuleInfo>
    {
        // ---- Code quality (all languages) ------------------------------------------------------------------
        ["DIP001"] = new("DIP001", Skill.CodeQuality, "Yüksek cyclomatic complexity",
            "Metodu daha küçük, tek sorumluluklu metotlara bölün; guard clause ve strateji/polimorfizm ile dallanmayı azaltın.", All),
        ["DIP002"] = new("DIP002", Skill.CodeQuality, "Uzun metot",
            "60 satırı aşan metotları anlamlı alt adımlara ayırın (Extract Method). UI bileşenlerinde eşik 150 satırdır.", All),
        ["DIP003"] = new("DIP003", Skill.CodeQuality, "Çok fazla parametre",
            "İlgili parametreleri bir parametre nesnesi / record / data class içinde toplayın.", All),
        ["DIP004"] = new("DIP004", Skill.CodeQuality, "Derin iç içe blok",
            "Erken dönüş (early return) ve yardımcı metotlarla iç içe blok derinliğini azaltın.", All),
        ["DIP005"] = new("DIP005", Skill.CodeQuality, "Tekrarlanan kod bloğu",
            "Tekrarlanan iş kuralını ortak bir servise / yardımcı fonksiyona taşıyın (DRY).", All),
        ["DIP007"] = new("DIP007", Skill.CodeQuality, "İsimlendirme standardı ihlali",
            "Dilin isimlendirme kurallarına uyun: tip adları PascalCase (C# public üyeler de PascalCase).", All),
        ["DIP120"] = new("DIP120", Skill.CodeQuality, "Üretim kodunda debug çıktısı",
            "console.log / print / System.out yerine yapılandırılabilir bir logger kullanın.", "Java, Kotlin, Python, JS/TS, Swift, Dart, PHP"),

        // ---- Language mastery -------------------------------------------------------------------------------
        ["DIP010"] = new("DIP010", Skill.Language, "Boş catch bloğu",
            "Hataları sessizce yutmayın; loglayın, anlamlı bir exception'a sarın veya yeniden fırlatın.", All),
        ["DIP011"] = new("DIP011", Skill.Language, "Genel Exception yakalanıp yutuluyor",
            "Yalnızca ele alabileceğiniz spesifik exception tiplerini yakalayın; genel yakalamada loglayıp yeniden fırlatın.", "C#, Java, Kotlin, Python"),
        ["DIP012"] = new("DIP012", Skill.Language, "'throw ex;' stack trace'i kaybediyor",
            "Yakalanan exception'ı yeniden fırlatırken 'throw;' kullanın."),
        ["DIP020"] = new("DIP020", Skill.Language, "async void metot",
            "async metotlar Task/Task<T> döndürmeli; async void yalnızca event handler'larda kullanılmalı."),
        ["DIP021"] = new("DIP021", Skill.Language, "await içermeyen async metot",
            "Gereksiz async anahtar kelimesini kaldırın veya Task.FromResult kullanın."),
        ["DIP090"] = new("DIP090", Skill.Language, "CancellationToken desteği (olumlu)", ""),
        ["DIP100"] = new("DIP100", Skill.Language, "Değiştirilebilir varsayılan argüman",
            "Varsayılan değer olarak [] / {} kullanmayın; None verip fonksiyon içinde oluşturun.", "Python"),
        ["DIP101"] = new("DIP101", Skill.Language, "Çıplak except",
            "'except:' yerine yakalamak istediğiniz exception tipini belirtin (en azından 'except Exception:').", "Python"),
        ["DIP102"] = new("DIP102", Skill.Language, "'!!' ile zorla null açma",
            "?. , ?: , let / requireNotNull ile null durumunu açıkça ele alın.", "Kotlin"),
        ["DIP103"] = new("DIP103", Skill.Language, "'var' kullanımı",
            "Blok kapsamlı 'let' / 'const' kullanın.", "JavaScript"),
        ["DIP104"] = new("DIP104", Skill.Language, "Gevşek eşitlik (==)",
            "Tip dönüşümü sürprizlerinden kaçınmak için === / !== kullanın.", "JS/TS"),
        ["DIP105"] = new("DIP105", Skill.Language, "'any' tipi",
            "Somut tipler, generic'ler veya 'unknown' kullanın.", "TypeScript"),
        ["DIP106"] = new("DIP106", Skill.Language, "Derleyici / linter uyarısı bastırılıyor",
            "@ts-ignore / eslint-disable yerine altta yatan tip veya kural sorununu düzeltin.", "JS/TS"),
        ["DIP107"] = new("DIP107", Skill.Language, "Hata yalnızca printStackTrace ile yazdırılıyor",
            "Logger ile bağlamıyla birlikte loglayın ve hatayı uygun şekilde ele alın.", "Java, Kotlin"),
        ["DIP108"] = new("DIP108", Skill.Language, "Dönen hata yok sayılıyor",
            "Go'da her error değerini kontrol edin veya bilinçli olarak neden yok sayıldığını belirtin.", "Go"),
        ["DIP109"] = new("DIP109", Skill.Language, "Dil deyimine aykırı kullanım",
            "Python'da None karşılaştırmasında 'is' kullanın; Go kütüphane kodunda panic yerine error döndürün.", "Python, Go"),
        ["DIP110"] = new("DIP110", Skill.Language, "Wildcard import",
            "Kullanılan tipleri açıkça import edin; isim çakışmalarını ve belirsizliği önler.", "Java, Kotlin, Python"),
        ["DIP111"] = new("DIP111", Skill.Language, "Zorla açma (try! / as!)",
            "do/catch, 'as?' ve 'guard let' ile hata ve tip durumunu güvenle ele alın.", "Swift"),
        ["DIP190"] = new("DIP190", Skill.Language, "Tip ipuçlarıyla belgelenmiş fonksiyon (olumlu)", "", "Python"),
        ["DIP191"] = new("DIP191", Skill.Language, "Kaynakların güvenli yönetimi (olumlu)", "", "Java, Kotlin, Python"),

        // ---- Framework / platform ---------------------------------------------------------------------------
        ["DIP025"] = new("DIP025", Skill.Framework, "Async action CancellationToken almıyor",
            "Controller action'larına CancellationToken parametresi ekleyip alt katmanlara iletin."),
        ["DIP026"] = new("DIP026", Skill.Framework, "Service locator kullanımı",
            "IServiceProvider.GetService yerine constructor injection kullanın."),
        ["DIP062"] = new("DIP062", Skill.Framework, "HttpClient 'new' ile oluşturuluyor",
            "IHttpClientFactory veya typed HttpClient kullanın (socket exhaustion riskini önler)."),
        ["DIP091"] = new("DIP091", Skill.Framework, "Action'da CancellationToken (olumlu)", ""),
        ["DIP130"] = new("DIP130", Skill.Framework, "AsyncTask kullanımı",
            "AsyncTask kullanımdan kaldırıldı; Kotlin Coroutines, WorkManager veya Executor kullanın.", "Java, Kotlin (Android)"),
        ["DIP131"] = new("DIP131", Skill.Framework, "GlobalScope kullanımı",
            "Coroutine'leri viewModelScope / lifecycleScope gibi yaşam döngüsüne bağlı scope'larda başlatın.", "Kotlin"),
        ["DIP132"] = new("DIP132", Skill.Framework, "runBlocking üretim kodunda",
            "runBlocking yalnızca test ve main fonksiyonlarında kullanılmalı; suspend fonksiyon ve scope kullanın.", "Kotlin"),
        ["DIP133"] = new("DIP133", Skill.Framework, "Alan (field) injection",
            "@Autowired alanlar yerine constructor injection kullanın; test edilebilirliği ve değişmezliği artırır.", "Java, Kotlin (Spring)"),
        ["DIP137"] = new("DIP137", Skill.Framework, "React bileşeninde doğrudan DOM erişimi",
            "useRef ve state kullanın; DOM'u React dışında değiştirmek render ile çakışır.", "JS/TS (React)"),
        ["DIP139"] = new("DIP139", Skill.Framework, "Yaşam döngüsüne bağlı coroutine scope (olumlu)", "", "Kotlin (Android)"),

        // ---- Architecture -----------------------------------------------------------------------------------
        ["DIP030"] = new("DIP030", Skill.Architecture, "UI / controller katmanı doğrudan veri erişimi kullanıyor",
            "Veri erişimini ve iş mantığını servis / repository / ViewModel katmanına taşıyın; controller ve ekranlar ince kalsın.",
            "C#, Java, Kotlin"),
        ["DIP031"] = new("DIP031", Skill.Architecture, "Controller içinde iş mantığı",
            "Karmaşık action gövdelerini application service / use case sınıflarına taşıyın.", "C#, Java, Kotlin"),
        ["DIP032"] = new("DIP032", Skill.Architecture, "Bağımlılık 'new' ile oluşturuluyor (DIP ihlali)",
            "Servis/repository bağımlılıklarını soyutlama (interface) üzerinden constructor injection ile alın."),
        ["DIP033"] = new("DIP033", Skill.Architecture, "God class",
            "Sınıfı sorumluluklarına göre bölün (Single Responsibility).", All),
        ["DIP034"] = new("DIP034", Skill.Architecture, "Paylaşılan değiştirilebilir durum",
            "Statik / global değiştirilebilir durum yerine DI ile yönetilen servisler kullanın; alanı readonly / final yapın.",
            "C#, Java, Python"),
        ["DIP035"] = new("DIP035", Skill.Architecture, "Soyutlamalar / DI üzerinden bağımlılık (olumlu)", "", "C#, Java, Kotlin, Python"),

        // ---- Data access ------------------------------------------------------------------------------------
        ["DIP041"] = new("DIP041", Skill.DataAccess, "Döngü içinde veritabanı sorgusu (N+1)",
            "Veriyi döngü dışında tek sorguda çekin (Include / JOIN FETCH / select_related / IN sorgusu, toplu kaydetme).", All),
        ["DIP042"] = new("DIP042", Skill.DataAccess, "Filtrelemeden önce materialize",
            "ToList()'i Where/Select'ten sonra çağırın; filtreleme veritabanında yapılsın."),
        ["DIP043"] = new("DIP043", Skill.DataAccess, "AsNoTracking kullanımı (olumlu)", ""),
        ["DIP170"] = new("DIP170", Skill.DataAccess, "SELECT * kullanımı",
            "Yalnızca gereken kolonları seçin; şema değişikliklerine karşı dayanıklı ve daha hızlıdır.", All),
        ["DIP172"] = new("DIP172", Skill.DataAccess, "İlişkili verinin tek sorguda yüklenmesi (olumlu)", "", All),

        // ---- Security ---------------------------------------------------------------------------------------
        ["DIP040"] = new("DIP040", Skill.Security, "SQL injection riski",
            "SQL'i string birleştirme / interpolation ile kurmayın; parametreli sorgu (?, :param, %s + parametre) kullanın.", All),
        ["DIP050"] = new("DIP050", Skill.Security, "Kod içinde gömülü gizli bilgi",
            "Parola, anahtar ve token'ları koddan çıkarın; ortam değişkeni / secret manager / Key Vault kullanın.", All),
        ["DIP051"] = new("DIP051", Skill.Security, "Zayıf kriptografik algoritma",
            "MD5/SHA1/DES/ECB yerine SHA-256+, parola için PBKDF2/BCrypt/Argon2 kullanın.", All),
        ["DIP052"] = new("DIP052", Skill.Security, "Controller'da yetkilendirme tanımı yok",
            "Controller veya action seviyesinde [Authorize] / policy tanımlayın; herkese açıksa [AllowAnonymous] ile açıkça belirtin."),
        ["DIP054"] = new("DIP054", Skill.Security, "Parametreli sorgu kullanımı (olumlu)", "", All),
        ["DIP140"] = new("DIP140", Skill.Security, "eval / dinamik kod çalıştırma",
            "eval, exec ve new Function kullanmayın; veri için JSON ayrıştırma veya güvenli alternatifler kullanın.", "Python, JS/TS, PHP"),
        ["DIP141"] = new("DIP141", Skill.Security, "Güvensiz deserialization",
            "Güvenilmeyen veriyi pickle / ObjectInputStream / unserialize ile açmayın; JSON ve şema doğrulaması kullanın.",
            "Python, Java, JS, PHP"),
        ["DIP142"] = new("DIP142", Skill.Security, "Komut enjeksiyonu riski",
            "Kabuk üzerinden dinamik komut çalıştırmayın; argüman listesiyle (shell=False) çağırın ve girdiyi doğrulayın.",
            "Python, JS/TS, Go, PHP"),
        ["DIP143"] = new("DIP143", Skill.Security, "TLS sertifika doğrulaması kapalı",
            "Sertifika doğrulamasını kapatmayın; gerekiyorsa özel CA'yı güven deposuna ekleyin.", All),
        ["DIP144"] = new("DIP144", Skill.Security, "XSS riski (doğrulanmamış HTML)",
            "innerHTML / dangerouslySetInnerHTML yerine metin olarak basın veya DOMPurify gibi bir temizleyici kullanın.", "JS/TS, Dart"),
        ["DIP145"] = new("DIP145", Skill.Security, "Android güvensiz yapılandırma",
            "MODE_WORLD_* kullanmayın; WebView'de JavaScript ve dosya erişimini yalnızca gerektiğinde açın, JS arayüzü eklemeyin.",
            "Java, Kotlin (Android)"),
        ["DIP146"] = new("DIP146", Skill.Security, "Şifrelenmemiş HTTP bağlantısı",
            "Harici servislere HTTPS ile bağlanın.", All),
        ["DIP147"] = new("DIP147", Skill.Security, "Debug modu açık",
            "Üretim ayarlarında DEBUG kapalı olmalı; ortam değişkeniyle yönetin.", "Python"),
        ["DIP148"] = new("DIP148", Skill.Security, "CORS tüm kaynaklara açık",
            "İzin verilen origin'leri açıkça listeleyin.", All),

        // ---- Performance ------------------------------------------------------------------------------------
        ["DIP060"] = new("DIP060", Skill.Performance, "Async bağlamda bloklayan çağrı",
            "Async / suspend kodda .Result, .Wait(), Thread.sleep, time.sleep, requests gibi bloklayan çağrılar yerine await edilebilir karşılıklarını kullanın.",
            "C#, Kotlin, Python"),
        ["DIP061"] = new("DIP061", Skill.Performance, "Döngü içinde string birleştirme",
            "Döngü içinde StringBuilder / ''.join / array.join kullanın.", All),
        ["DIP160"] = new("DIP160", Skill.Performance, "Döngü içinde sıralı await",
            "Birbirinden bağımsız işleri Promise.all / asyncio.gather / Future.wait ile paralel çalıştırın.", "JS/TS, Python, Dart"),
        ["DIP162"] = new("DIP162", Skill.Performance, "Sunucu kodunda senkron I/O",
            "Node.js sunucusunda readFileSync / execSync yerine async API'leri kullanın.", "JS/TS (Node)"),

        // ---- Testing ----------------------------------------------------------------------------------------
        ["DIP070"] = new("DIP070", Skill.Testing, "Assertion içermeyen test",
            "Her test, davranışı doğrulayan en az bir assertion içermeli.", All),
        ["DIP071"] = new("DIP071", Skill.Testing, "Assertion içeren test (olumlu)", "", All),
    };

    public static string Title(string ruleId) => Rules.TryGetValue(ruleId, out var r) ? r.Title : ruleId;
    public static string Advice(string ruleId) => Rules.TryGetValue(ruleId, out var r) ? r.Advice : "";
}
