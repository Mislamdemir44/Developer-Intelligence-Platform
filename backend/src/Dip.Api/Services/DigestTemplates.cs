using System.Globalization;
using System.Net;
using System.Text;

namespace Dip.Api.Services;

public sealed record DigestItem(string Title, string? Detail = null, string? Location = null, string? Severity = null);

/// <summary>Weekly summary for one employee. Contains no levels, scores or AI-usage data (same rules as the employee report).</summary>
public sealed record EmployeeDigestModel(
    string Name, DateOnly From, DateOnly To, int AnalysesThisWeek, int Fixed, int Added, int OpenMistakes,
    IReadOnlyList<DigestItem> TopMistakes, IReadOnlyList<DigestItem> FixedItems, IReadOnlyList<DigestItem> OpenAdvice, int OpenAdviceCount,
    string? RaterSummary, IReadOnlyList<string> LearnTopics, string ReportUrl);

public sealed record ManagerDigestRow(string Name, int Fixed, int Added, int OpenCritical, string Url);

/// <summary>Weekly team summary for managers / admins.</summary>
public sealed record ManagerDigestModel(
    DateOnly From, DateOnly To, int RunsCompleted, int RunsFailed, int EmployeesAnalyzed, int TotalFixed, int TotalAdded,
    IReadOnlyList<ManagerDigestRow> People, IReadOnlyList<DigestItem> TopRisks, int ReviewsCompleted, string DashboardUrl);

/// <summary>
/// HTML + plain-text bodies of the weekly e-mails. Table layout and inline styles only (what e-mail clients render reliably);
/// every dynamic value is HTML-encoded.
/// </summary>
public static class DigestTemplates
{
    private static readonly CultureInfo Tr = TurkishCulture();

    private static CultureInfo TurkishCulture()
    {
        try { return CultureInfo.GetCultureInfo("tr-TR"); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }   // invariant-globalization hosts
    }
    private const string Brand = "#4f46e5";
    private const string Ink = "#111827";
    private const string Muted = "#6b7280";
    private const string Line = "#e5e7eb";
    private const string Good = "#15803d";
    private const string Bad = "#b91c1c";

    public static string Range(DateOnly from, DateOnly to) => $"{from.ToString("d MMMM", Tr)} – {to.ToString("d MMMM yyyy", Tr)}";

    public static OutgoingMail Employee(string to, EmployeeDigestModel m)
    {
        var subject = m.AnalysesThisWeek == 0
            ? $"Haftalık özetiniz: {m.OpenAdviceCount} açık tavsiye"
            : m.Fixed == 0 && m.Added == 0
                ? $"Haftalık özetiniz: {m.OpenMistakes} açık hata, {m.OpenAdviceCount} tavsiye"
                : $"Haftalık özetiniz: {m.Fixed} hata düzeltildi, {m.Added} yeni";
        var b = new StringBuilder();
        b.Append(Header($"Merhaba {m.Name},", $"{Range(m.From, m.To)} haftasının özeti"));

        if (m.AnalysesThisWeek == 0)
            b.Append(Paragraph("Bu hafta kodunuz için yeni bir analiz yapılmadı. Açık tavsiyeleriniz aşağıda."));
        else
        {
            b.Append(Stats(("Düzeltilen hata", m.Fixed.ToString(), Good), ("Yeni hata", m.Added.ToString(), m.Added > 0 ? Bad : Ink),
                ("Açık hata", m.OpenMistakes.ToString(), Ink)));
            var verdict = m.Fixed > m.Added ? "Güzel ilerleme: bu hafta hata sayınız azaldı."
                : m.Added > m.Fixed ? "Bu hafta yeni hatalar düzeltilenlerden fazla; aşağıdaki öncelikli hatalara göz atın."
                : "Bu hafta hata sayınız değişmedi.";
            b.Append(Paragraph(verdict));
        }

        if (m.FixedItems.Count > 0) b.Append(Section("Düzelttikleriniz", m.FixedItems, "✓"));
        if (m.TopMistakes.Count > 0) b.Append(Section("Öncelikli hatalarınız", m.TopMistakes, "•"));
        if (m.OpenAdvice.Count > 0)
            b.Append(Section($"Size özel tavsiyeler ({m.OpenAdviceCount} açık)", m.OpenAdvice, "→"));
        if (!string.IsNullOrWhiteSpace(m.RaterSummary) || m.LearnTopics.Count > 0)
        {
            b.Append(SectionTitle("Rater (EvalOps) görüşü"));
            if (!string.IsNullOrWhiteSpace(m.RaterSummary)) b.Append(Paragraph(m.RaterSummary!));
            if (m.LearnTopics.Count > 0)
                b.Append(Paragraph("Öğrenmeniz önerilen konular: " + string.Join(", ", m.LearnTopics)));
        }
        b.Append(Button("Raporumu aç", m.ReportUrl));
        var html = Wrap(subject, b.ToString(), "Bu e-postayı haftalık özet tercihiniz açık olduğu için aldınız. Hesabım sayfasından kapatabilirsiniz.");

        var t = new StringBuilder();
        t.AppendLine($"Merhaba {m.Name},").AppendLine($"{Range(m.From, m.To)} haftasının özeti").AppendLine();
        if (m.AnalysesThisWeek == 0) t.AppendLine("Bu hafta yeni analiz yapılmadı.");
        else t.AppendLine($"Düzeltilen: {m.Fixed}  Yeni: {m.Added}  Açık: {m.OpenMistakes}");
        TextList(t, "Düzelttikleriniz", m.FixedItems);
        TextList(t, "Öncelikli hatalarınız", m.TopMistakes);
        TextList(t, "Size özel tavsiyeler", m.OpenAdvice);
        if (!string.IsNullOrWhiteSpace(m.RaterSummary)) t.AppendLine().AppendLine("Rater (EvalOps) görüşü: " + m.RaterSummary);
        if (m.LearnTopics.Count > 0) t.AppendLine("Öğrenmeniz önerilen konular: " + string.Join(", ", m.LearnTopics));
        t.AppendLine().AppendLine("Raporunuz: " + m.ReportUrl);
        return new OutgoingMail(to, subject, html, t.ToString());
    }

    public static OutgoingMail Manager(string to, ManagerDigestModel m)
    {
        var subject = $"Ekip haftalık özeti: {m.EmployeesAnalyzed} kişi, {m.TotalFixed} düzeltme, {m.TotalAdded} yeni hata";
        var b = new StringBuilder();
        b.Append(Header("Ekip haftalık özeti", Range(m.From, m.To)));
        b.Append(Stats(("Analiz", m.RunsCompleted.ToString(), Ink), ("Düzeltilen", m.TotalFixed.ToString(), Good),
            ("Yeni hata", m.TotalAdded.ToString(), m.TotalAdded > 0 ? Bad : Ink), ("Rater", m.ReviewsCompleted.ToString(), Brand)));
        if (m.RunsFailed > 0) b.Append(Paragraph($"{m.RunsFailed} analiz başarısız oldu; Repolar sayfasından ayrıntılara bakın."));
        if (m.People.Count == 0) b.Append(Paragraph("Bu hafta değerlendirilen çalışan yok."));
        else
        {
            b.Append(SectionTitle("Çalışanlar"));
            b.Append($"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"border-collapse:collapse;font-size:14px\">");
            b.Append($"<tr>{Th("Çalışan", "left")}{Th("Düzeltilen")}{Th("Yeni")}{Th("Açık kritik")}</tr>");
            foreach (var p in m.People)
                b.Append($"<tr><td style=\"padding:8px 6px;border-top:1px solid {Line}\"><a href=\"{Attr(p.Url)}\" style=\"color:{Brand};text-decoration:none\">{H(p.Name)}</a></td>")
                 .Append(Td(p.Fixed.ToString(), p.Fixed > 0 ? Good : Ink)).Append(Td(p.Added.ToString(), p.Added > 0 ? Bad : Ink))
                 .Append(Td(p.OpenCritical.ToString(), p.OpenCritical > 0 ? Bad : Ink)).Append("</tr>");
            b.Append("</table>");
        }
        if (m.TopRisks.Count > 0) b.Append(Section("En sık görülen kritik / önemli sorunlar", m.TopRisks, "•"));
        b.Append(Button("Genel bakışı aç", m.DashboardUrl));
        var html = Wrap(subject, b.ToString(), "Bu e-postayı Developer Intelligence yöneticisi olduğunuz için aldınız.");

        var t = new StringBuilder();
        t.AppendLine($"Ekip haftalık özeti — {Range(m.From, m.To)}").AppendLine();
        t.AppendLine($"Analiz: {m.RunsCompleted}  Başarısız: {m.RunsFailed}  Düzeltilen: {m.TotalFixed}  Yeni: {m.TotalAdded}  Rater: {m.ReviewsCompleted}");
        foreach (var p in m.People) t.AppendLine($"- {p.Name}: düzeltilen {p.Fixed}, yeni {p.Added}, açık kritik {p.OpenCritical}");
        TextList(t, "En sık sorunlar", m.TopRisks);
        t.AppendLine().AppendLine("Genel bakış: " + m.DashboardUrl);
        return new OutgoingMail(to, subject, html, t.ToString());
    }

    // ---------------------------------------------------------------------------------------------------- building blocks

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
    private static string Attr(string url) => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? H(url) : "#";

    private static string Wrap(string title, string body, string footer) =>
        "<!doctype html><html lang=\"tr\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
        $"<title>{H(title)}</title></head><body style=\"margin:0;padding:0;background:#f3f4f6\">" +
        "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#f3f4f6\"><tr><td align=\"center\" style=\"padding:24px 12px\">" +
        $"<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" style=\"max-width:600px;width:100%;background:#ffffff;border-radius:12px;border:1px solid {Line};font-family:Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:{Ink}\">" +
        $"<tr><td style=\"padding:18px 28px;border-bottom:1px solid {Line}\"><span style=\"display:inline-block;background:{Brand};color:#fff;font-weight:700;font-size:13px;padding:5px 9px;border-radius:7px\">DIP</span>" +
        $"<span style=\"font-weight:600;font-size:15px;margin-left:10px\">Developer Intelligence</span></td></tr>" +
        $"<tr><td style=\"padding:24px 28px\">{body}</td></tr>" +
        $"<tr><td style=\"padding:16px 28px;border-top:1px solid {Line};font-size:12px;color:{Muted};line-height:1.5\">{H(footer)}</td></tr>" +
        "</table></td></tr></table></body></html>";

    private static string Header(string title, string subtitle) =>
        $"<h1 style=\"margin:0 0 4px;font-size:22px;line-height:1.3\">{H(title)}</h1><p style=\"margin:0 0 18px;color:{Muted};font-size:14px\">{H(subtitle)}</p>";

    private static string Paragraph(string text) => $"<p style=\"margin:12px 0;font-size:14px;line-height:1.6\">{H(text)}</p>";

    private static string SectionTitle(string title) =>
        $"<h2 style=\"margin:22px 0 8px;font-size:15px;text-transform:none;color:{Ink}\">{H(title)}</h2>";

    private static string Stats(params (string Label, string Value, string Color)[] stats)
    {
        var b = new StringBuilder("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\"><tr>");
        var width = 100 / Math.Max(1, stats.Length);
        foreach (var (label, value, color) in stats)
            b.Append($"<td width=\"{width}%\" valign=\"top\" style=\"padding:4px\"><div style=\"border:1px solid {Line};border-radius:10px;padding:10px 12px;background:#f9fafb\">" +
                     $"<div style=\"font-size:22px;font-weight:700;color:{color}\">{H(value)}</div><div style=\"font-size:12px;color:{Muted}\">{H(label)}</div></div></td>");
        return b.Append("</tr></table>").ToString();
    }

    private static string Section(string title, IReadOnlyList<DigestItem> items, string bullet)
    {
        var b = new StringBuilder(SectionTitle(title));
        b.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"font-size:14px\">");
        foreach (var i in items)
        {
            b.Append($"<tr><td valign=\"top\" style=\"width:18px;padding:6px 0;color:{Brand}\">{H(bullet)}</td><td style=\"padding:6px 0;line-height:1.5\">");
            if (i.Severity != null) b.Append($"<span style=\"font-size:11px;font-weight:600;color:{(i.Severity is "Critical" ? Bad : Muted)}\">{H(SeverityLabel(i.Severity))}</span> ");
            b.Append($"<strong>{H(i.Title)}</strong>");
            if (i.Location != null) b.Append($" <span style=\"font-family:Consolas,monospace;font-size:12px;color:{Muted};word-break:break-all\">{H(i.Location)}</span>");
            if (!string.IsNullOrWhiteSpace(i.Detail)) b.Append($"<div style=\"color:{Muted};font-size:13px\">{H(i.Detail)}</div>");
            b.Append("</td></tr>");
        }
        return b.Append("</table>").ToString();
    }

    private static string Button(string text, string url) =>
        $"<p style=\"margin:26px 0 4px\"><a href=\"{Attr(url)}\" style=\"display:inline-block;background:{Brand};color:#ffffff;text-decoration:none;font-weight:600;font-size:14px;padding:11px 20px;border-radius:8px\">{H(text)}</a></p>";

    private static string Th(string text, string align = "right") =>
        $"<th align=\"{align}\" style=\"padding:6px;font-size:12px;color:{Muted};font-weight:600\">{H(text)}</th>";

    private static string Td(string text, string color) =>
        $"<td align=\"right\" style=\"padding:8px 6px;border-top:1px solid {Line};color:{color};font-weight:600\">{H(text)}</td>";

    private static string SeverityLabel(string s) => s switch { "Critical" => "KRİTİK", "Major" => "ÖNEMLİ", "Minor" => "DÜŞÜK", _ => "BİLGİ" };

    private static void TextList(StringBuilder t, string title, IReadOnlyList<DigestItem> items)
    {
        if (items.Count == 0) return;
        t.AppendLine().AppendLine(title + ":");
        foreach (var i in items) t.AppendLine($"- {i.Title}{(i.Location != null ? $" ({i.Location})" : "")}{(string.IsNullOrWhiteSpace(i.Detail) ? "" : $": {i.Detail}")}");
    }
}
