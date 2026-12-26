using System.ComponentModel.DataAnnotations;
using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Controllers;

public record LoginRequest([Required, EmailAddress, MaxLength(200)] string Email, [Required, MaxLength(200)] string Password);
public record ChangePasswordRequest([Required, MaxLength(200)] string CurrentPassword, [Required, MinLength(PasswordPolicy.MinLength), MaxLength(200)] string NewPassword);
public record LinkEmployeeRequest(int? EmployeeId);
public record CreateUserRequest([Required, EmailAddress, MaxLength(200)] string Email, [Required, MinLength(PasswordPolicy.MinLength), MaxLength(200)] string Password, [Required] string Role, int? EmployeeId);

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly JwtService _jwt;
    private readonly AuditService _audit;
    private readonly LoginThrottle _throttle;
    private readonly SecurityStampCache _stamps;

    public AuthController(DipDbContext db, JwtService jwt, AuditService audit, LoginThrottle throttle, SecurityStampCache stamps)
    {
        _db = db;
        _jwt = jwt;
        _audit = audit;
        _throttle = throttle;
        _stamps = stamps;
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    public async Task<IActionResult> Login(LoginRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        // Always verify a hash (dummy when the user does not exist) so timing does not reveal existing accounts.
        var ok = BCrypt.Net.BCrypt.Verify(req.Password, user?.PasswordHash ?? DummyHash);
        if (_throttle.IsBlocked(email, ip))
        {
            if (user != null) await _audit.LogAsync("LoginLockedOut", "User", user.Id, ct);
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new { message = "Çok fazla hatalı deneme. Lütfen 15 dakika sonra tekrar deneyin." });
        }
        if (user == null || !ok)
        {
            _throttle.RecordFailure(email, ip);
            if (user != null)
            {
                user.FailedLoginCount++;
                await _db.SaveChangesAsync(ct);
                await _audit.LogAsync("LoginFailed", "User", user.Id, ct);
            }
            return Unauthorized(new { message = "E-posta veya parola hatalı." });
        }
        _throttle.RecordSuccess(email, ip);

        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.LastLoginUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var (token, expires) = _jwt.Create(user);
        return Ok(new { token, expiresAt = expires, user = new { user.Id, user.Email, user.Role, user.EmployeeId, user.MustChangePassword } });
    }

    private static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword("dummy-password-for-timing");

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = User.UserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        return user == null ? Unauthorized() : Ok(new { user.Id, user.Email, user.Role, user.EmployeeId, user.MustChangePassword });
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest req, CancellationToken ct)
    {
        var id = User.UserId();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null || !BCrypt.Net.BCrypt.Verify(req.CurrentPassword, user.PasswordHash))
            return BadRequest(new { message = "Mevcut parola hatalı." });
        var policyError = PasswordPolicy.Validate(req.NewPassword);
        if (policyError != null) return BadRequest(new { message = policyError });
        if (BCrypt.Net.BCrypt.Verify(req.NewPassword, user.PasswordHash))
            return BadRequest(new { message = "Yeni parola eskisiyle aynı olamaz." });
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        user.MustChangePassword = false;
        user.SecurityStamp = Guid.NewGuid().ToString("N"); // invalidates every other session of this user
        await _db.SaveChangesAsync(ct);
        _stamps.Invalidate(user.Id);
        await _audit.LogAsync("ChangePassword", "User", user.Id, ct);
        // New token without the password-change claim.
        var (token, expires) = _jwt.Create(user);
        return Ok(new { token, expiresAt = expires, user = new { user.Id, user.Email, user.Role, user.EmployeeId, user.MustChangePassword } });
    }
}

[ApiController]
[Route("api/users")]
[Authorize(Policy = Policies.Admin)]
public class UsersController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AuditService _audit;
    private readonly SecurityStampCache _stamps;

    public UsersController(DipDbContext db, AuditService audit, SecurityStampCache stamps)
    {
        _db = db;
        _audit = audit;
        _stamps = stamps;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _db.Users.AsNoTracking().OrderBy(u => u.Email)
            .Select(u => new { u.Id, u.Email, u.Role, u.EmployeeId, u.CreatedAt }).ToListAsync(ct));

    [HttpPost]
    public async Task<IActionResult> Create(CreateUserRequest req, CancellationToken ct)
    {
        if (!Roles.All.Contains(req.Role)) return BadRequest(new { message = "Geçersiz rol." });
        var email = req.Email.Trim().ToLowerInvariant();
        if (await _db.Users.AnyAsync(u => u.Email == email, ct)) return Conflict(new { message = "Bu e-posta ile kullanıcı var." });
        if (req.EmployeeId.HasValue && !await _db.Employees.AnyAsync(e => e.Id == req.EmployeeId, ct))
            return BadRequest(new { message = "Çalışan bulunamadı." });
        if (req.EmployeeId.HasValue && await _db.Users.AnyAsync(u => u.EmployeeId == req.EmployeeId, ct))
            return Conflict(new { message = "Bu çalışan kaydı başka bir giriş hesabına bağlı." });

        var policyError = PasswordPolicy.Validate(req.Password);
        if (policyError != null) return BadRequest(new { message = policyError });
        var user = new AppUser { Email = email, PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password), Role = req.Role, EmployeeId = req.EmployeeId, MustChangePassword = true };
        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("CreateUser", "User", user.Id, ct);
        return Ok(new { user.Id, user.Email, user.Role, user.EmployeeId });
    }

    /// <summary>Links a login to an employee record (or unlinks it). Existing sessions of that user are ended.</summary>
    [HttpPut("{id:int}/employee")]
    public async Task<IActionResult> LinkEmployee(int id, LinkEmployeeRequest req, CancellationToken ct)
    {
        var user = await _db.Users.FindAsync(new object[] { id }, ct);
        if (user == null) return NotFound();
        if (req.EmployeeId.HasValue)
        {
            if (!await _db.Employees.AnyAsync(e => e.Id == req.EmployeeId, ct)) return BadRequest(new { message = "Çalışan bulunamadı." });
            if (await _db.Users.AnyAsync(u => u.Id != id && u.EmployeeId == req.EmployeeId, ct))
                return Conflict(new { message = "Bu çalışan kaydı başka bir giriş hesabına bağlı." });
        }
        user.EmployeeId = req.EmployeeId;
        user.SecurityStamp = Guid.NewGuid().ToString("N");   // the employee claim lives in the token: force a new sign-in
        await _db.SaveChangesAsync(ct);
        _stamps.Invalidate(id);
        await _audit.LogAsync("LinkEmployee", "User", id, ct);
        return Ok(new { user.Id, user.Email, user.Role, user.EmployeeId });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (User.UserId() == id) return BadRequest(new { message = "Kendi hesabınızı silemezsiniz." });
        var user = await _db.Users.FindAsync(new object[] { id }, ct);
        if (user == null) return NotFound();
        _db.Users.Remove(user);
        await _db.SaveChangesAsync(ct);
        _stamps.Invalidate(id);
        await _audit.LogAsync("DeleteUser", "User", id, ct);
        return NoContent();
    }
}
