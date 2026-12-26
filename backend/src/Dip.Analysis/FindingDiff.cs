namespace Dip.Analysis;

/// <summary>A finding as stored for an assessment (only what is needed to compare two analyses).</summary>
public sealed record DiffFinding(long Id, string RuleId, string FilePath, int Line, string Message, string Snippet, string Severity);

/// <summary>Result of comparing the findings of two analyses of the same person in the same repository.</summary>
public sealed record FindingDiffResult(IReadOnlyList<DiffFinding> Fixed, IReadOnlyList<DiffFinding> Added, int Unchanged);

/// <summary>
/// "Neler değişti": which findings disappeared (fixed) and which are new since the previous analysis. Line numbers move when
/// code above changes, so a finding is identified by rule + file + the trimmed code snippet (or the message when there is no
/// snippet). Identical findings are matched one to one, so fixing one of two identical problems counts as one fix.
/// </summary>
public static class FindingDiff
{
    public static FindingDiffResult Compare(IEnumerable<DiffFinding> previous, IEnumerable<DiffFinding> current)
    {
        var remaining = new Dictionary<string, Queue<DiffFinding>>(StringComparer.Ordinal);
        foreach (var p in previous.OrderBy(p => p.Line))
        {
            var key = Key(p);
            if (!remaining.TryGetValue(key, out var q)) remaining[key] = q = new Queue<DiffFinding>();
            q.Enqueue(p);
        }

        var added = new List<DiffFinding>();
        var unchanged = 0;
        foreach (var c in current.OrderBy(c => c.Line))
        {
            if (remaining.TryGetValue(Key(c), out var q) && q.Count > 0)
            {
                q.Dequeue();
                unchanged++;
            }
            else added.Add(c);
        }

        var fixedList = remaining.Values.SelectMany(q => q).OrderBy(f => f.FilePath).ThenBy(f => f.Line).ToList();
        return new FindingDiffResult(fixedList, added.OrderBy(f => f.FilePath).ThenBy(f => f.Line).ToList(), unchanged);
    }

    internal static string Key(DiffFinding f)
    {
        var anchor = string.IsNullOrWhiteSpace(f.Snippet) ? f.Message : f.Snippet;
        var normalized = string.Join(' ', anchor.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"{f.RuleId}\u0001{f.FilePath.Replace('\\', '/')}\u0001{normalized}";
    }
}
