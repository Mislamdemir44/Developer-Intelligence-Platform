using System.Text.Json;
using System.Text.Json.Nodes;
using Dip.Analysis;
using Dip.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Services;

public sealed record AnonymizeResult(int Employees, int Runs, int Assessments);

/// <summary>
/// Pseudonymizes the people of an external (open-source) repository: imported employees get a stable alias and a placeholder
/// e-mail (their real commit e-mails stay in GitEmails, only for matching), and the stored names in analysis runs, insights and
/// assessment summaries are replaced. Employees created by hand are never touched.
/// </summary>
public sealed class AuthorAnonymizer
{
    public const string ImportedPosition = "(git'ten içe aktarıldı)";
    public const string ExternalDepartment = "Dış kaynak";
    public const string ExternalTeam = "Açık kaynak katkıcıları";

    private readonly DipDbContext _db;

    public AuthorAnonymizer(DipDbContext db) => _db = db;

    /// <summary>Team that groups anonymized external contributors, so they do not mix with the company's own teams.</summary>
    public async Task<int> ExternalTeamIdAsync(CancellationToken ct)
    {
        var team = await _db.Teams.FirstOrDefaultAsync(t => t.Name == ExternalTeam, ct);
        if (team != null) return team.Id;
        var dept = await _db.Departments.FirstOrDefaultAsync(d => d.Name == ExternalDepartment, ct);
        if (dept == null)
        {
            dept = new Department { Name = ExternalDepartment };
            _db.Departments.Add(dept);
            await _db.SaveChangesAsync(ct);
        }
        team = new Team { Name = ExternalTeam, DepartmentId = dept.Id };
        _db.Teams.Add(team);
        await _db.SaveChangesAsync(ct);
        return team.Id;
    }

    /// <summary>Turns an employee into an anonymized external contributor (idempotent).</summary>
    public static void Apply(Employee e, string alias, int teamId)
    {
        var emails = e.AllEmails().Where(m => !m.EndsWith("@" + AuthorAlias.EmailDomain, StringComparison.OrdinalIgnoreCase))
            .Where(m => m.Contains('@')).Select(m => m.Trim().ToLowerInvariant()).Distinct().ToList();
        e.FullName = alias;
        e.Email = AuthorAlias.EmailFor(alias);
        e.GitEmails = string.Join(",", emails);
        e.Position = AuthorAlias.Position;
        e.TeamId ??= teamId;
        e.WeeklyDigest = false;
        e.GitHubUsername = null;
        e.GitHubUserId = null;
    }

    public async Task<AnonymizeResult> AnonymizeRepositoryAsync(GitRepository repo, CancellationToken ct)
    {
        repo.AnonymizeAuthors = true;
        var runIds = await _db.AnalysisRuns.Where(r => r.RepositoryId == repo.Id).Select(r => r.Id).ToListAsync(ct);
        var stats = await _db.GitAuthorStats.Where(s => runIds.Contains(s.AnalysisRunId)).ToListAsync(ct);
        var repoEmails = stats.Select(s => s.Email.Trim().ToLowerInvariant()).ToHashSet();

        // real name -> alias (exact matches only, so short names never corrupt other text)
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in stats)
        {
            if (AuthorAlias.IsAlias(s.Name)) continue;
            var alias = AuthorAlias.For(s.Name, s.Email);
            if (!string.IsNullOrWhiteSpace(s.Name)) names.TryAdd(s.Name, alias);
            s.Name = alias;
        }

        var teamId = await ExternalTeamIdAsync(ct);
        var employees = await _db.Employees.Where(e => e.Position == ImportedPosition).ToListAsync(ct);
        var renamed = new Dictionary<int, (string Old, string Alias)>();
        foreach (var e in employees.Where(e => e.AllEmails().Any(m => repoEmails.Contains(m.Trim().ToLowerInvariant()))))
        {
            var alias = AuthorAlias.For(e.FullName, e.Email);
            names.TryAdd(e.FullName, alias);
            renamed[e.Id] = (e.FullName, alias);
            Apply(e, alias, teamId);
        }

        var runs = await _db.AnalysisRuns.Where(r => r.RepositoryId == repo.Id).ToListAsync(ct);
        foreach (var r in runs)
        {
            r.UnmatchedAuthorsJson = ReplaceNames(r.UnmatchedAuthorsJson, names) ?? "[]";
            r.InsightsJson = ReplaceNames(r.InsightsJson, names);
        }

        var ids = renamed.Keys.ToList();
        var assessments = await _db.Assessments.Where(a => ids.Contains(a.EmployeeId)).ToListAsync(ct);
        foreach (var a in assessments)
        {
            var (old, alias) = renamed[a.EmployeeId];
            if (a.Summary.StartsWith(old, StringComparison.Ordinal)) a.Summary = alias + a.Summary[old.Length..];
        }

        await _db.SaveChangesAsync(ct);
        return new AnonymizeResult(renamed.Count, runs.Count, assessments.Count);
    }

    /// <summary>Replaces JSON string values that are exactly one of the given names.</summary>
    public static string? ReplaceNames(string? json, IReadOnlyDictionary<string, string> names)
    {
        if (string.IsNullOrWhiteSpace(json) || names.Count == 0) return json;
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { return json; }
        if (root == null) return json;
        Walk(root, names);
        return root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    private static void Walk(JsonNode node, IReadOnlyDictionary<string, string> names)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[key];
                    if (child is JsonValue v && v.TryGetValue<string>(out var s) && names.TryGetValue(s, out var alias)) obj[key] = alias;
                    else if (child != null) Walk(child, names);
                }
                break;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    var child = arr[i];
                    if (child is JsonValue v && v.TryGetValue<string>(out var s) && names.TryGetValue(s, out var alias)) arr[i] = alias;
                    else if (child != null) Walk(child, names);
                }
                break;
        }
    }
}
