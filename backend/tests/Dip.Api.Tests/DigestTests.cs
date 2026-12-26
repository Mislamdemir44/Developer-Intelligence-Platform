using Dip.Api.Services;
using Xunit;

namespace Dip.Api.Tests;

public class DigestTests
{
    private static EmployeeDigestModel Employee(int analyses = 1, int fixedCount = 3, int added = 1) => new(
        "Ayşe <script>alert(1)</script>", new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 8), analyses, fixedCount, added, 12,
        new[] { new DigestItem("SQL injection riski", null, "src/A.cs:64", "Critical") },
        new[] { new DigestItem("'throw ex;' stack trace'i kaybediyor", null, "src/B.cs:49") },
        new[] { new DigestItem("Güvenlik alanını güçlendirin") }, 4,
        "Hata yönetimi tutarlı.", new[] { "Parametreli sorgular" }, "http://localhost:5173/employees/1");

    [Fact]
    public void Employee_mail_is_html_encoded_and_has_the_essentials()
    {
        var mail = DigestTemplates.Employee("ayse@sirket.com", Employee());
        Assert.Equal("ayse@sirket.com", mail.To);
        Assert.Contains("3 hata düzeltildi, 1 yeni", mail.Subject);
        Assert.DoesNotContain("<script>", mail.Html);
        Assert.Contains("&lt;script&gt;", mail.Html);
        Assert.Contains("src/A.cs:64", mail.Html);
        Assert.Contains("Parametreli sorgular", mail.Html);
        Assert.Contains("http://localhost:5173/employees/1", mail.Html);
        Assert.Contains("Raporunuz: http://localhost:5173/employees/1", mail.Text);
    }

    [Fact]
    public void Employee_mail_has_no_level_or_score_vocabulary()
    {
        var mail = DigestTemplates.Employee("a@b.com", Employee());
        foreach (var word in new[] { "Senior", "Junior", "Mid ", "Expert", "seviye", "/100", "puan", "hedef" })
        {
            Assert.DoesNotContain(word, mail.Html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(word, mail.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void A_week_without_analysis_still_reminds_the_open_advice()
    {
        var mail = DigestTemplates.Employee("a@b.com", Employee(analyses: 0));
        Assert.Equal("Haftalık özetiniz: 4 açık tavsiye", mail.Subject);
        Assert.Contains("yeni bir analiz yapılmadı", mail.Html);
    }

    [Fact]
    public void Manager_mail_lists_people_and_rejects_script_links()
    {
        var model = new ManagerDigestModel(new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 8), 5, 1, 2, 4, 6,
            new[] { new ManagerDigestRow("Ahmet", 3, 1, 1, "http://x/employees/1"), new ManagerDigestRow("Zeynep", 1, 5, 0, "javascript:alert(1)") },
            new[] { new DigestItem("SQL injection riski", "3 yerde") }, 2, "http://x/");
        var mail = DigestTemplates.Manager("m@sirket.com", model);
        Assert.Contains("2 kişi, 4 düzeltme, 6 yeni hata", mail.Subject);
        Assert.Contains("Zeynep", mail.Html);
        Assert.DoesNotContain("javascript:", mail.Html);
        Assert.Contains("1 analiz başarısız", mail.Html);
    }

    [Theory]
    [InlineData("ali@sirket.com", true)]
    [InlineData("ornek.kullanici@gmail.com", true)]
    [InlineData("admin@dip.local", false)]
    [InlineData("x@host", false)]
    [InlineData("not-an-address", false)]
    [InlineData("", false)]
    public void Only_real_addresses_are_mailed(string address, bool expected) =>
        Assert.Equal(expected, MailSender.IsDeliverable(address));

    [Fact]
    public void Weekly_schedule_fires_once_on_the_configured_day_and_hour()
    {
        var monday9 = new DateTime(2026, 10, 5, 9, 15, 0);           // Monday
        Assert.True(DigestWorker.IsDue(monday9, 1, 9, null));
        Assert.True(DigestWorker.IsDue(monday9, 1, 9, monday9.AddDays(-7)));
        Assert.False(DigestWorker.IsDue(monday9, 1, 9, monday9.AddMinutes(-5)));   // already sent today
        Assert.False(DigestWorker.IsDue(monday9.AddHours(-2), 1, 9, null));          // too early
        Assert.False(DigestWorker.IsDue(monday9.AddDays(1), 1, 9, null));            // wrong day
    }
}
