using Dip.Analysis;
using Xunit;

namespace Dip.Analysis.Tests;

public class AuthorAliasTests
{
    [Fact]
    public void Same_person_gets_the_same_alias_regardless_of_case_and_spacing()
    {
        var a = AuthorAlias.For("Steve Smith", "steve@example.com");
        Assert.Equal(a, AuthorAlias.For("  steve   SMITH ", "other@example.com"));
        Assert.StartsWith(AuthorAlias.Prefix, a);
        Assert.True(AuthorAlias.IsAlias(a));
        Assert.DoesNotContain("Steve", a, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Different_people_get_different_aliases_and_email_is_the_fallback_key()
    {
        Assert.NotEqual(AuthorAlias.For("Ayşe", null), AuthorAlias.For("Mehmet", null));
        Assert.Equal(AuthorAlias.For("", "x@y.com"), AuthorAlias.For(null, " X@Y.com "));
    }

    [Fact]
    public void Placeholder_email_is_never_a_real_domain()
    {
        var email = AuthorAlias.EmailFor(AuthorAlias.For("Steve Smith", null));
        Assert.EndsWith("@anonim.invalid", email);
        Assert.False(AuthorAlias.IsAlias("Katkıcı"));
        Assert.False(AuthorAlias.IsAlias("Steve Smith"));
    }
}
