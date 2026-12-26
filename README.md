# Developer Intelligence Platform (MVP)

AI destekli yazılım geliştirmede **AI kullanımını** ve **gerçek mühendislik yetkinliğini** ayrı ayrı ölçen,
her skoru **kanıtıyla** açıklayan platform.

> "Bir yazılımcı AI kullanırken gerçek mühendislik yetkinliğini ne kadar ortaya koyuyor?"

**Desteklenen diller:** C#, Java, Kotlin (Android), Python, JavaScript, TypeScript (React/Node), Go, Swift (iOS),
Dart (Flutter), PHP. Yetkinlik alanları dilden bağımsızdır: *Dil Hakimiyeti*, *Framework / Platform*
(ASP.NET Core, Spring, Android, Django/FastAPI, React …), *Veri Erişimi / SQL*, Mimari, Güvenlik, Performans, Test, Kod Kalitesi.

## Ekran görüntüleri

| Genel bakış | Çalışan raporu |
|---|---|
| ![Genel bakış](docs/ekranlar/1_Genel_bakis.jpg) | ![Rapor özeti](docs/ekranlar/3_Rapor_ozet.jpg) |
| **Kanıtlar** | **Depo içgörüleri** |
| ![Kanıtlar](docs/ekranlar/4_Rapor_kanitlar.jpg) | ![Depo içgörüleri](docs/ekranlar/6_Depo_icgoruleri.jpg) |

Görüntülerdeki kişiler ve puanlar demo verisidir.

## MVP kapsamı

| Modül | Durum | Nerede |
|---|---|---|
| Foundation (API, DB, auth, RBAC, logging, Docker) | ✅ | `backend/src/Dip.Api`, `docker-compose.yml` |
| Employee & Organization | ✅ | Departman, takım, çalışan, seviye, uzmanlık, git e-postaları |
| Git & Change Analysis | ✅ | `analysis-service` — commit, numstat, blame ile satır sahipliği |
| AI Code Attribution | ✅ (sezgisel) | `Co-Authored-By: Claude` / Claude Code / Copilot izleri + AI sonrası insan düzenlemesi |
| Claude Code Analytics | ✅ | `~/.claude/projects/*.jsonl` yükleme, maskelenmiş prompt önizlemesi |
| Code Quality Engine (çok dilli) | ✅ | C#: Roslyn (`RoslynCodeAnalyzer.cs`); Python: `ast`; Java/Kotlin/JS/TS/Go/Swift/Dart/PHP: yapısal tarayıcı (`analysis-service/app/code_analyzer.py`) — 68 kural |
| Skill Engine | ✅ | 8 alan, `INSUFFICIENT_EVIDENCE`, confidence |
| Benchmark Engine | ✅ | Junior/Mid/Senior/Expert, yapılandırılabilir ağırlıklar |
| Evidence Engine | ✅ | Her bulgu: kural, dosya, satır, mesaj, snippet |
| Assessment & Reporting | ✅ | Çalışan raporu + yönetici dashboard'u |
| Development Plan | ✅ | Açık ve kanıta bağlı öneriler, tamamlandı takibi |
| Audit log | ✅ | Kim, hangi çalışanın verisini ne zaman gördü |

## Mimari

```
                ┌──────────────┐        ┌───────────────────────┐
  React (web) ──▶  ASP.NET Core │──HTTP─▶ Python FastAPI         │
  :3000 / :5173 │  API  :5080   │        │ analysis-service :8000│
                │  JWT + RBAC   │        │  git log/blame, AI    │
                │  Roslyn (C#)  │        │  attribution, Claude  │
                │  skill engine │        │  Code JSONL parser,   │
                └──────┬───────┘        │  çok dilli analiz     │
                       │ EF Core         └───────────────────────┘
                ┌──────▼───────┐
                │ PostgreSQL   │
                └──────────────┘

Collector → Raw events → Normalization (git e-posta → çalışan) → Analysis (Roslyn + çok dilli analizör)
         → Evidence → Assessment (skill + benchmark + AI) → Reporting → Development plan
```

## Windows'ta tek tıkla kullanım

Kök klasörde yalnızca günlük kullanım için gereken üç dosya vardır:

| Dosya | Ne yapar |
|---|---|
| `SETUP.cmd` | İlk kurulum: araçları (winget) ve bağımlılıkları kurar, derler, testleri çalıştırır |
| `START.cmd` | Uygulamayı başlatır: Docker/PostgreSQL'i bekler, analiz servisi (8001), API (5080) ve web'i (5173) açar |
| `SWAGGER.cmd` | API belgesini (Swagger, http://localhost:5080/swagger) tarayıcıda açar; sistem çalışmıyorsa önce START'ı çalıştırıp API'nin açılmasını bekler |
| `DEMO.cmd` | Çok dilli demo repoyu (C#, Kotlin/Android, Python) üretir, 5 çalışan + repo ekler, analizi çalıştırır → `logs\demo.log` |

Geliştirici betikleri `scripts\` klasöründedir:

| Dosya | Ne yapar |
|---|---|
| `scripts\VERIFY.cmd` | Python testleri, `dotnet build/test`, `npm run build` → `logs\verify.log` |
| `scripts\CHECK.cmd` | Servislerin ve girişin sağlık kontrolü → `logs\check.log` |
| `scripts\MIGRATE.cmd` | Model değiştiyse yeni EF Core migration üretir → `logs\migrate.log` |
| `scripts\ANALYZE-REPO.cmd` | Gerçek bir repoyu uçtan uca analiz eder (varsayılan: eShopOnWeb) → `logs\analyze-<ad>.log` |
| `scripts\ANALYZE-MULTI.cmd` | Java (Spring PetClinic), Kotlin/Android (Sunflower) ve Python+TypeScript (FastAPI template) projelerini analiz eder |
| `scripts\SETUP-VSCODE.cmd` | VS Code'u (yoksa) ve proje eklentilerini kurar (Claude Code, C# Dev Kit, Python, Docker, PostgreSQL…), projeyi açar → `logs\vscode-setup.log` |
| `scripts\BACKUP.cmd` | Veritabanı yedeği alır → `backups\dip-<tarih>.dump` (son 14 yedek saklanır) |
| `scripts\CYCLE.cmd` | VERIFY → START → DEMO → ANALYZE-REPO → CHECK (tam doğrulama turu) → `logs\test-report.txt` |

Tüm servis çıktıları `logs\` klasörüne de yazılır.

## VS Code ile geliştirme

`scripts\SETUP-VSCODE.cmd` gerekli eklentileri kurar ve projeyi açar. Projede hazır gelenler:
- `.vscode/tasks.json`: **Terminal → Run Task** ile START, VERIFY, CYCLE, CHECK, MIGRATE, BACKUP, backend/analiz testleri, frontend.
- `.vscode/launch.json`: **Run and Debug** ile API (.NET) ve analiz servisi (FastAPI) için kesme noktalı hata ayıklama
  (önce START ile açılan API / analiz pencerelerini kapatın).
- `api.http`: REST Client ile giriş yapıp API'yi deneme (sağ altta ortam: `local`).
- `CLAUDE.md`: Claude Code'un projeyi ve korunması gereken kuralları (çalışan gizliliği, güvenlik) tanıması için rehber.

## Hızlı başlangıç (Docker)

Gereksinimler: Docker Desktop, Python 3 ve Git (yalnızca demo repo için).

```bash
# 1) Demo repo (3 geliştirici, AI trailer'lı commit'ler, bilerek eklenmiş sorunlar)
python samples/make_demo_repo.py

# 2) Gizli değerleri hazırla (zorunlu — boş bırakılırsa compose başlamaz)
cp .env.example .env   # DIP_JWT_KEY, DIP_DB_PASSWORD, DIP_SERVICE_KEY (≥32 karakter), DIP_ADMIN_PASSWORD doldurun

# 3) Tüm servisleri başlat
docker compose up --build
```

- Web: http://localhost:3000 — giriş: `.env` dosyasındaki `DIP_ADMIN_EMAIL` / `DIP_ADMIN_PASSWORD`
  (yalnızca yerel geliştirmede, `START.cmd` ile: `admin@dip.local` / `Admin123!`; bu demo parolası Docker kurulumunda reddedilir)
- API: http://localhost:5080 (Swagger yalnızca Development ortamında açıktır)

### Demo akışı

1. **Çalışanlar → + Çalışan ekle**
   - Ahmet Yılmaz — `ahmet@demo.dev` — Senior
   - Zeynep Kaya — `zeynep@demo.dev` — Mid
   - Can Demir — `can@demo.dev` — Junior
2. **Repolar → + Repo ekle** → Ad: `demo-shop`, yerel klasör yolu: `/repos/demo-shop` → **Analiz et**
3. Birkaç saniye sonra **Çalışanlar** listesinde skorlar görünür. Ahmet'in raporunda:
   yüksek AI kullanımı, düşük inceleme oranı, controller içinde DbContext/iş mantığı, SQL injection,
   gömülü API anahtarı, MD5, `async void`, `.Result`, N+1 sorgu gibi **kanıtlı** bulgular ve gelişim planı.
   Can'ın raporu ise yetersiz kod nedeniyle "Yetersiz kanıt" olarak gösterilir.

Gerçek bir repo için: Git URL'si girin (ör. `https://github.com/org/repo.git`). Özel repolar için
analiz servisinin git'e erişimi olmalı (ör. URL'ye token veya SSH anahtarı mount).

## Yerel geliştirme (Docker olmadan, Windows)

```powershell
# PostgreSQL (yalnızca DB için docker)
docker compose up -d db

# Analiz servisi
cd analysis-service
python -m venv .venv; .\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
$env:DIP_REPO_DIR = "$PWD\..\.repos"
uvicorn app.main:app --reload --port 8000

# API (yeni terminal)
cd backend
dotnet test
dotnet run --project src/Dip.Api          # http://localhost:5080/swagger

# Web (yeni terminal)
cd frontend
npm install
npm run dev                               # http://localhost:5173
```

Yerel çalışmada repo eklerken "yerel yol" alanına diskteki tam yolu yazabilirsiniz
(ör. `C:\Users\...\samples\repos\demo-shop`).

Testler (`scripts\VERIFY.cmd` hepsini çalıştırır):

```bash
cd backend && dotnet test                          # Dip.Analysis.Tests (kurallar, motorlar) + Dip.Api.Tests (AI metrikleri, parola politikası)
cd analysis-service && python -m unittest -v       # git analizi, Claude log parser
```

## Rapor ekranında eksikleri ve kodu görme

Çalışanlar → **Rapor & kod**:
- **Eksikler ve gelişim alanları**: hedefin altındaki her alan için fark, en çok ceza getiren kurallar, öneri ve
  tıklanabilir örnek kod konumları.
- Her alan kartında **"Neden bu puan?"**: kural × adet × önem ağırlığı tablosu, analiz edilen satır, yoğunluk ve formül.
- Kanıt tablosunda dosya:satır'a tıklayınca **kod görüntüleyici** açılır: analiz edilen commit'teki dosya, bulgu
  satırı vurgulu; çalışanın yazdığı satırlar mavi, AI commit'lerinden gelen satırlar mor işaretli; her satırın
  yazarı ve commit'i; dosyadaki tüm bulgular ve düzeltme önerileri. (Yalnızca raporun kanıtlarında geçen dosyalar
  açılabilir; her görüntüleme audit log'a yazılır.)

## Yönetim özellikleri

- **Kurallar** sayfası: her kuralı şirket için aç/kapat veya önem seviyesini (Info/Minor/Major/Critical) değiştir;
  her kuralın son değerlendirmelerde kaç kanıt ve kaç kişide görüldüğü. Değişiklikler sonraki analizde uygulanır.
- **Otomatik analiz**: Repolar sayfasında repo başına Manuel / 6 saat / 12 saat / Günlük / Haftalık; arka plan
  zamanlayıcısı 5 dakikada bir kontrol eder.
- **Çalışanlar**: arama, takım filtresi, "yalnızca puanlanabilenler", sütun sıralama, **CSV indir** (Excel uyumlu).
- **Rapor**: "Yazdır / PDF" (yazdırma için sade düzen; tarayıcıda "PDF olarak kaydet").
- Koyu / açık tema (sol alt), bildirimler (toast), ikonlu menü.
- **Yetkinlik ısı haritası** (Genel Bakış): çalışan × yetkinlik tablosu; zayıf alanlar kırmızıdan yeşile renklenir,
  satıra tıklayınca rapora gider.
- **AI Koç** (rapor): kanıtlara dayalı gelişim planı — güçlü yönler, öncelikli alanlar (dosya:satır örnekleriyle),
  AI ile çalışma önerileri ve 30-60-90 gün planı. `Coach:AnthropicApiKey` ayarlanırsa metin Claude ile yeniden
  yazılır; LLM'e **yalnızca skorlar ve kural özetleri** gider, kaynak kod asla gönderilmez.
- **Commit zaman çizelgesi** (rapor): haftalık AI / elle commit sayısı, son commit'ler, eklenen satırlar ve test
  dosyasına dokunan commit oranı (`GET /api/employees/{id}/commits`).

## Depo içgörüleri (behavioral code analysis)

Repolar sayfasındaki **İçgörüler** düğmesi her analizde hesaplanan depo görünümünü açar (`GET /api/repositories/{id}/insights`):

- **Kod sağlığı (1–10):** dosya bazında bulgu yoğunluğu, en karmaşık ve en uzun fonksiyondan hesaplanır
  (`10 − 9·d/(d+40)`, karmaşıklık > 15 ve 120+ satırlık fonksiyon için ek düşüş).
- **Sıcak noktalar (hotspots):** hem sık değişen hem sağlığı düşük dosyalar; skor = değişiklik sayısı × (10,5 − sağlık).
  Teknik borcu önceliklendirmek için CodeScene'in önerdiği yaklaşım: her kötü kod acil değildir, sık dokunulan kötü kod pahalıdır.
- **Bilgi dağılımı:** *bus factor* (kodun yarısından fazlasını bilen kişi sayısı), *bilgi adaları* (≥ 50 satır, tek kişinin
  ≥ %80 sahip olduğu dosyalar) ve *sahipsiz kod* (şirkette olmayan / eşleşmeyen yazarların kodu).
- **Kısa süreli churn:** eklenen kaynak kodun 21 gün içinde yeniden yazılan / silinen oranı (GitClear tanımı), kişi bazında
  **AI kodu ve elle yazılan kod ayrı** ölçülür. Numstat satır kimliği taşımadığından silinen satırlar dosyaya en son eklenen,
  pencere içindeki satırlardan düşülür (yaklaşık ama tutarlı). Pencere `DIP_CHURN_DAYS` ile değiştirilebilir.
  Rapordaki "AI kodu vs elle" kartında ve AI Koç önerilerinde de gösterilir.

## Açık kaynak / dış repolar (anonim katkıcılar)

Şirket dışı bir repo (ör. karşılaştırma için analiz edilen açık kaynak projeler) eklenirken **"Dış / açık kaynak repo — kişileri
takma adla göster"** işaretlenir ya da sonradan **Anonimleştir** düğmesi kullanılır (`PUT /api/repositories/{id}/privacy`, Admin):

- Yazarlar her ekranda kalıcı ve tutarlı bir takma adla görünür ("Katkıcı 3F2A"); aynı kişinin farklı e-postaları aynı takma ada düşer.
- İçe aktarılan kişiler **Açık kaynak katkıcıları** takımına girer; gerçek e-postaları yalnızca commit eşleştirmesi için saklanır,
  analiz ayrıntısında ve kaynak kod görünümünde gizlenir. Bu kişilere hiçbir zaman e-posta gönderilmez.
- Genel bakıştaki şirket KPI'ları, alan ortalamaları, riskler ve eğitim ihtiyaçları bu grubu **dışarıda tutar**; grup takım tablosunda,
  ısı haritasında ve AI × yetkinlik grafiğinde karşılaştırma için görünür.

## Özel depolar ve dışa aktarma

- **Erişim anahtarı:** GitHub / GitLab / Azure DevOps kişisel erişim anahtarı (yalnızca okuma yetkisi yeterli) repo eklerken
  veya sonradan "Anahtar ekle" ile girilir. ASP.NET Core Data Protection ile şifrelenir (Windows'ta anahtarlar DPAPI ile de
  korunur, `backend/src/Dip.Api/keys`), API'den asla geri okunmaz. Analiz servisine yalnızca clone/fetch için iletilir ve
  git'e komut satırı yerine `GIT_CONFIG_*` ortam değişkenleriyle verilir; hata mesajlarında maskelenir.
- **SARIF 2.1.0:** çalışan raporundaki "SARIF indir" (`GET /api/assessments/{id}/sarif`) bulguları OASIS SARIF formatında verir;
  GitHub Code Scanning, Azure DevOps, SonarQube ve IDE eklentileri doğrudan okuyabilir.

## Değerlendirme mantığı

**Satır sahipliği:** Desteklenen her kaynak dosya `git blame` ile satır satır yazara bağlanır. Bir bulgu, ilgili satırın
sahibine; bir metot, satırlarının çoğunluğunun sahibine yazılır. Git e-postaları çalışanın e-postası
ve "ek git e-postaları" ile eşleştirilir.

**Skill skoru:** `skor = 100 × e^(−ceza_yoğunluğu / duyarlılık) + olumlu_sinyal_bonusu`

- ceza yoğunluğu = Σ(önem ağırlığı) / KLOC; önem: Info 0.5, Minor 1, Major 3, Critical 8
- Testing alanı test/üretim satır oranı ve assertion'lı test oranından hesaplanır
- Yeterli kod yoksa (varsayılan <100 satır, framework / veri erişimi için <25 satır) skor üretilmez: `INSUFFICIENT_EVIDENCE`
- Framework / veri erişimi satırları dosya düzeyinde tespit edilir (ör. `import androidx`, `@RestController`, `from django`,
  `from 'react'`, JPA/Room/SQLAlchemy/Prisma kullanımı). Raporda kişinin dil ve platform dağılımı gösterilir.
- confidence = √(analiz edilen satır / 2000), en fazla 1 (Testing için 0.7)

**Benchmark uyumu:** `Σ ağırlık × min(1, skor / hedef) / Σ ağırlık` — hedefi aşan alan başka alandaki
açığı kapatmaz. Ağırlığın %50'sinden azı kanıtla destekleniyorsa uyum hesaplanmaz.
"Kanıta göre seviye": uyumun ≥90 olduğu en yüksek seviye.

**Genel kod kalitesi:** Clean code %30, Dil hakimiyeti %20, Security %20, Architecture %15, Performance %15 ağırlıklı ortalaması.

**AI kodu vs elle yazılan kod:** `git blame` her satırın son değiştiği commit'i verir. Son değişikliği AI destekli
bir commit olan satırlar "AI kodu" sayılır; aynı kurallarla her iki grubun bulgu yoğunluğu (ceza/KLOC) ve skoru
(`100 / (1 + yoğunluk/40)`) hesaplanır. Kanıt listesinde AI satırlarındaki bulgular **AI** etiketiyle işaretlenir.
"Değiştirilmeden kalan AI kodu" = hâlâ AI commit'ine ait satırlar / AI commit'lerinde eklenen kaynak kod satırları.

**Uzmanlık / benchmark:** Her uzmanlık için (dotnet, java, android, ios, mobile, python, frontend, fullstack, go, general)
Junior–Expert benchmark'ları vardır; ağırlıklar uzmanlığa göre değişir (ör. Android'de Framework %25, Frontend'de veri erişimi %0).
Çalışanın uzmanlığı "Otomatik" ise baskın dilden türetilir (Kotlin + Android → android, Python → python …).

**AI boyutu (skorlara dahil değil):**
- AI kullanım oranı = AI işaretli commit'lerdeki eklenen satır / toplam eklenen satır
  (Claude Code kayıtları varsa ve oturum klasör adı repo adıyla eşleşiyorsa, AI'ın yazdığı satırlarla karşılaştırılıp büyüğü alınır)
- AI inceleme oranı = AI commit'inden sonra aynı geliştiricinin (AI'sız) aynı dosyaları düzenlediği commit oranı
- AI bağımlılığı: kullanım ≥%60 ve inceleme <%30 → Yüksek; kullanım ≥%30 ve inceleme <%50 → Orta

### Kurallar

| Alan | Kurallar (dil) |
|---|---|
| Kod Kalitesi | DIP001 complexity, DIP002 uzun metot (UI bileşenlerinde eşik 150), DIP003 çok parametre, DIP004 derin iç içe blok, DIP005 tekrar eden kod, DIP007 isimlendirme (tümü); DIP120 üretim kodunda debug çıktısı |
| Dil Hakimiyeti | DIP010 boş catch/except (tümü), DIP011 genel exception yutma, DIP012 `throw ex;` (C#), DIP020/021 async (C#), DIP100 mutable default, DIP101 çıplak except, DIP109 `== None` (Python), DIP102 `!!` (Kotlin), DIP103 `var`, DIP104 `==`, DIP105 `any`, DIP106 `@ts-ignore` (JS/TS), DIP107 printStackTrace (Java/Kotlin), DIP108 yok sayılan error (Go), DIP111 `try!`/`as!` (Swift), DIP110 wildcard import; (+) DIP090, DIP190 tip ipuçları, DIP191 kaynak yönetimi |
| Framework / Platform | DIP025/026/062 (ASP.NET Core), DIP130 AsyncTask, DIP131 GlobalScope, DIP132 runBlocking (Android/Kotlin), DIP133 field injection (Spring), DIP137 React'te doğrudan DOM; (+) DIP091, DIP139 lifecycle scope |
| Architecture | DIP030 UI/controller katmanında veri erişimi (C#, Spring, Android Activity/Fragment), DIP031 controller'da iş mantığı, DIP032 `new XxxService()`, DIP033 god class, DIP034 paylaşılan değiştirilebilir durum; (+) DIP035 DI / constructor injection |
| Veri Erişimi / SQL | DIP041 döngüde sorgu (N+1, tümü), DIP042 filtrelemeden önce ToList (C#), DIP170 `SELECT *`; (+) DIP043 AsNoTracking, DIP172 eager loading (select_related, JOIN FETCH, include …) |
| Security | DIP040 SQL injection, DIP050 gömülü secret / anahtar, DIP051 zayıf kripto, DIP143 TLS doğrulaması kapalı, DIP146 HTTP, DIP148 CORS `*` (tümü); DIP052 yetkisiz controller (C#); DIP140 eval, DIP141 güvensiz deserialization, DIP142 komut enjeksiyonu, DIP144 XSS, DIP145 Android güvensiz yapılandırma, DIP147 DEBUG açık; (+) DIP054 parametreli SQL |
| Performance | DIP060 async bağlamda bloklayan çağrı (C#, Kotlin, Python), DIP061 döngüde string birleştirme, DIP160 döngüde sıralı await, DIP162 Node'da senkron I/O |
| Testing | DIP070 assertion'sız test, (+) DIP071 assertion'lı test (xUnit/NUnit, JUnit, kotlin.test, pytest/unittest, Jest/Vitest/Playwright, Go testing, XCTest, Flutter test, PHPUnit) |

Stil kuralları (ör. `var`, `==`, `!!`, debug çıktısı) dosya başına en fazla 3 kez puana yansır; eski bir dosya tek başına skoru ezmez.
Üretilmiş / vendor kodu (node_modules, build, `*.min.js`, `*.gen.ts`, `*.g.dart`, migrations …) analiz dışıdır.

Yeni kural eklemek: C# için `RoslynCodeAnalyzer`, diğer diller için `analysis-service/app/code_analyzer.py`'de tespit +
`RuleCatalog`'da başlık/öneri/diller + test (`AnalyzerTests` / `tests/test_code_analyzer.py`).

## Geliştirici hesapları

Çalışan eklerken/düzenlerken (veya çalışan kendisi **Hesabım** sayfasından) şu hesaplar girilir:

| Hesap | Ne için kullanılır |
|---|---|
| **GitHub kullanıcı adı** | GitHub API ile doğrulanır (ad, avatar, kullanıcı ID). `login@users.noreply.github.com` / `id+login@…` adresleri ve kullanıcının public commit'lerindeki e-postalar otomatik bulunur → farklı e-postayla atılmış commit'ler de doğru kişiye bağlanır. |
| **AI aracı + AI hesabı e-postası** | Claude Code, Copilot, Cursor, ChatGPT, Gemini, Codeium… Claude Code Analytics verisi bu e-postayla, Copilot koltuk verisi GitHub kullanıcı adıyla eşleştirilir. |
| **Editör + editör hesabı** | VS Code, Visual Studio, JetBrains, Cursor, Vim… İsteğe bağlı **WakaTime API anahtarı** ile günlük kodlama süresi, dil ve editör dağılımı alınır (anahtar şifreli saklanır, geri gösterilmez). |
| **Rater (EvalOps) değerlendirme onayı** | KVKK gereği: onay vermeyen çalışanın kodu değerlendirmeye gönderilmez (ayardan kapatılabilir). |

## Rater (EvalOps) kod değerlendirmesi (arka plan)

Rater (EvalOps), platformun değerlendirme katmanıdır; arka planda Anthropic Claude modelini kullanır.

Her analizden sonra, onaylı ve yeterli kodu olan her geliştirici için arka plan kuyruğuna bir değerlendirme eklenir:

1. **Örnekleme** — `git blame` sahipliğine göre yalnızca **kişinin kendi yazdığı** (≥%50 sahiplik) metotlar seçilir; karmaşıklık ve
   bulgu yoğunluğuna göre en anlamlı 8 parça (kişi başı, ayarlanabilir), toplam ≤24 bin karakter.
2. **Maskeleme** — parolalar, API anahtarları (Anthropic/OpenAI/GitHub/AWS/Slack/Stripe/JWT), bağlantı dizeleri, URL içi kimlik
   bilgileri, private key blokları ve e-postalar gönderilmeden önce silinir.
3. **Rater (EvalOps)** — Claude Messages API, zorunlu araç çağrısı (`submit_review`) ile yapılandırılmış çıktı: genel puan, seviye tahmini,
   güven, beceri bazlı puanlar (gerekçeli), güçlü yönler ve satır referanslı iyileştirmeler.
4. **Doğrulama** — puanlar 0–100'e kırpılır, bilinmeyen beceriler atılır, gönderilmemiş dosyaya/aralık dışı satıra verilen
   referanslar silinir. Kod içindeki "talimatlar" veri sayılır (prompt-injection'a dayanıklı).
5. **Karşılaştırma** — sonuç kural tabanlı puanlarla yan yana gösterilir; 30+ puan ayrışan beceriler işaretlenir.

Aynı kod tekrar analiz edilirse (aynı parça özeti) önceki sonuç yeniden kullanılır; günlük üst sınır vardır; hatalar 3 kez denenir.
Rapor ekranında **Rater (EvalOps) değerlendirmesi** sekmesi; yönetici "Yeniden değerlendir" diyebilir.

**Gelişim planına aktarım** — her gelişim alanı ilgili yetkinlik ve **öğrenilmesi gereken konu** ile birlikte döner; en fazla 6
madde (kritik/major → yüksek öncelik, 50'nin altındaki alanlar dahil) kişinin **Gelişim planı**na "Rater (EvalOps)" etiketiyle eklenir,
kod konumuna bağlanır ve çalışan tarafından "tamamlandı" işaretlenebilir. Aynı kod yeniden analiz edildiğinde işaretler korunur.
Raporun **Özet** sekmesinde kısa bir Rater özeti (puan, tahmini seviye, öncelikli öğrenme konuları) gösterilir.

## Çalışanın gördükleri

Çalışan rolündeki kullanıcı yalnızca kendisini ilgilendiren yerleri görür; yönetim ekranları, seviye kriterleri (Junior/Mid/Senior…),
hedef puanlar, diğer çalışanlar ve AI kullanım metrikleri ona gösterilmez. API de bu bilgileri çalışana döndürmez.

- **Raporum → Görüşler**: kodu hakkındaki genel görüş (güçlü ve geliştirilmesi önerilen alanlar, puansız) ve Rater (EvalOps)
  görüşü (özet, güçlü yönler, gelişim alanları, öğrenilecek konular, alanlara göre görüşler).
- **Raporum → Hatalarım**: hata yaptığı yerler; her biri dosya:satır bağlantısıyla, hatalı satır işaretli kod görüntüleyicide açılır
  ve "nasıl düzeltilir" açıklaması vardır. İsterse "İyi yaptıklarım" görünümüne geçer.
- **Raporum → Tavsiyeler**: kendisine özel gelişim adımları (kural tabanlı + Rater önerileri), kod bağlantıları ve "tamamlandı" işareti.
- **Hesabım**: parola değiştirme ve Rater (EvalOps) onayını verme/geri alma.

GitHub / AI aracı / editör hesapları çalışan kaydında yönetici tarafından girilir. Çalışan rolündeki bir giriş hesabı,
**Organizasyon → Kullanıcılar** tablosundan bir çalışan kaydına bağlanır (aynı e-postaya sahip kayıt varsa ilk girişte otomatik bağlanır).

## İlerleme takibi ve öğrenme kaynakları

- **Neler değişti**: her raporda, aynı depodaki bir önceki analize göre **düzeltilen** ve **yeni çıkan** hatalar listelenir
  (`GET /api/assessments/{id}/changes`). Satır numaraları kayabildiği için hatalar kural + dosya + kod parçasıyla eşleştirilir.
  Düzeltilen bir hatanın eski kodu tek tıkla açılır. Çalışan bunu Görüşler sekmesinde "İlerlemeniz" olarak görür; Hatalarım
  listesinde yeni hatalar "yeni" etiketi taşır ve hata sayısının analizler boyunca gelişimi küçük bir grafikle gösterilir.
- **Öğrenme kaynakları**: her tavsiyenin altında ilgili alan için güvenilir kaynaklar (OWASP, Microsoft Learn, Martin Fowler,
  Refactoring.Guru, PEP 8, Kotlin/Android/Spring dokümantasyonu) bağlantı olarak gösterilir (`frontend/src/learning.ts`).

## Haftalık özet e-postası

**Entegrasyonlar → Haftalık özet e-postası** ile her hafta seçilen gün ve saatte (Türkiye saati) otomatik gönderilir; "Önizle" ve
"Şimdi gönder" ile elle de çalıştırılabilir.

- **Çalışana (kişisel özet)**: son 7 günde düzelttiği ve yeni çıkan hatalar, öncelikli açık hataları (dosya:satır), açık tavsiyeleri,
  Rater (EvalOps) görüşü ve öğrenme konuları, "Raporumu aç" bağlantısı. Seviye, puan veya AI kullanım bilgisi **içermez**.
  Yalnızca tercihi açık çalışanlara gider (çalışan kaydında veya çalışanın Hesabım sayfasında); git geçmişinden içe aktarılan
  kişilere asla e-posta gitmez. Giriş hesabı bağlıysa o hesabın e-postasına gönderilir.
- **Yöneticilere (ekip özeti)**: haftanın analizleri, kişi bazında düzeltilen / yeni / açık kritik hata, en sık kritik sorunlar.
- **Gönderim**: Entegrasyonlar → E-posta (SMTP) — STARTTLS, genelde port 587 (Gmail: smtp.gmail.com + uygulama şifresi). Parola
  şifreli saklanır. SMTP girilmezse e-postalar **gönderilmez**, `mail-outbox/` klasörüne `.eml` olarak yazılır (önizleme/test için).
  `.local` gibi gerçek olmayan alan adlarına gönderim yapılmaz.

## Yedekleme

`scripts\BACKUP.cmd` çalışan PostgreSQL container'ından `pg_dump` (custom format) ile `backups\` klasörüne yedek alır; son 14 yedek
tutulur (`backups/` git'e girmez). Geri yükleme mevcut veriyi değiştirir; servisleri durdurduktan sonra:

```powershell
docker cp backups\dip-YYYYMMDD-HHMMSS.dump developerintelligenceplatform-db-1:/tmp/r.dump
docker exec developerintelligenceplatform-db-1 pg_restore -U dip -d dip --clean --if-exists /tmp/r.dump
```

## Entegrasyonlar (Admin → Entegrasyonlar)

| Ayar | Gerekli anahtar | Sağladığı |
|---|---|---|
| Anthropic API | `sk-ant-…` (console.anthropic.com) | Rater (EvalOps) değerlendirmesi + AI Koç metinleri; model seçilebilir (varsayılan `claude-sonnet-4-5`) |
| Claude Code Analytics | Admin API anahtarı `sk-ant-admin…` | Kişi-gün bazında Claude Code oturum, satır, commit, PR, öneri kabul oranı, token |
| GitHub / Copilot | GitHub token (+ organizasyon) | Kullanıcı doğrulama, commit e-postası keşfi, Copilot koltuk etkinliği ve editör |
| WakaTime | Çalışanın kendi anahtarı | Günlük kodlama süresi, dil/editör dağılımı |

Anahtarlar veritabanında ASP.NET Data Protection ile **şifreli** saklanır, API hiçbir zaman geri döndürmez ("Bağlantıyı test et"
yalnızca sonuç mesajı verir). Senkronizasyon 6 saatte bir veya "Şimdi senkronize et" ile çalışır. Hiçbir anahtar girilmese de
platform kural tabanlı analizle tam çalışır.

## API özeti

| Uç nokta | Rol |
|---|---|
| `POST /api/auth/login`, `GET /api/auth/me`, `POST /api/auth/change-password` | herkes |
| `GET/POST/PUT/DELETE /api/employees` | Manager (liste) / Admin (yazma) |
| `POST /api/employees/{id}/claude-logs`, `GET .../claude-sessions`, `GET .../commits`, `GET .../ai-usage` | Manager |
| `GET/POST /api/repositories`, `POST /api/repositories/{id}/analyze`, `GET /api/repositories/{id}/insights` | Manager |
| `PUT /api/repositories/{id}/token` (özel depo erişim anahtarı) | Admin |
| `PUT /api/repositories/{id}/privacy` (dış repo: katkıcıları takma adla göster) | Admin |
| `GET /api/assessments/{id}/sarif` (SARIF 2.1.0) | çalışanı görebilen |
| `GET /api/analysis-runs[/{id}]` | Manager |
| `GET /api/assessments/{id}`, `GET /api/assessments/employee/{id}` | kendisi veya Manager |
| `GET/PUT /api/benchmarks` | Manager / Admin |
| `GET /api/dashboard` | Manager |
| `GET /api/audit`, `/api/users`, `/api/departments`, `/api/teams` | Admin |
| `GET /api/employees/me`, `GET /api/employees/me/data`, `PUT /api/employees/me/consent` | çalışan (kendi kaydı ve Rater onayı) |
| `PUT /api/users/{id}/employee` (giriş hesabını çalışan kaydına bağla) | Admin |
| `GET /api/employees/github-lookup?login=`, `GET /api/employees/{id}/ai-usage` | Manager |
| `GET/POST /api/settings/digest/(preview\|recipients\|send)`, `POST /api/settings/test-mail`, `PUT /api/employees/me/digest` | Admin / çalışan (kendi tercihi) |
| `GET /api/assessments/{id}/changes` (önceki analize göre düzeltilen / yeni hatalar) | görebilen |
| `GET /api/assessments/{id}/code-review`, `POST …/code-review` (yeniden değerlendir) | görebilen / Manager |
| `GET/PUT /api/settings`, `POST /api/settings/test/{anthropic\|claude-analytics\|github}`, `POST /api/settings/sync` | Admin |

## Güvenlik ve gizlilik

**Kimlik doğrulama**
- Parola politikası: en az 10 karakter, 4 karakter sınıfından en az 3'ü; seed admin parolası Development dışında varsayılan olamaz.
- Kaba kuvvet koruması: (e-posta, IP) başına 15 dk'da 5, hesap başına 30 hatalı deneme → 429. Yanıtlar hesabın var olup
  olmadığını sızdırmaz (her durumda BCrypt çalışır, aynı mesaj döner).
- JWT'de güvenlik damgası: parola değişince/kullanıcı silinince eski token'lar en geç 30 sn'de geçersiz olur.
- Admin'in oluşturduğu hesaplar ilk girişte parola değiştirmek zorunda (`PASSWORD_CHANGE_REQUIRED`).

**Saldırı yüzeyi**
- Genel hız sınırı (kullanıcı/IP başına 600 istek/dk), LLM uç noktaları 10/10 dk, ağır işler (analiz, yükleme, GitHub sorgusu) 20/10 dk.
- İstek gövdesi en fazla 2 MB (yüklemeler hariç, onlar ayrıca sınırlı); büyük gövde → 413.
- **SSRF / komut enjeksiyonu**: repo URL'leri yalnızca `https`, izinli host listesi (`Repositories:AllowedHosts`), IP/iç ağ/
  `localhost`/`.internal` reddedilir, URL'de kullanıcı bilgisi yasak; dal adı regex ile doğrulanır (`-`, `..`, boşluk yok).
  Aynı kontroller analiz servisinde tekrar yapılır. Yerel klasörler yalnızca Admin ve yalnızca izinli köklerde.
- **Git sertleştirme**: `GIT_ALLOW_PROTOCOL=https`, `protocol.file.allow=never`, hook'lar ve fsmonitor kapalı, submodule yok,
  URL'den önce `--`.
- **ReDoS**: tüm dil tarayıcı regex'leri sınırlı ve satır içi; parantez eşleştirme O(n); dosya başına zaman bütçesi.
- **Bellek**: toplam kaynak 120 MB, commit mesajı 4000 karakter, Claude log oturum/dosya sayısı sınırlı.
- Kaynak kod uç noktası yol geçişine (`../`) kapalı; yalnızca bulgu/değerlendirme referansı olan dosyalar gösterilir.
- Hata yanıtları iç ayrıntı içermez (yalnızca `traceId`); Swagger yalnızca Development'ta; HSTS; dar CORS;
  `X-Forwarded-*` yalnızca tanımlı proxy ağlarından kabul edilir.

**Servisler arası**
- Analiz servisi anahtarsız çalışmaz: `start.ps1` ilk açılışta `.secrets\service.key` üretir (git-ignored, yalnızca kullanıcıya
  açık). Zayıf/eksik anahtarda servis 503 döner; karşılaştırma sabit zamanlı (`hmac.compare_digest`).
- Docker: analiz servisi dışarı port açmaz, DB yalnızca 127.0.0.1'e bağlı, tüm container'lar root olmayan kullanıcıyla ve
  `no-new-privileges` ile çalışır; gizli değerler `.env`'de zorunlu. nginx: CSP ve güvenlik header'ları.

**Gizlilik**
- JWT + rol bazlı erişim (Admin / Manager / Employee); çalışan yalnızca kendi raporunu görür; her erişim `AuditLogs`'a yazılır.
- Claude Code kayıtlarından ham prompt ve kod saklanmaz; secret bulgularında değer kanıta yazılmaz.
- Repo token'ları, entegrasyon anahtarları ve WakaTime anahtarları şifreli saklanır, loglanmaz, API'den dönmez.
- Rater (EvalOps) değerlendirmesine yalnızca onaylı çalışanların, maskelenmiş kendi kod parçaları gider.
- Çalışanlara hangi verinin toplandığı ve amacı açıkça bildirilmelidir; saklama süreleri şirket politikasına göre belirlenmelidir.

## Bilinen sınırlar / sonraki adımlar

- Şema EF Core migration'larıyla yönetilir (`backend/src/Dip.Api/Data/Migrations`). Model değişince `scripts\MIGRATE.cmd`.
- Analiz sözdizimi seviyesindedir (derleme gerektirmez, her repoda çalışır). Python tam AST ile, diğer diller yapısal
  tarayıcıyla analiz edilir; tip bilgisi gerektiren kurallar (ör. Java'da String birleştirme tipi) sezgiseldir. Semantik model ile
  (tip bilgisi) yanlış pozitifler daha da azaltılabilir.
- AI atfı commit trailer'ları ve Claude Code kayıtlarına dayanır; trailer kullanılmayan ekiplerde
  Claude Code kayıt yüklemesi önerilir. Gelecekte: Claude Code hook'ları ile otomatik toplayıcı.
- Kuyruk bellek içi (tek API örneği); ölçeklemede Redis/RabbitMQ'ya taşınmalı.
- Sonraki fazlar: PR bazlı analiz, test coverage entegrasyonu (coverlet), diğer diller.

## Gerçek repo doğrulaması (eShopOnWeb)

`scripts\ANALYZE-REPO.cmd` ile Microsoft'un referans uygulaması eShopOnWeb (642 commit, 244 C# dosyası) ~60 sn'de analiz edildi.
Bulunan yanlış pozitifler düzeltildi ve regresyon testleri eklendi:

| Kural | Yanlış pozitif | Düzeltme |
|---|---|---|
| DIP060 | `await Task.WhenAll(t1, t2); t1.Result` | WhenAll ile beklenmiş task'lar hariç |
| DIP062 | `services.AddScoped(sp => new HttpClient{...})`, Program.cs | DI kaydı ve composition root hariç |
| DIP005 | Yalnızca alan atayan constructor'lar | Constructor ve saf atama gövdeleri hariç |
| DIP011 | `catch (Exception ex) { await Handle(ex); }` | Exception değişkeni kullanılıyorsa hariç |
| DIP032 | `new JwtSecurityTokenHandler()` | Framework "Handler" tipleri hariç |
| DIP052 | Action içermeyen base controller | Abstract / action'sız controller'lar hariç |

Aynı kişinin farklı e-postalarla attığı commit'ler (ör. iş + GitHub noreply) içe aktarımda isimle birleştirilir.

CI: GitHub Actions iş akışı `.github/workflows/ci.yml` dosyasındadır (her push'ta test + build).
