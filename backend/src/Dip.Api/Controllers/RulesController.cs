using Dip.Analysis;
using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Controllers;

public record RuleSettingRequest(bool Enabled, string? SeverityOverride);

/// <summary>Rule catalogue with organisation overrides and how often each rule fires in the latest assessments.</summary>
[ApiController]
[Route("api/rules")]
[Authorize(Policy = Policies.Manager)]
public class RulesController : ControllerBase
{
    private readonly DipDbContext _db;
    private readonly AuditService _audit;

    public RulesController(DipDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var settings = await _db.RuleSettings.AsNoTracking().ToDictionaryAsync(r => r.RuleId, ct);
        var latestIds = await _db.Assessments.GroupBy(a => a.EmployeeId).Select(g => g.Max(a => a.Id)).ToListAsync(ct);
        var counts = await _db.EvidenceItems.AsNoTracking().Where(e => latestIds.Contains(e.AssessmentId))
            .GroupBy(e => e.RuleId).Select(g => new { RuleId = g.Key, Count = g.Count(), People = g.Select(e => e.AssessmentId).Distinct().Count() })
            .ToDictionaryAsync(x => x.RuleId, ct);

        return Ok(RuleCatalog.Rules.Values.OrderBy(r => r.Skill).ThenBy(r => r.Id).Select(r =>
        {
            settings.TryGetValue(r.Id, out var s);
            counts.TryGetValue(r.Id, out var c);
            return new
            {
                r.Id, Skill = r.Skill.ToString(), r.Title, r.Advice, r.Languages,
                IsPositive = string.IsNullOrEmpty(r.Advice),
                Enabled = s?.Enabled ?? true,
                SeverityOverride = s?.SeverityOverride,
                UpdatedBy = s?.UpdatedBy,
                UpdatedAt = s?.UpdatedAt,
                Findings = c?.Count ?? 0,
                Employees = c?.People ?? 0
            };
        }));
    }

    [HttpPut("{id}")]
    [Authorize(Policy = Policies.Admin)]
    public async Task<IActionResult> Update(string id, RuleSettingRequest req, CancellationToken ct)
    {
        if (!RuleCatalog.Rules.ContainsKey(id)) return NotFound();
        if (req.SeverityOverride != null && !Enum.TryParse<Severity>(req.SeverityOverride, out _))
            return BadRequest(new { message = "Geçersiz önem seviyesi." });
        var s = await _db.RuleSettings.FindAsync(new object[] { id }, ct);
        if (s == null)
        {
            s = new RuleSetting { RuleId = id };
            _db.RuleSettings.Add(s);
        }
        s.Enabled = req.Enabled;
        s.SeverityOverride = string.IsNullOrWhiteSpace(req.SeverityOverride) ? null : req.SeverityOverride;
        s.UpdatedAt = DateTime.UtcNow;
        s.UpdatedBy = User.Email();
        await _db.SaveChangesAsync(ct);
        await _audit.LogAsync("UpdateRule", "Rule", id, ct);
        return NoContent();
    }
}
