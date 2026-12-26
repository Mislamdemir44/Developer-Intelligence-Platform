using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Dip.Api.Auth;

/// <summary>
/// Turkish summaries, the required role and the 401/403 responses for every endpoint in the Swagger UI.
/// Kept in one table so the API reference stays complete without XML doc comments on each action.
/// </summary>
public sealed class SwaggerDocs : IOperationFilter, IDocumentFilter
{
    private static readonly Dictionary<string, string> Summaries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["POST api/analysis-runs/{id}/import-authors"] = "Analizde bulunan git yazarlarını çalışan olarak içe aktarır",
        ["GET api/analysis-runs"] = "Analiz çalıştırmalarını listeler",
        ["GET api/analysis-runs/{id}"] = "Bir analiz çalıştırmasının ayrıntısı ve durumu",
        ["GET api/assessments/{id}/source"] = "Bulgunun geçtiği kaynak kodu (dosya + satır) getirir",
        ["GET api/assessments/{id}/changes"] = "Önceki analize göre neler değişti: düzeltilen ve yeni hatalar",
        ["GET api/assessments/employee/{employeeId}"] = "Çalışanın değerlendirme geçmişi (çalışan yalnızca kendini görür)",
        ["GET api/assessments/{id}"] = "Değerlendirme raporu (çalışana daraltılmış görünüm döner)",
        ["GET api/assessments/{id}/code-review"] = "Rater (EvalOps) kod incelemesi sonucu",
        ["POST api/assessments/{id}/code-review"] = "Rater (EvalOps) incelemesini başlatır / yeniler",
        ["GET api/assessments/{id}/coach"] = "Yönetici için koçluk notları",
        ["GET api/assessments/{id}/sarif"] = "Bulguları SARIF 2.1.0 olarak dışa aktarır (CI / güvenlik araçları için)",
        ["POST api/assessments/recommendations/{id}/toggle"] = "Bir tavsiyeyi tamamlandı / açık olarak işaretler",
        ["GET api/audit"] = "Denetim kaydı (kim, ne zaman, ne yaptı)",
        ["POST api/auth/login"] = "Giriş yapar, JWT döndürür (deneme sayısı sınırlıdır)",
        ["GET api/auth/me"] = "Oturumdaki kullanıcının bilgisi ve rolü",
        ["POST api/auth/change-password"] = "Parolayı değiştirir; eski oturumlar geçersiz olur",
        ["GET api/benchmarks"] = "Seviye kriterleri (Junior / Mid / Senior / Expert eşikleri)",
        ["GET api/benchmarks/skills"] = "Yetkinlik alanları ve ağırlıkları",
        ["PUT api/benchmarks/{id}"] = "Bir seviye kriterini günceller",
        ["GET api/dashboard"] = "Yönetici paneli özeti: dağılımlar, eğilimler, riskler",
        ["GET api/departments"] = "Departmanları listeler",
        ["POST api/departments"] = "Departman ekler",
        ["DELETE api/departments/{id}"] = "Departmanı siler",
        ["GET health"] = "Sağlık kontrolü (kimlik doğrulama gerekmez)",
        ["GET api/employees"] = "Çalışanları listeler",
        ["POST api/employees"] = "Çalışan ekler",
        ["GET api/employees/{id}"] = "Çalışan ayrıntısı (çalışan yalnızca kendi kimlik bilgisini görür)",
        ["PUT api/employees/{id}"] = "Çalışanı ve bağlı hesaplarını günceller",
        ["DELETE api/employees/{id}"] = "Çalışanı siler",
        ["GET api/employees/me"] = "Oturumdaki çalışanın kimliği",
        ["GET api/employees/me/data"] = "Çalışanın kendi verisinin dökümü (KVKK erişim hakkı)",
        ["PUT api/employees/me/consent"] = "Çalışan analiz onayını verir / geri çeker",
        ["PUT api/employees/me/digest"] = "Haftalık özet e-postası tercihini değiştirir",
        ["GET api/employees/github-lookup"] = "GitHub kullanıcı adından profil bilgisi bulur",
        ["GET api/employees/{id}/ai-usage"] = "AI asistan kullanım metrikleri (yalnız yönetici)",
        ["POST api/employees/{id}/claude-logs"] = "AI asistan oturum kayıtlarını yükler",
        ["GET api/employees/{id}/commits"] = "Çalışanın commit geçmişi",
        ["GET api/employees/{id}/claude-sessions"] = "AI asistan oturumlarını listeler",
        ["GET api/meta/account-options"] = "Hesap eşleştirme seçenekleri (sağlayıcılar)",
        ["GET api/repositories"] = "Repoları listeler",
        ["POST api/repositories"] = "Repo ekler (yalnız https ve izinli host)",
        ["DELETE api/repositories/{id}"] = "Repoyu siler",
        ["PUT api/repositories/{id}/token"] = "Özel repo erişim token'ını şifreli kaydeder",
        ["PUT api/repositories/{id}/privacy"] = "Dış / açık kaynak repo: katkıcıları takma adla gösterir (geri alınamaz)",
        ["GET api/repositories/{id}/insights"] = "Repo içgörüleri: bus factor, bilgi adaları, dil dağılımı",
        ["PUT api/repositories/{id}/schedule"] = "Otomatik analiz zamanlamasını ayarlar",
        ["POST api/repositories/{id}/analyze"] = "Repo analizini başlatır",
        ["GET api/rules"] = "Kural kataloğu (68 kural, OWASP / CWE eşlemesiyle)",
        ["PUT api/rules/{id}"] = "Kuralı açar / kapatır veya önem derecesini değiştirir",
        ["GET api/settings"] = "Entegrasyon ayarları (gizli değerler yalnızca 'tanımlı' olarak döner)",
        ["PUT api/settings"] = "Entegrasyon ayarlarını kaydeder",
        ["POST api/settings/test/{integration}"] = "Bir entegrasyonun bağlantısını test eder",
        ["POST api/settings/test-mail"] = "Deneme e-postası gönderir",
        ["GET api/settings/digest/preview"] = "Haftalık özet e-postasının önizlemesi",
        ["GET api/settings/digest/recipients"] = "Haftalık özeti alacak kişiler",
        ["POST api/settings/digest/send"] = "Haftalık özeti şimdi gönderir",
        ["POST api/settings/sync"] = "Dış kaynaklardan (WakaTime vb.) veriyi şimdi senkronize eder",
        ["POST api/teams"] = "Takım ekler",
        ["DELETE api/teams/{id}"] = "Takımı siler",
        ["GET api/users"] = "Kullanıcıları listeler",
        ["POST api/users"] = "Kullanıcı ekler",
        ["PUT api/users/{id}/employee"] = "Kullanıcı girişini bir çalışana bağlar",
        ["DELETE api/users/{id}"] = "Kullanıcıyı siler",
    };

    private static readonly Dictionary<string, string> Tags = new()
    {
        ["Auth"] = "Giriş, oturum, parola",
        ["Assessments"] = "Değerlendirme raporları, bulgular, Rater (EvalOps), SARIF",
        ["AnalysisRuns"] = "Analiz çalıştırmaları",
        ["Repositories"] = "Repo yönetimi ve analiz",
        ["Employees"] = "Çalışanlar ve çalışanın kendi verisi",
        ["Dashboard"] = "Yönetici paneli",
        ["Benchmarks"] = "Seviye kriterleri",
        ["Rules"] = "Statik analiz kural kataloğu",
        ["Settings"] = "Entegrasyonlar, e-posta, haftalık özet",
        ["Users"] = "Kullanıcı hesapları",
        ["Departments"] = "Departmanlar",
        ["Teams"] = "Takımlar",
        ["Audit"] = "Denetim kaydı",
        ["Meta"] = "Yardımcı listeler",
        ["Health"] = "Sağlık kontrolü",
    };

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var api = context.ApiDescription;
        var key = $"{api.HttpMethod} {api.RelativePath?.Split('?')[0]}";
        if (Summaries.TryGetValue(key, out var summary)) operation.Summary ??= summary;

        var metadata = api.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || api.RelativePath == "health")
        {
            operation.Security = new List<OpenApiSecurityRequirement>();   // no lock icon
            AppendRole(operation, "Herkese açık");
            return;
        }

        var policies = metadata.OfType<IAuthorizeData>().Select(a => a.Policy).ToList();
        var role = policies.Contains(Policies.Admin) ? "Admin"
            : policies.Contains(Policies.Manager) ? "Yönetici veya Admin"
            : "Giriş yapmış her kullanıcı";
        AppendRole(operation, role);
        operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Token yok veya geçersiz" });
        if (role != "Giriş yapmış her kullanıcı" || key.Contains("{"))
            operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Bu işlem için yetkiniz yok" });
    }

    public void Apply(OpenApiDocument doc, DocumentFilterContext context) =>
        doc.Tags = Tags.Select(t => new OpenApiTag { Name = t.Key, Description = t.Value }).ToList();

    private static void AppendRole(OpenApiOperation operation, string role) =>
        operation.Description = string.IsNullOrEmpty(operation.Description)
            ? $"**Yetki:** {role}"
            : $"{operation.Description}\n\n**Yetki:** {role}";
}
