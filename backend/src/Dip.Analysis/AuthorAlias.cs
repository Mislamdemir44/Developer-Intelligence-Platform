using System.Security.Cryptography;
using System.Text;

namespace Dip.Analysis;

/// <summary>
/// Stable pseudonyms for git authors of external (e.g. open-source) repositories. The same person always gets the same alias
/// ("Katkıcı 3F2A"), so reports and insights stay consistent across analyses, but real names are never shown.
/// The alias is derived from the normalized author name (falls back to the e-mail), the same key used to group one person's
/// several commit e-mails when authors are imported.
/// </summary>
public static class AuthorAlias
{
    public const string Prefix = "Katkıcı ";
    public const string EmailDomain = "anonim.invalid";
    public const string Position = "Dış katkıcı (anonim)";

    public static string For(string? name, string? email)
    {
        var key = !string.IsNullOrWhiteSpace(name) ? NormalizeName(name) : (email ?? "").Trim().ToLowerInvariant();
        return Prefix + Code(key);
    }

    /// <summary>Placeholder e-mail for an anonymized employee (the .invalid domain is never mailed).</summary>
    public static string EmailFor(string alias) =>
        $"katkici-{alias[Prefix.Length..].ToLowerInvariant()}@{EmailDomain}";

    public static bool IsAlias(string? name) =>
        name != null && name.StartsWith(Prefix, StringComparison.Ordinal) && name.Length == Prefix.Length + 4;

    public static string NormalizeName(string name) =>
        string.Join(' ', name.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string Code(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("dip-alias:" + key));
        return Convert.ToHexString(hash, 0, 2);
    }
}
