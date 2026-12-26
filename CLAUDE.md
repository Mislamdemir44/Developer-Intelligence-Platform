# Developer Intelligence Platform (DIP) — Claude için proje rehberi

Geliştiricilerin yetkinliğini kendi yazdıkları koddan, kanıta dayalı (dosya + satır) ölçen platform. Arayüz ve tüm kullanıcı
metinleri **Türkçe**; kod, tanımlayıcılar ve kod yorumları İngilizce.

## Yapı

| Klasör | Teknoloji | İçerik |
|---|---|---|
| `backend/src/Dip.Api` | ASP.NET Core, .NET 10, EF Core 8 + Npgsql, JWT, Serilog | REST API, yetkilendirme, puanlama hattı, arka plan işleri, e-posta |
| `backend/src/Dip.Analysis` | C#, Roslyn 4.11 | C# kural motoru, skor motoru (`SkillEngine`), kural kataloğu (`RuleCatalog`, 68 kural), Rater (`CodeReview.cs`), `FindingDiff` |
| `backend/tests/*` | xUnit | `Dip.Analysis.Tests`, `Dip.Api.Tests` |
| `analysis-service/app` | Python 3.11, FastAPI | git geçmişi + blame (`git_analyzer.py`), çok dilli tarayıcı (`code_analyzer.py`), Claude Code log ayrıştırıcı |
| `analysis-service/tests` | unittest | |
| `frontend/src` | React 18 + TypeScript 5.6 + Vite 5, React Router 6, Recharts | `pages/`, `components/`, `api.ts`, `labels.ts`, `styles.css` |
| `scripts/` | PowerShell (+ `.cmd` kısayolları) | START, VERIFY, CYCLE, CHECK, MIGRATE, BACKUP, ANALYZE-* |

## Komutlar (Windows)

- Sistemi başlat: `START.cmd` → web http://localhost:5173, API http://localhost:5080 (Swagger: `/swagger`, yalnızca Development)
- Derle + tüm testler: `scripts\VERIFY.cmd` → `logs\verify.log`
- Tam tur (verify → start → demo → gerçek repo analizi → sağlık/saldırı kontrolü): `scripts\CYCLE.cmd` → `logs\test-report.txt`
- Yalnız backend: `dotnet build backend/DeveloperIntelligencePlatform.sln`, `dotnet test backend/DeveloperIntelligencePlatform.sln`
- Python testleri: `cd analysis-service; .\.venv\Scripts\python.exe -m unittest discover -s tests -t .`
- Frontend tip kontrolü: `cd frontend; npx tsc -p tsconfig.json --noEmit`
- Model değişince migration: `scripts\MIGRATE.cmd` (çalışan API'yi durdurur, `Data/Migrations` altına yeni migration üretir)
- Demo giriş (yalnızca yerel geliştirme): `admin@dip.local` / `Admin123!`

Bir değişiklikten sonra en azından VERIFY çalıştırın; API veya güvenlikle ilgili değişikliklerde CYCLE (65 kontrol) çalıştırın.

## Değişmemesi gereken kurallar

**Çalışan (Employee rolü) yalnızca kendi raporunu görür:** görüşler, hata yaptığı yerler (dosya:satır) ve tavsiyeler.
- Çalışana **seviye (Junior/Mid/Senior/Expert), seviye kriterleri, hedef, puan, AI kullanım metriği** gösterilmez; API de döndürmez.
  `AnalysisController.EmployeeView`, `GetCodeReview` (çalışan dalı), `History` (çalışan dalı), `Source` (çalışan dalı) bunu sağlar.
  Metinler `EmployeeText.Clean` ile süzülür. Yeni bir uç nokta eklerken çalışan için ayrı, daraltılmış yanıt düşünün.
- Yönetici uç noktalarına `[Authorize(Policy = Policies.Manager)]`, kişi verisine erişimde `User.CanViewEmployee(id)` zorunlu.
- Çalışan kendi bağlı hesaplarını (GitHub / AI hesabı) değiştiremez; kimlik eşleştirmesini etkiler. Yalnız onay ve e-posta tercihi değişir.

**Rater (EvalOps):** LLM ile ikinci görüş. Arayüzde ve çalışana giden hiçbir metinde Claude / Anthropic / model adı geçmez
(yalnızca yöneticinin Entegrasyonlar sayfasında anahtar alanı için "Anthropic API" yazar). Kod parçaları gönderilmeden önce
`SecretRedactor` ile maskelenir; model çıktısı `CodeReviewValidator.Normalize` ile doğrulanır.

**Gizli bilgiler:** API anahtarları, repo token'ları, SMTP parolası, WakaTime anahtarı Data Protection ile şifreli saklanır,
**asla** loglanmaz ve API'den döndürülmez (yalnızca "configured: true/false").

**Güvenlik sertleştirmesi korunmalı:** repo URL doğrulaması (yalnız https, izinli host, iç ağ/IP yok), git `safe_env`,
ReDoS'a dayanıklı regex'ler (sınırlı, satır içi, timeout), istek boyutu/hız sınırları, giriş kısıtlama (`LoginThrottle`),
güvenlik damgası ile token iptali, analiz servisi anahtarı (`.secrets/service.key`).

**Açık kaynak / dış repolar:** `GitRepository.AnonymizeAuthors` açıkken şirket dışı yazarlar her yerde takma adla
("Katkıcı 3F2A", `AuthorAlias`) görünür; içe aktarılanlar "Açık kaynak katkıcıları" takımına girer, gerçek e-postaları yalnızca eşleştirme için
`GitEmails`'te kalır, API'de gizlenir. Panodaki şirket KPI'ları bu grubu dışarıda tutar (yalnız karşılaştırma).

**E-posta:** Haftalık özet yalnızca tercihi açık çalışanlara ve yöneticilere gider; git geçmişinden içe aktarılan kişilere asla.
SMTP yoksa `mail-outbox/` klasörüne `.eml` yazılır.

## Puanlama (değiştirirken README ile tutarlı tutun)

- Alan skoru: `100 / (1 + yoğunluk / H)`, yoğunluk = Σ ağırlık / KLOC (en az 0,3), ağırlık Kritik 8 / Önemli 3 / Düşük 1 / Bilgi 0,5,
  `H` (skoru yarıya indiren yoğunluk) Güvenlik/Veri/Performans 12, Mimari/Framework 15, Dil 20, Kod kalitesi 30; olumlu sinyal bonusu en fazla +10.
- Test skoru ayrı formül (`SkillEngine.EvaluateTesting`). 100 satırdan az üretim kodu → "Yetersiz kanıt".
- Yeni kural: `RuleCatalog`'a kimlik/başlık/öneri/diller ekleyin, tespiti C# için `RoslynCodeAnalyzer`, diğer diller için
  `code_analyzer.py` içine yazın, iki tarafta da test ekleyin.

## Çalışma şekli

- Kullanıcıya görünen her metin Türkçe; mevcut ton ve terimleri kullanın (`labels.ts`).
- Arayüz telefon (375px) genişliğinde yana kaymamalı.
- Büyük değişiklikten önce kısa plan, sonra küçük ve test edilmiş adımlar.
