using Dip.Analysis;
using Dip.Api.Data;
using Dip.Api.Services;
using Xunit;

namespace Dip.Api.Tests;

public class AnonymizerTests
{
    [Fact]
    public void Only_exact_name_values_are_replaced_in_stored_json()
    {
        var names = new Dictionary<string, string> { ["Nish"] = "Katkıcı 0001", ["Steve Smith"] = "Katkıcı 0002" };
        var json = """{"topOwners":[{"name":"Steve Smith","isEmployee":true}],"hotspots":[{"topOwner":"Nish","path":"src/Finish.cs","note":"Nish wrote it"}]}""";
        var result = AuthorAnonymizer.ReplaceNames(json, names)!;
        Assert.Contains("\"name\":\"Katkıcı 0002\"", result);
        Assert.Contains("\"topOwner\":\"Katkıcı 0001\"", result);
        Assert.Contains("src/Finish.cs", result);        // substrings are never touched
        Assert.Contains("Nish wrote it", result);
        Assert.DoesNotContain("Steve Smith", result);
    }

    [Fact]
    public void Invalid_or_empty_json_is_returned_unchanged()
    {
        var names = new Dictionary<string, string> { ["A"] = "B" };
        Assert.Null(AuthorAnonymizer.ReplaceNames(null, names));
        Assert.Equal("not json", AuthorAnonymizer.ReplaceNames("not json", names));
    }

    [Fact]
    public void Anonymized_employee_keeps_commit_emails_for_matching_but_shows_no_real_identity()
    {
        var e = new Employee
        {
            FullName = "Steve Smith", Email = "steve@example.com", GitEmails = "ssmith@work.com", Position = AuthorAnonymizer.ImportedPosition,
            GitHubUsername = "ardalis", WeeklyDigest = true
        };
        var alias = AuthorAlias.For(e.FullName, e.Email);
        AuthorAnonymizer.Apply(e, alias, teamId: 7);

        Assert.Equal(alias, e.FullName);
        Assert.EndsWith("@anonim.invalid", e.Email);
        Assert.False(MailSender.IsDeliverable(e.Email));
        Assert.Contains("steve@example.com", e.GitEmails);
        Assert.Contains("ssmith@work.com", e.GitEmails);
        Assert.Equal(AuthorAlias.Position, e.Position);
        Assert.Equal(7, e.TeamId);
        Assert.False(e.WeeklyDigest);
        Assert.Null(e.GitHubUsername);
        Assert.Contains("steve@example.com", e.AllEmails());

        AuthorAnonymizer.Apply(e, alias, teamId: 9);     // idempotent, keeps the team
        Assert.Equal(7, e.TeamId);
        Assert.DoesNotContain("anonim.invalid", e.GitEmails);
    }
}
