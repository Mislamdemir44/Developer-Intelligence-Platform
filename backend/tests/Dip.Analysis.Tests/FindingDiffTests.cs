using Dip.Analysis;
using Xunit;

namespace Dip.Analysis.Tests;

public class FindingDiffTests
{
    private static DiffFinding F(long id, string rule, string file, int line, string snippet, string message = "m") =>
        new(id, rule, file, line, message, snippet, "Major");

    [Fact]
    public void Moved_lines_are_not_reported_as_changes()
    {
        var before = new[] { F(1, "DIP040", "a.cs", 10, "db.FromSqlRaw(\"x\" + name)") };
        var after = new[] { F(2, "DIP040", "a.cs", 25, "  db.FromSqlRaw(\"x\" +   name) ") };   // code moved down, whitespace changed
        var d = FindingDiff.Compare(before, after);
        Assert.Empty(d.Fixed);
        Assert.Empty(d.Added);
        Assert.Equal(1, d.Unchanged);
    }

    [Fact]
    public void Fixed_and_new_findings_are_separated()
    {
        var before = new[] { F(1, "DIP040", "a.cs", 10, "sql"), F(2, "DIP012", "b.cs", 5, "throw ex;") };
        var after = new[] { F(3, "DIP012", "b.cs", 5, "throw ex;"), F(4, "DIP050", "c.cs", 3, "apiKey = \"***\"") };
        var d = FindingDiff.Compare(before, after);
        Assert.Equal("DIP040", Assert.Single(d.Fixed).RuleId);
        Assert.Equal(4, Assert.Single(d.Added).Id);
        Assert.Equal(1, d.Unchanged);
    }

    [Fact]
    public void Identical_findings_are_matched_one_to_one()
    {
        var before = new[] { F(1, "DIP041", "a.cs", 10, "foreach"), F(2, "DIP041", "a.cs", 20, "foreach") };
        var after = new[] { F(3, "DIP041", "a.cs", 12, "foreach") };
        var d = FindingDiff.Compare(before, after);
        Assert.Single(d.Fixed);          // one of the two identical problems was fixed
        Assert.Empty(d.Added);
        Assert.Equal(1, d.Unchanged);
    }

    [Fact]
    public void Message_is_used_when_there_is_no_snippet_and_paths_are_normalised()
    {
        var before = new[] { F(1, "DIP020", "src\\a.cs", 1, "", "Test yok") };
        var after = new[] { F(2, "DIP020", "src/a.cs", 1, "", "Test yok") };
        Assert.Equal(1, FindingDiff.Compare(before, after).Unchanged);
    }
}
