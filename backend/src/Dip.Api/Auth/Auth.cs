using Microsoft.Extensions.Caching.Memory;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Dip.Api.Data;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Dip.Api.Auth;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string Employee = "Employee";
    public static readonly string[] All = { Admin, Manager, Employee };
}

public static class Policies
{
    public const string Admin = "AdminOnly";
    public const string Manager = "ManagerOrAdmin";
}

public static class ClaimNames
{
    public const string Subject = "sub";
    public const string Email = "email";
    public const string Role = "role";
    public const string EmployeeId = "employee_id";
    public const string MustChangePassword = "pwd_change";
    public const string SecurityStamp = "stamp";
}

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "dip-api";
    public string Audience { get; set; } = "dip-web";
    public string Key { get; set; } = "";
    public int ExpiresMinutes { get; set; } = 480;
}

public sealed class JwtService
{
    private readonly JwtOptions _options;

    public JwtService(IOptions<JwtOptions> options) => _options = options.Value;

    public (string Token, DateTime ExpiresAt) Create(AppUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimNames.Subject, user.Id.ToString()),
            new(ClaimNames.Email, user.Email),
            new(ClaimNames.Role, user.Role),
            new(ClaimNames.SecurityStamp, user.SecurityStamp),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };
        if (user.EmployeeId.HasValue) claims.Add(new Claim(ClaimNames.EmployeeId, user.EmployeeId.Value.ToString()));
        if (user.MustChangePassword) claims.Add(new Claim(ClaimNames.MustChangePassword, "true"));

        var expires = DateTime.UtcNow.AddMinutes(_options.ExpiresMinutes);
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.Key)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(_options.Issuer, _options.Audience, claims, expires: expires, signingCredentials: creds);
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}

public static class ClaimsPrincipalExtensions
{
    public static int? UserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimNames.Subject), out var id) ? id : null;

    public static string Email(this ClaimsPrincipal user) => user.FindFirstValue(ClaimNames.Email) ?? "";

    public static int? EmployeeId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimNames.EmployeeId), out var id) ? id : null;

    public static bool IsManagerOrAdmin(this ClaimsPrincipal user) => user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Manager);

    /// <summary>RBAC rule: managers/admins can see everyone, employees only themselves.</summary>
    public static bool CanViewEmployee(this ClaimsPrincipal user, int employeeId) =>
        user.IsManagerOrAdmin() || user.EmployeeId() == employeeId;
}

/// <summary>
/// Token revocation: each token carries the user's security stamp; a changed password, a deleted user or a role change makes
/// older tokens invalid. Stamps are cached briefly to avoid a database query per request.
/// </summary>
public sealed class SecurityStampCache
{
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    private readonly IServiceScopeFactory _scopes;

    public SecurityStampCache(Microsoft.Extensions.Caching.Memory.IMemoryCache cache, IServiceScopeFactory scopes)
    {
        _cache = cache;
        _scopes = scopes;
    }

    public async Task<bool> IsValidAsync(int userId, string? stamp)
    {
        if (string.IsNullOrEmpty(stamp)) return false;
        var current = await _cache.GetOrCreateAsync($"stamp:{userId}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DipDbContext>();
            return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
                db.Users.Where(u => u.Id == userId).Select(u => u.SecurityStamp));
        });
        return current != null && current == stamp;
    }

    public void Invalidate(int userId) => _cache.Remove($"stamp:{userId}");
}
