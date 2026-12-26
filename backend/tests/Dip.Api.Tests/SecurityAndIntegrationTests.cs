using System.Net;
using System.Text;
using Dip.Api.Auth;
using Dip.Api.Data;
using Dip.Api.Services;
using Xunit;

namespace Dip.Api.Tests;

public class RepositorySourceTests
{
    private static readonly RepositorySourceOptions Options = new();

    [Theory]
    [InlineData("https://github.com/dotnet-architecture/eShopOnWeb.git")]
    [InlineData("https://gitlab.com/group/sub/project")]
    [InlineData("https://dev.azure.com/org/project/_git/repo")]
    [InlineData("https://sirket.visualstudio.com/p/_git/r")]
    public void Public_https_repositories_are_allowed(string url) => Assert.Null(RepositorySource.ValidateUrl(url, Options));

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ext::sh -c touch% /tmp/pwned")]
    [InlineData("http://github.com/a/b")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.5/repo.git")]
    [InlineData("https://[::1]/repo.git")]
    [InlineData("https://localhost/repo.git")]
    [InlineData("https://git.corp.internal/repo.git")]
    [InlineData("https://user:token@github.com/a/b.git")]
    [InlineData("https://evil.example.com/a/b.git")]
    [InlineData("https://github.com:22/a/b.git")]
    [InlineData("--upload-pack=touch /tmp/x")]
    [InlineData("/data/repos/abc")]
    public void Dangerous_or_unknown_sources_are_rejected(string url) => Assert.NotNull(RepositorySource.ValidateUrl(url, Options));

    [Fact]
    public void Any_host_can_be_allowed_explicitly()
    {
        var o = new RepositorySourceOptions { AllowedHosts = new[] { "*" } };
        Assert.Null(RepositorySource.ValidateUrl("https://git.sirket.com/a/b.git", o));
        Assert.NotNull(RepositorySource.ValidateUrl("https://192.168.1.10/a/b.git", o)); // still no internal addresses
    }

    [Theory]
    [InlineData("main", true)]
    [InlineData("feature/login-v2", true)]
    [InlineData("release-1.2", true)]
    [InlineData("--upload-pack=x", false)]
    [InlineData("-b", false)]
    [InlineData("a..b", false)]
    [InlineData("a b", false)]
    [InlineData("x.lock", false)]
    [InlineData("HEAD@{1}", false)]
    public void Branch_names_are_validated(string branch, bool ok) => Assert.Equal(ok, RepositorySource.ValidateBranch(branch) == null);

    [Fact]
    public void Local_paths_must_be_inside_configured_roots()
    {
        var root = Path.Combine(Path.GetTempPath(), "dip-roots-test");
        var o = new RepositorySourceOptions { LocalRoots = new[] { root } };
        Assert.Null(RepositorySource.ValidateLocalPath(Path.Combine(root, "demo"), o, "/"));
        Assert.NotNull(RepositorySource.ValidateLocalPath(Path.Combine(root, "..", "other"), o, "/"));
        Assert.NotNull(RepositorySource.ValidateLocalPath(root + "-evil", o, "/"));
        Assert.NotNull(RepositorySource.ValidateLocalPath(Path.Combine(root, "demo"), new RepositorySourceOptions(), "/")); // disabled
    }
}

public class LoginThrottleTests
{
    [Fact]
    public void Blocks_a_client_after_repeated_failures_without_locking_out_others()
    {
        var now = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);
        var t = new LoginThrottle(() => now);
        for (var i = 0; i < LoginThrottle.MaxFailuresPerClient; i++) t.RecordFailure("admin@x.com", "1.1.1.1");
        Assert.True(t.IsBlocked("admin@x.com", "1.1.1.1"));
        Assert.False(t.IsBlocked("admin@x.com", "2.2.2.2"));  // the real admin from another address can still log in
        now = now.AddMinutes(16);
        Assert.False(t.IsBlocked("admin@x.com", "1.1.1.1"));
    }

    [Fact]
    public void Distributed_guessing_is_limited_per_account()
    {
        var t = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxFailuresPerAccount; i++) t.RecordFailure("x@x.com", $"10.0.{i / 250}.{i % 250}");
        Assert.True(t.IsBlocked("x@x.com", "9.9.9.9"));
    }

    [Fact]
    public void Unknown_accounts_behave_the_same_as_existing_ones()
    {
        var t = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxFailuresPerClient; i++) t.RecordFailure("nobody@x.com", "1.1.1.1");
        Assert.True(t.IsBlocked("nobody@x.com", "1.1.1.1"));
    }
}

public class DeveloperAccountTests
{
    [Fact]
    public void GitHub_noreply_and_discovered_addresses_identify_the_employee()
    {
        var e = new Employee
        {
            Email = "Ahmet@Sirket.com", GitHubUsername = "AhmetY", GitHubUserId = 12345,
            DiscoveredEmails = "ahmet@home.dev", AiAccount = "ahmet.ai@sirket.com"
        };
        var all = e.AllEmails().ToList();
        Assert.Contains("ahmet@sirket.com", all);
        Assert.Contains("ahmety@users.noreply.github.com", all);
        Assert.Contains("12345+ahmety@users.noreply.github.com", all);
        Assert.Contains("ahmet@home.dev", all);
        Assert.Contains("ahmet.ai@sirket.com", all);
    }

    [Theory]
    [InlineData("octocat", true)]
    [InlineData("a-b-c", true)]
    [InlineData("-bad", false)]
    [InlineData("bad-", false)]
    [InlineData("a--b", false)]
    [InlineData("../users", false)]
    [InlineData("this-name-is-definitely-longer-than-39-chars", false)]
    public void GitHub_logins_are_validated(string login, bool ok) => Assert.Equal(ok, GitHubClient.IsValidLogin(login));

    [Fact]
    public void Repository_owner_is_parsed_from_github_urls()
    {
        Assert.Equal(("dotnet", "eShop"), GitHubClient.ParseRepo("https://github.com/dotnet/eShop.git")!.Value);
        Assert.Null(GitHubClient.ParseRepo("https://gitlab.com/a/b"));
    }

    [Fact]
    public void AI_usage_is_matched_by_ai_account_first()
    {
        var employees = new[]
        {
            new Employee { Id = 1, Email = "a@x.com" },
            new Employee { Id = 2, Email = "b@x.com", AiAccount = "a@x.com" },
        };
        Assert.Equal(2, IntegrationSyncService.MatchByEmail(employees, "a@x.com"));
        Assert.Equal(1, IntegrationSyncService.MatchByEmail(employees.Take(1), "A@X.com"));
        Assert.Null(IntegrationSyncService.MatchByEmail(employees, "c@x.com"));
    }
}

public class IntegrationParsingTests
{
    [Fact]
    public void GitHub_commit_emails_of_the_user_are_extracted()
    {
        const string json = """
        [
          { "author": { "login": "octocat" }, "commit": { "author": { "email": "Octo@Work.com" } } },
          { "author": { "login": "someone" }, "commit": { "author": { "email": "other@x.com" } } },
          { "author": null, "commit": { "author": { "email": "unknown@x.com" } } }
        ]
        """;
        Assert.Equal(new[] { "octo@work.com" }, GitHubClient.ParseCommitEmails(json, "octocat"));
    }

    [Fact]
    public void Copilot_seats_are_parsed()
    {
        const string json = """
        { "total_seats": 2, "seats": [
          { "created_at": "2026-01-01T00:00:00Z", "last_activity_at": "2026-09-30T10:00:00Z", "last_activity_editor": "vscode/1.93.0/copilot/1.200.0",
            "assignee": { "login": "OctoCat" } },
          { "assignee": { "login": "dev2" } } ] }
        """;
        var seats = GitHubClient.ParseSeats(json);
        Assert.Equal(2, seats.Count);
        Assert.Equal("octocat", seats[0].Login);
        Assert.Equal(new DateTime(2026, 9, 30, 10, 0, 0, DateTimeKind.Utc), seats[0].LastActivityAt);
        Assert.Null(seats[1].LastActivityAt);
    }

    [Fact]
    public void Claude_code_analytics_records_are_parsed()
    {
        const string json = """
        {
          "data": [
            {
              "date": "2026-09-30T00:00:00Z",
              "actor": { "type": "user_actor", "email_address": "Ahmet@Sirket.com" },
              "terminal_type": "vscode",
              "core_metrics": { "num_sessions": 4, "lines_of_code": { "added": 320, "removed": 40 },
                                "commits_by_claude_code": 3, "pull_requests_by_claude_code": 1 },
              "tool_actions": { "edit_tool": { "accepted": 20, "rejected": 2 }, "write_tool": { "accepted": 5, "rejected": 1 } },
              "model_breakdown": [ { "model": "claude-sonnet", "tokens": { "input": 1000, "output": 500, "cache_read": 10, "cache_creation": 5 } } ]
            },
            { "actor": { "type": "api_actor", "api_key_name": "ci-bot" }, "core_metrics": {} }
          ],
          "has_more": true,
          "next_page": "abc"
        }
        """;
        var (items, next) = AnthropicClient.ParseClaudeCodeDay(json);
        Assert.Equal("abc", next);
        Assert.Equal(2, items.Count);
        var a = items[0];
        Assert.Equal("ahmet@sirket.com", a.Actor);
        Assert.Equal((4, 320, 40, 3, 1, 25, 3, 1515L), (a.Sessions, a.LinesAdded, a.LinesRemoved, a.Commits, a.PullRequests, a.Accepted, a.Rejected, a.Tokens));
        Assert.Equal("vscode", a.Terminal);
    }

    [Fact]
    public void Structured_tool_call_is_extracted_from_messages_response()
    {
        const string json = """
        { "model": "claude-x", "usage": { "input_tokens": 1200, "output_tokens": 300 },
          "content": [ { "type": "text", "text": "..." },
                       { "type": "tool_use", "name": "submit_review", "input": { "overall_score": 72 } } ] }
        """;
        var r = AnthropicClient.ParseToolCall(json, "submit_review");
        Assert.Equal(72, r.Input.GetProperty("overall_score").GetInt32());
        Assert.Equal((1200, 300, "claude-x"), (r.InputTokens, r.OutputTokens, r.Model));
        Assert.Throws<IntegrationException>(() => AnthropicClient.ParseToolCall("""{ "content": [] }""", "submit_review"));
    }

    [Fact]
    public void WakaTime_summaries_are_parsed()
    {
        const string json = """
        { "data": [ { "range": { "date": "2026-09-29" }, "grand_total": { "total_seconds": 7260.5 },
                      "languages": [ { "name": "C#", "total_seconds": 5000 }, { "name": "SQL", "total_seconds": 0 } ],
                      "editors": [ { "name": "Rider", "total_seconds": 7000 } ] } ] }
        """;
        var d = Assert.Single(WakaTimeClient.ParseSummaries(json));
        Assert.Equal(new DateTime(2026, 9, 29), d.Date);
        Assert.Equal(7260, d.Seconds);
        Assert.Equal("C#", Assert.Single(d.Languages).Name);
        Assert.Equal("Rider", d.Editors[0].Name);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public void Errors_are_safe_and_classified(HttpStatusCode status, bool retryable)
    {
        var ex = IntegrationException.FromStatus("Anthropic", status);
        Assert.Equal(retryable, ex.Retryable);
        Assert.StartsWith("Anthropic:", ex.Message);
    }

    [Fact]
    public async Task Anthropic_requests_send_the_key_header_and_force_the_tool()
    {
        HttpRequestMessage? seen = null;
        string? body = null;
        var handler = new StubHandler(async req =>
        {
            seen = req;
            body = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{ "model": "m", "content": [ { "type": "tool_use", "name": "t", "input": {} } ] }""", Encoding.UTF8, "application/json")
            };
        });
        var client = new AnthropicClient(new HttpClient(handler));
        await client.CallToolAsync("sk-test", "m", "sys", "user", new { name = "t" }, "t", 100, CancellationToken.None);
        Assert.Equal("sk-test", seen!.Headers.GetValues("x-api-key").Single());
        Assert.Contains("\"tool_choice\":{\"type\":\"tool\",\"name\":\"t\"}", body);
        Assert.Equal("https://api.anthropic.com/v1/messages", seen.RequestUri!.ToString());
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _fn;
        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => _fn(request);
    }
}
