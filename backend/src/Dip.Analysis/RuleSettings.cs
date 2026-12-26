namespace Dip.Analysis;

/// <summary>Organisation-level override of a rule (disable it or change its severity).</summary>
public sealed record RuleOverride(bool Enabled, Severity? Severity);

public static class RuleSettingsApplier
{
    /// <summary>Removes findings of disabled rules and applies severity overrides, per author and globally.</summary>
    public static void Apply(CodeAnalysisResult result, IReadOnlyDictionary<string, RuleOverride> overrides)
    {
        if (overrides.Count == 0) return;
        Rewrite(result.Findings, overrides);
        foreach (var p in result.Authors.Values) Rewrite(p.Findings, overrides);
    }

    private static void Rewrite(List<Finding> findings, IReadOnlyDictionary<string, RuleOverride> overrides)
    {
        findings.RemoveAll(f => overrides.TryGetValue(f.RuleId, out var o) && !o.Enabled);
        for (var i = 0; i < findings.Count; i++)
        {
            if (overrides.TryGetValue(findings[i].RuleId, out var o) && o.Severity is { } sev && !findings[i].IsPositive)
                findings[i] = findings[i] with { Severity = sev };
        }
    }
}
