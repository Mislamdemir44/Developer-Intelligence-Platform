using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Dip.Api.Services;

/// <summary>Error from an external integration; the message is safe to show to users (no secrets, no raw bodies).</summary>
public sealed class IntegrationException : Exception
{
    public IntegrationException(string message, bool retryable = false) : base(message) => Retryable = retryable;
    public bool Retryable { get; }

    public static IntegrationException FromStatus(string service, HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new($"{service}: anahtar geçersiz veya yetkisi yetersiz ({(int)status})."),
        HttpStatusCode.NotFound => new($"{service}: kaynak bulunamadı (404)."),
        HttpStatusCode.TooManyRequests => new($"{service}: istek sınırına takıldı, daha sonra tekrar denenecek.", true),
        _ when (int)status >= 500 => new($"{service}: servis geçici olarak yanıt vermiyor ({(int)status}).", true),
        _ => new($"{service}: beklenmeyen yanıt ({(int)status}).")
    };
}

public sealed record GitHubUser(long Id, string Login, string? Name, string? AvatarUrl, int PublicRepos, string HtmlUrl);
public sealed record CopilotSeat(string Login, DateTime? LastActivityAt, string? LastActivityEditor, DateTime? CreatedAt);
public sealed record ClaudeCodeDay(string Actor, int Sessions, int LinesAdded, int LinesRemoved, int Commits, int PullRequests,
    int Accepted, int Rejected, long Tokens, string? Terminal, IReadOnlyList<string> Models);
public sealed record WakaTimeDay(DateTime Date, int Seconds, IReadOnlyList<(string Name, int Seconds)> Languages, IReadOnlyList<(string Name, int Seconds)> Editors);
public sealed record AnthropicModel(string Id, string? DisplayName);
public sealed record ToolCallResult(JsonElement Input, int InputTokens, int OutputTokens, string Model);

/// <summary>GitHub REST API: user lookup, commit e-mails of a user in a repository, Copilot seat activity.</summary>
public sealed class GitHubClient
{
    private readonly HttpClient _http;

    public GitHubClient(HttpClient http)
    {
        _http = http;
        _http.BaseAddress ??= new Uri("https://api.github.com/");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DeveloperIntelligencePlatform/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public static bool IsValidLogin(string? login) =>
        !string.IsNullOrWhiteSpace(login) && login.Length <= 39 &&
        System.Text.RegularExpressions.Regex.IsMatch(login, "^[A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38}$");

    /// <summary>owner/repo of a github.com URL, or null.</summary>
    public static (string Owner, string Repo)? ParseRepo(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = u.AbsolutePath.Trim('/').Split('/');
        if (parts.Length < 2) return null;
        var repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        return IsValidLogin(parts[0]) && repo.Length > 0 ? (parts[0], repo) : null;
    }

    public async Task<GitHubUser?> GetUserAsync(string login, string? token, CancellationToken ct)
    {
        if (!IsValidLogin(login)) return null;
        using var res = await SendAsync($"users/{Uri.EscapeDataString(login)}", token, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("GitHub", res.StatusCode);
        return ParseUser(await res.Content.ReadAsStringAsync(ct));
    }

    public static GitHubUser? ParseUser(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (!r.TryGetProperty("id", out var id) || !r.TryGetProperty("login", out var login)) return null;
        return new GitHubUser(id.GetInt64(), login.GetString() ?? "", Str(r, "name"), Str(r, "avatar_url"),
            r.TryGetProperty("public_repos", out var pr) && pr.ValueKind == JsonValueKind.Number ? pr.GetInt32() : 0, Str(r, "html_url") ?? "");
    }

    /// <summary>E-mail addresses the user committed with in the repository (first 100 commits of that author).</summary>
    public async Task<HashSet<string>> GetCommitEmailsAsync(string owner, string repo, string login, string? token, CancellationToken ct)
    {
        using var res = await SendAsync($"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/commits?author={Uri.EscapeDataString(login)}&per_page=100", token, ct);
        if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("GitHub", res.StatusCode);
        return ParseCommitEmails(await res.Content.ReadAsStringAsync(ct), login);
    }

    public static HashSet<string> ParseCommitEmails(string json, string login)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return set;
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            var author = c.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "login") : null;
            if (author == null || !author.Equals(login, StringComparison.OrdinalIgnoreCase)) continue;
            if (c.TryGetProperty("commit", out var commit) && commit.TryGetProperty("author", out var ca))
            {
                var email = Str(ca, "email");
                if (!string.IsNullOrWhiteSpace(email) && email.Contains('@') && email.Length <= 200) set.Add(email.Trim().ToLowerInvariant());
            }
        }
        return set;
    }

    /// <summary>Checks the token: returns the hourly request limit and the remaining requests.</summary>
    public async Task<(int Limit, int Remaining)> GetRateLimitAsync(string? token, CancellationToken ct)
    {
        using var res = await SendAsync("rate_limit", token, ct);
        if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("GitHub", res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var core = doc.RootElement.GetProperty("resources").GetProperty("core");
        return (core.GetProperty("limit").GetInt32(), core.GetProperty("remaining").GetInt32());
    }

    public async Task<List<CopilotSeat>> GetCopilotSeatsAsync(string org, string token, CancellationToken ct)
    {
        var seats = new List<CopilotSeat>();
        for (var page = 1; page <= 20; page++)
        {
            using var res = await SendAsync($"orgs/{Uri.EscapeDataString(org)}/copilot/billing/seats?per_page=100&page={page}", token, ct);
            if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("GitHub Copilot", res.StatusCode);
            var batch = ParseSeats(await res.Content.ReadAsStringAsync(ct));
            seats.AddRange(batch);
            if (batch.Count < 100) break;
        }
        return seats;
    }

    public static List<CopilotSeat> ParseSeats(string json)
    {
        var list = new List<CopilotSeat>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("seats", out var seats) || seats.ValueKind != JsonValueKind.Array) return list;
        foreach (var s in seats.EnumerateArray())
        {
            var login = s.TryGetProperty("assignee", out var a) && a.ValueKind == JsonValueKind.Object ? Str(a, "login") : null;
            if (string.IsNullOrWhiteSpace(login)) continue;
            list.Add(new CopilotSeat(login.ToLowerInvariant(), Date(Str(s, "last_activity_at")), Str(s, "last_activity_editor"), Date(Str(s, "created_at"))));
        }
        return list;
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string? token, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        if (!string.IsNullOrWhiteSpace(token)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            return await _http.SendAsync(req, ct);
        }
        catch (HttpRequestException)
        {
            throw new IntegrationException("GitHub'a bağlanılamadı (ağ hatası).", true);
        }
    }

    internal static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static DateTime? Date(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;
}

/// <summary>Anthropic APIs: Messages (tool use) for code review, model list, Claude Code Analytics (admin key).</summary>
public sealed class AnthropicClient
{
    private readonly HttpClient _http;

    public AnthropicClient(HttpClient http)
    {
        _http = http;
        _http.BaseAddress ??= new Uri("https://api.anthropic.com/");
    }

    public async Task<List<AnthropicModel>> ListModelsAsync(string apiKey, CancellationToken ct)
    {
        using var req = Request(HttpMethod.Get, "v1/models?limit=100", apiKey);
        using var res = await Send(req, ct);
        if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("Anthropic", res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var list = new List<AnthropicModel>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var m in data.EnumerateArray())
            {
                var id = GitHubClient.Str(m, "id");
                if (id != null) list.Add(new AnthropicModel(id, GitHubClient.Str(m, "display_name")));
            }
        return list;
    }

    /// <summary>Calls the Messages API forcing a single tool call and returns the tool input (structured output).</summary>
    public async Task<ToolCallResult> CallToolAsync(string apiKey, string model, string system, string user, object tool, string toolName,
        int maxTokens, CancellationToken ct)
    {
        using var req = Request(HttpMethod.Post, "v1/messages", apiKey);
        req.Content = JsonContent.Create(new
        {
            model,
            max_tokens = maxTokens,
            system,
            tools = new[] { tool },
            tool_choice = new { type = "tool", name = toolName },
            messages = new[] { new { role = "user", content = user } }
        });
        using var res = await Send(req, ct);
        if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("Anthropic", res.StatusCode);
        return ParseToolCall(await res.Content.ReadAsStringAsync(ct), toolName);
    }

    public static ToolCallResult ParseToolCall(string json, string toolName)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        int inTok = 0, outTok = 0;
        if (root.TryGetProperty("usage", out var u))
        {
            inTok = u.TryGetProperty("input_tokens", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : 0;
            outTok = u.TryGetProperty("output_tokens", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetInt32() : 0;
        }
        var model = GitHubClient.Str(root, "model") ?? "";
        if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                if (GitHubClient.Str(block, "type") == "tool_use" && GitHubClient.Str(block, "name") == toolName && block.TryGetProperty("input", out var input))
                    return new ToolCallResult(input.Clone(), inTok, outTok, model);
        throw new IntegrationException("Anthropic: model yapılandırılmış değerlendirme döndürmedi.", true);
    }

    /// <summary>Claude Code Analytics API: per-user activity of one day (organization admin key).</summary>
    public async Task<List<ClaudeCodeDay>> GetClaudeCodeDayAsync(string adminKey, DateOnly day, CancellationToken ct)
    {
        var list = new List<ClaudeCodeDay>();
        string? page = null;
        for (var i = 0; i < 50; i++)
        {
            var path = $"v1/organizations/usage_report/claude_code?starting_at={day:yyyy-MM-dd}&limit=1000" + (page != null ? $"&page={Uri.EscapeDataString(page)}" : "");
            using var req = Request(HttpMethod.Get, path, adminKey);
            using var res = await Send(req, ct);
            if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("Claude Code Analytics", res.StatusCode);
            var (items, next) = ParseClaudeCodeDay(await res.Content.ReadAsStringAsync(ct));
            list.AddRange(items);
            if (string.IsNullOrEmpty(next)) break;
            page = next;
        }
        return list;
    }

    public static (List<ClaudeCodeDay> Items, string? NextPage) ParseClaudeCodeDay(string json)
    {
        var list = new List<ClaudeCodeDay>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in data.EnumerateArray())
            {
                var actor = r.TryGetProperty("actor", out var a) ? (GitHubClient.Str(a, "email_address") ?? GitHubClient.Str(a, "api_key_name")) : null;
                if (string.IsNullOrWhiteSpace(actor)) continue;
                var core = r.TryGetProperty("core_metrics", out var c) ? c : default;
                int sessions = Int(core, "num_sessions"), added = 0, removed = 0;
                if (core.ValueKind == JsonValueKind.Object && core.TryGetProperty("lines_of_code", out var loc))
                {
                    added = Int(loc, "added");
                    removed = Int(loc, "removed");
                }
                int accepted = 0, rejected = 0;
                if (r.TryGetProperty("tool_actions", out var ta) && ta.ValueKind == JsonValueKind.Object)
                    foreach (var t in ta.EnumerateObject())
                    {
                        accepted += Int(t.Value, "accepted");
                        rejected += Int(t.Value, "rejected");
                    }
                long tokens = 0;
                var models = new List<string>();
                if (r.TryGetProperty("model_breakdown", out var mb) && mb.ValueKind == JsonValueKind.Array)
                    foreach (var m in mb.EnumerateArray())
                    {
                        var name = GitHubClient.Str(m, "model");
                        if (name != null) models.Add(name);
                        if (m.TryGetProperty("tokens", out var tk) && tk.ValueKind == JsonValueKind.Object)
                            foreach (var p in tk.EnumerateObject())
                                if (p.Value.ValueKind == JsonValueKind.Number) tokens += p.Value.GetInt64();
                    }
                list.Add(new ClaudeCodeDay(actor.Trim().ToLowerInvariant(), sessions, added, removed, Int(core, "commits_by_claude_code"),
                    Int(core, "pull_requests_by_claude_code"), accepted, rejected, tokens, GitHubClient.Str(r, "terminal_type"), models));
            }
        }
        var hasMore = root.TryGetProperty("has_more", out var hm) && hm.ValueKind == JsonValueKind.True;
        return (list, hasMore ? GitHubClient.Str(root, "next_page") : null);
    }

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? (int)Math.Clamp(v.GetDouble(), 0, int.MaxValue) : 0;

    private static HttpRequestMessage Request(HttpMethod method, string path, string key)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("x-api-key", key);
        req.Headers.Add("anthropic-version", "2023-06-01");
        return req;
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(req, ct);
        }
        catch (HttpRequestException)
        {
            throw new IntegrationException("Anthropic API'ye bağlanılamadı (ağ hatası).", true);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IntegrationException("Anthropic API zaman aşımına uğradı.", true);
        }
    }
}

/// <summary>WakaTime: daily coding time per language / editor of a person (personal API key).</summary>
public sealed class WakaTimeClient
{
    private readonly HttpClient _http;

    public WakaTimeClient(HttpClient http)
    {
        _http = http;
        _http.BaseAddress ??= new Uri("https://wakatime.com/api/v1/");
    }

    public async Task<List<WakaTimeDay>> GetSummariesAsync(string apiKey, DateOnly start, DateOnly end, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"users/current/summaries?start={start:yyyy-MM-dd}&end={end:yyyy-MM-dd}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(apiKey)));
        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(req, ct);
        }
        catch (HttpRequestException)
        {
            throw new IntegrationException("WakaTime'a bağlanılamadı (ağ hatası).", true);
        }
        using (res)
        {
            if (!res.IsSuccessStatusCode) throw IntegrationException.FromStatus("WakaTime", res.StatusCode);
            return ParseSummaries(await res.Content.ReadAsStringAsync(ct));
        }
    }

    public static List<WakaTimeDay> ParseSummaries(string json)
    {
        var list = new List<WakaTimeDay>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
        foreach (var d in data.EnumerateArray())
        {
            var date = d.TryGetProperty("range", out var r) ? GitHubClient.Date(GitHubClient.Str(r, "date")) : null;
            if (date == null) continue;
            var seconds = d.TryGetProperty("grand_total", out var gt) && gt.TryGetProperty("total_seconds", out var ts) && ts.ValueKind == JsonValueKind.Number
                ? (int)Math.Min(ts.GetDouble(), 86400) : 0;
            list.Add(new WakaTimeDay(date.Value.Date, seconds, Items(d, "languages"), Items(d, "editors")));
        }
        return list;
    }

    private static List<(string, int)> Items(JsonElement d, string name)
    {
        var list = new List<(string, int)>();
        if (!d.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var x in arr.EnumerateArray())
        {
            var n = GitHubClient.Str(x, "name");
            var s = x.TryGetProperty("total_seconds", out var t) && t.ValueKind == JsonValueKind.Number ? (int)Math.Min(t.GetDouble(), 86400) : 0;
            if (n != null && s > 0) list.Add((n.Length > 60 ? n[..60] : n, s));
        }
        return list.OrderByDescending(x => x.Item2).Take(8).ToList();
    }
}
