using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Dip.Api.Services;

// ---- contracts of the Python analysis service (snake_case JSON) ----------------------------------
public sealed class GitAnalysisResponse
{
    public GitRepoInfo Repository { get; set; } = new();
    public List<GitAuthorDto> Authors { get; set; } = new();
    public List<GitCommitDto> Commits { get; set; } = new();
    public List<GitFileDto> Files { get; set; } = new();
}

public sealed class GitRepoInfo
{
    public string? Head { get; set; }
    public string? Branch { get; set; }
}

public sealed class GitAuthorDto
{
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public int Commits { get; set; }
    public int AiCommits { get; set; }
    public int LinesAdded { get; set; }
    public int LinesDeleted { get; set; }
    public int AiLinesAdded { get; set; }
    public int TestLinesAdded { get; set; }
    public int FilesTouched { get; set; }
    public int AiCommitsFollowedUp { get; set; }
    public int CodeLinesAdded { get; set; }
    public int AiCodeLinesAdded { get; set; }
    public int ChurnedLines { get; set; }
    public int AiChurnedLines { get; set; }
}

public sealed class GitCommitDto
{
    public string Sha { get; set; } = "";
    public string AuthorEmail { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string Date { get; set; } = "";
    public string Message { get; set; } = "";
    public string? AiTool { get; set; }
    public bool IsAiAssisted { get; set; }
    public int LinesAdded { get; set; }
    public int LinesDeleted { get; set; }
    public List<GitFileChangeDto> Files { get; set; } = new();
}

public sealed class GitFileChangeDto
{
    public string Path { get; set; } = "";
    public int Added { get; set; }
    public int Deleted { get; set; }
}

public sealed class GitFileDto
{
    public string Path { get; set; } = "";
    public string Content { get; set; } = "";
    public bool IsTest { get; set; }
    public List<LineRangeDto> LineAuthors { get; set; } = new();
    public string? Language { get; set; }
    /// <summary>Static analysis for non-C# files (null for C#, which the API analyses with Roslyn).</summary>
    public FileAnalysisDto? Analysis { get; set; }
}

public sealed class FileAnalysisDto
{
    public string Language { get; set; } = "";
    public bool IsTest { get; set; }
    public bool Framework { get; set; }
    public string? FrameworkName { get; set; }
    public bool Data { get; set; }
    public List<FunctionDto> Functions { get; set; } = new();
    public List<ClassDto> Classes { get; set; } = new();
    public List<FindingDto> Findings { get; set; } = new();

    public Dip.Analysis.ExternalFileAnalysis ToModel() => new()
    {
        Language = Language,
        IsTest = IsTest,
        Framework = Framework,
        FrameworkName = FrameworkName ?? "",
        Data = Data,
        Functions = Functions.Select(f => new Dip.Analysis.ExternalFunction(f.Name, f.Type, f.Line, f.End, f.Cyclomatic, f.Nesting, f.Params,
            f.IsTest, f.HasAssert)).ToList(),
        Classes = Classes.Select(c => new Dip.Analysis.ExternalClass(c.Name, c.Line, c.End, c.Methods)).ToList(),
        Findings = Findings.Select(f => new Dip.Analysis.ExternalFinding(f.Rule, f.Skill, f.Severity, f.Line, f.Message, f.Snippet, f.Positive)).ToList(),
    };
}

public sealed class FunctionDto
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public int Line { get; set; }
    public int End { get; set; }
    public int Cyclomatic { get; set; } = 1;
    public int Nesting { get; set; }
    public int Params { get; set; }
    public bool IsTest { get; set; }
    public bool HasAssert { get; set; }
}

public sealed class ClassDto
{
    public string Name { get; set; } = "";
    public int Line { get; set; }
    public int End { get; set; }
    public int Methods { get; set; }
}

public sealed class FindingDto
{
    public string Rule { get; set; } = "";
    public string Skill { get; set; } = "";
    public string Severity { get; set; } = "Minor";
    public int Line { get; set; }
    public string Message { get; set; } = "";
    public string Snippet { get; set; } = "";
    public bool Positive { get; set; }
}

public sealed class LineRangeDto
{
    public int Start { get; set; }
    public int End { get; set; }
    public string Email { get; set; } = "";
    public string? Sha { get; set; }
}

public sealed class GitFileView
{
    public string Path { get; set; } = "";
    public string Rev { get; set; } = "";
    public List<GitFileLine> Lines { get; set; } = new();
    public List<GitCommitInfo> Commits { get; set; } = new();
}

public sealed class GitFileLine
{
    public int N { get; set; }
    public string Text { get; set; } = "";
    public string? Email { get; set; }
    public string? Sha { get; set; }
}

public sealed class GitCommitInfo
{
    public string Sha { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string AuthorEmail { get; set; } = "";
    public string Date { get; set; } = "";
    public string Title { get; set; } = "";
    public string? AiTool { get; set; }
}

public sealed class ClaudeParseResponse
{
    public List<ClaudeSessionDto> Sessions { get; set; } = new();
}

public sealed class ClaudeSessionDto
{
    public string SessionId { get; set; } = "";
    public string? StartedAt { get; set; }
    public string? EndedAt { get; set; }
    public string? Cwd { get; set; }
    public string? GitBranch { get; set; }
    public int Prompts { get; set; }
    public int PromptChars { get; set; }
    public int AssistantMessages { get; set; }
    public int ToolUses { get; set; }
    public int EditToolUses { get; set; }
    public int AiLinesWritten { get; set; }
    public List<string> FilesTouched { get; set; } = new();
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public List<string> PromptPreviews { get; set; } = new();
}

public sealed class AnalysisServiceException : Exception
{
    public AnalysisServiceException(string message) : base(message) { }
}

/// <summary>Typed HTTP client for the Python analysis service.</summary>
public sealed class AnalysisServiceClient
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;

    public AnalysisServiceClient(HttpClient http, IConfiguration config)
    {
        _http = http;
        var key = ServiceKey(config);
        if (!string.IsNullOrEmpty(key)) _http.DefaultRequestHeaders.Add("X-Service-Key", key);
    }

    /// <summary>Shared secret for the analysis service: AnalysisService:ServiceKey, or the content of AnalysisService:ServiceKeyFile.</summary>
    public static string? ServiceKey(IConfiguration config)
    {
        var key = config["AnalysisService:ServiceKey"];
        if (!string.IsNullOrWhiteSpace(key)) return key.Trim();
        var file = config["AnalysisService:ServiceKeyFile"];
        return !string.IsNullOrWhiteSpace(file) && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
    }

    public async Task<GitAnalysisResponse> AnalyzeGitAsync(string? url, string? localPath, string? branch, CancellationToken ct,
        string? accessToken = null)
    {
        var body = new { url, local_path = localPath, branch, max_commits = 5000, include_files = true, access_token = accessToken };
        using var res = await _http.PostAsJsonAsync("/git/analyze", body, ct);
        await EnsureSuccess(res, ct);
        return await res.Content.ReadFromJsonAsync<GitAnalysisResponse>(Json, ct)
               ?? throw new AnalysisServiceException("Empty response from analysis service");
    }

    public async Task<GitFileView> GetFileAsync(string? url, string? localPath, string? branch, string? rev, string path, CancellationToken ct,
        string? accessToken = null)
    {
        var body = new { url, local_path = localPath, branch, rev, path, access_token = accessToken };
        using var res = await _http.PostAsJsonAsync("/git/file", body, ct);
        await EnsureSuccess(res, ct);
        return await res.Content.ReadFromJsonAsync<GitFileView>(Json, ct)
               ?? throw new AnalysisServiceException("Empty response from analysis service");
    }

    public async Task<ClaudeParseResponse> ParseClaudeLogsAsync(IEnumerable<(string FileName, Stream Content)> files, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (name, stream) in files)
        {
            var part = new StreamContent(stream);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
            form.Add(part, "files", name);
        }
        using var res = await _http.PostAsync("/claude/parse", form, ct);
        await EnsureSuccess(res, ct);
        return await res.Content.ReadFromJsonAsync<ClaudeParseResponse>(Json, ct)
               ?? throw new AnalysisServiceException("Empty response from analysis service");
    }

    private static async Task EnsureSuccess(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode) return;
        var text = await res.Content.ReadAsStringAsync(ct);
        throw new AnalysisServiceException($"Analysis service returned {(int)res.StatusCode}: {text}");
    }
}
