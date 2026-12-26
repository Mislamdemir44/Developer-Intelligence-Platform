using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Dip.Api.Services;

/// <summary>
/// Encrypts repository access tokens (GitHub / GitLab / Azure DevOps personal access tokens) at rest with ASP.NET Core
/// Data Protection. Tokens are write-only through the API: they are never returned, logged or sent anywhere except to the
/// analysis service for git clone / fetch.
/// </summary>
public sealed class RepoSecretProtector
{
    private readonly IDataProtector _protector;

    public RepoSecretProtector(IDataProtectionProvider provider) => _protector = provider.CreateProtector("Dip.RepositoryToken.v1");

    public string? Protect(string? token) => string.IsNullOrWhiteSpace(token) ? null : _protector.Protect(token.Trim());

    public string? Unprotect(string? protectedToken)
    {
        if (string.IsNullOrEmpty(protectedToken)) return null;
        try { return _protector.Unprotect(protectedToken); }
        catch (CryptographicException) { return null; } // key ring changed -> token must be entered again
    }
}
