using Dip.Api.Auth;
using Dip.Api.Data;

namespace Dip.Api.Services;

/// <summary>Records who accessed or changed which data (security &amp; privacy requirement).</summary>
public sealed class AuditService
{
    private readonly DipDbContext _db;
    private readonly IHttpContextAccessor _http;

    public AuditService(DipDbContext db, IHttpContextAccessor http)
    {
        _db = db;
        _http = http;
    }

    public async Task LogAsync(string action, string resource, object? resourceId = null, CancellationToken ct = default)
    {
        var ctx = _http.HttpContext;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = ctx?.User.UserId(),
            UserEmail = ctx?.User.Email() ?? "system",
            Action = action,
            Resource = resource,
            ResourceId = resourceId?.ToString(),
            Ip = ctx?.Connection.RemoteIpAddress?.ToString()
        });
        await _db.SaveChangesAsync(ct);
    }
}
