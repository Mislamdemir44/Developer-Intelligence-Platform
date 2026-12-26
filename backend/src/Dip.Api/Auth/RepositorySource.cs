using System.Net;
using System.Text.RegularExpressions;

namespace Dip.Api.Auth;

/// <summary>Allowed repository sources (configuration section "Repositories").</summary>
public sealed class RepositorySourceOptions
{
    /// <summary>Git hosts that may be cloned (sub-domains included). "*" allows any public host.</summary>
    public string[] AllowedHosts { get; set; } = { "github.com", "gitlab.com", "bitbucket.org", "dev.azure.com", "ssh.dev.azure.com", "visualstudio.com" };
    /// <summary>Allow plain http:// (only for an internal git server you trust).</summary>
    public bool AllowHttp { get; set; }
    /// <summary>Folders below which local repository paths are allowed; empty = local paths disabled (admins only either way).</summary>
    public string[] LocalRoots { get; set; } = Array.Empty<string>();
}

/// <summary>
/// Validates repository URLs, branches and local paths before they reach git: blocks SSRF (internal / metadata addresses,
/// non-http(s) transports such as file:// or ext::), option injection ("-..."), credentials embedded in URLs and path traversal.
/// </summary>
public static class RepositorySource
{
    private static readonly Regex BranchRx = new(@"^(?!-)(?!.*\.\.)(?!.*//)(?!.*@\{)[A-Za-z0-9._/\-]{1,200}(?<!\.lock)(?<!/)(?<!\.)$", RegexOptions.Compiled);

    public static string? ValidateUrl(string url, RepositorySourceOptions options)
    {
        if (url.Length > 500) return "Depo adresi çok uzun.";
        if (url.StartsWith('-') || url.Any(char.IsWhiteSpace) || url.Any(char.IsControl)) return "Depo adresi geçersiz.";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "Depo adresi geçerli bir URL olmalı (https://...).";
        var httpAllowed = options.AllowHttp && uri.Scheme == Uri.UriSchemeHttp;
        if (uri.Scheme != Uri.UriSchemeHttps && !httpAllowed)
            return "Yalnızca https:// ile başlayan depo adresleri kabul edilir.";
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return "Adrese kullanıcı adı / parola / anahtar yazmayın; özel depolar için 'Erişim anahtarı' alanını kullanın.";
        if (!uri.IsDefaultPort && uri.Port is not (443 or 80)) return "Standart dışı port kullanılamaz.";
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".local") || host.EndsWith(".internal"))
            return "İç ağ adresleri depo kaynağı olarak kullanılamaz.";
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
            return IsPublic(ip) ? "Depo adresinde IP yerine alan adı kullanın." : "İç ağ adresleri depo kaynağı olarak kullanılamaz.";
        if (!options.AllowedHosts.Contains("*") &&
            !options.AllowedHosts.Any(h => host == h.ToLowerInvariant() || host.EndsWith("." + h.ToLowerInvariant())))
            return $"'{host}' izin verilen git sunucuları arasında değil ({string.Join(", ", options.AllowedHosts)}). Yönetici 'Repositories:AllowedHosts' ayarına ekleyebilir.";
        return null;
    }

    public static string? ValidateBranch(string branch) =>
        BranchRx.IsMatch(branch) ? null : "Branch adı geçersiz (harf, rakam, . _ / - kullanılabilir; '-' ile başlayamaz).";

    public static string? ValidateLocalPath(string path, RepositorySourceOptions options, string contentRoot)
    {
        if (options.LocalRoots.Length == 0)
            return "Yerel klasör yolları bu kurulumda kapalı (Repositories:LocalRoots). Git URL'si kullanın.";
        if (path.Length > 400 || path.StartsWith('-') || path.Any(char.IsControl)) return "Yerel yol geçersiz.";
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception) { return "Yerel yol geçersiz."; }
        foreach (var root in options.LocalRoots)
        {
            var r = Path.GetFullPath(Path.IsPathRooted(root) ? root : Path.Combine(contentRoot, root));
            if (!r.EndsWith(Path.DirectorySeparatorChar)) r += Path.DirectorySeparatorChar;
            if ((full + Path.DirectorySeparatorChar).StartsWith(r, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return null;
        }
        return "Yerel yol izin verilen klasörlerin dışında (Repositories:LocalRoots).";
    }

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None)) return false;
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast);
        var b = ip.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                 (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224);
    }
}
