using System.Text.Json;
using System.Threading.Channels;
using Dip.Analysis;
using Dip.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Services;

/// <summary>Signals the review worker that new reviews are pending.</summary>
public sealed class CodeReviewQueue
{
    private readonly Channel<int> _channel = Channel.CreateUnbounded<int>();
    public void Enqueue(int reviewId) => _channel.Writer.TryWrite(reviewId);
    public ChannelReader<int> Reader => _channel.Reader;
}

/// <summary>Runs pending Rater (EvalOps) code reviews one at a time in the background (polls every 5 minutes for retries).</summary>
public sealed class CodeReviewWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly CodeReviewQueue _queue;
    private readonly ILogger<CodeReviewWorker> _logger;

    public CodeReviewWorker(IServiceScopeFactory scopes, CodeReviewQueue queue, ILogger<CodeReviewWorker> logger)
    {
        _scopes = scopes;
        _queue = queue;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                List<int> pending;
                using (var scope = _scopes.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<DipDbContext>();
                    // reviews interrupted by a restart are retried
                    await db.CodeReviews.Where(r => r.Status == ReviewStatus.Running).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ReviewStatus.Pending), stoppingToken);
                    pending = await db.CodeReviews.Where(r => r.Status == ReviewStatus.Pending).OrderBy(r => r.Id).Select(r => r.Id).Take(50).ToListAsync(stoppingToken);
                }
                foreach (var id in pending)
                {
                    using var scope = _scopes.CreateScope();
                    var outcome = await scope.ServiceProvider.GetRequiredService<CodeReviewService>().ProcessAsync(id, stoppingToken);
                    if (outcome == ReviewOutcome.Paused) break; // disabled, no key or daily limit reached
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Code review worker failed");
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            wait.CancelAfter(TimeSpan.FromMinutes(5));
            try { await _queue.Reader.WaitToReadAsync(wait.Token); } catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
            while (_queue.Reader.TryRead(out _)) { }
        }
    }
}

public enum ReviewOutcome { Done, Retry, Paused, Skipped }

/// <summary>
/// "Rater (EvalOps) kod değerlendirmesi": a background, evidence-based second opinion on a developer's own code.
/// Only redacted samples of code the person wrote (git blame) are sent; the result is validated and shown next to the
/// rule-based scores, never mixed into them.
/// </summary>
public sealed class CodeReviewService
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly DipDbContext _db;
    private readonly SettingsService _settings;
    private readonly AnthropicClient _anthropic;
    private readonly ILogger<CodeReviewService> _logger;

    public CodeReviewService(DipDbContext db, SettingsService settings, AnthropicClient anthropic, ILogger<CodeReviewService> logger)
    {
        _db = db;
        _settings = settings;
        _anthropic = anthropic;
        _logger = logger;
    }

    public sealed record Config(bool Enabled, bool KeyConfigured, bool RequireConsent, int MaxSnippets, int DailyLimit, string Model);

    public async Task<Config> GetConfigAsync(CancellationToken ct) => new(
        await _settings.GetBoolAsync(SettingKeys.CodeReviewEnabled, false, ct),
        await _settings.IsConfiguredAsync(SettingKeys.AnthropicApiKey, ct),
        await _settings.GetBoolAsync(SettingKeys.CodeReviewRequireConsent, true, ct),
        await _settings.GetIntAsync(SettingKeys.CodeReviewMaxSnippets, 8, 2, 20, ct),
        await _settings.GetIntAsync(SettingKeys.CodeReviewDailyLimit, 100, 1, 5000, ct),
        await _settings.GetAsync(SettingKeys.AnthropicModel, ct) is { Length: > 0 } m ? m : SettingKeys.DefaultModel);

    /// <summary>
    /// Creates the review entity for a new assessment (saved together with it). When exactly the same code was already reviewed
    /// for this person, the earlier result is reused instead of paying for a new call.
    /// </summary>
    public async Task<CodeReview> PrepareAsync(Assessment assessment, Employee employee, IReadOnlyList<ReviewSnippet> snippets, int redactions, CancellationToken ct)
    {
        var hash = CodeReviewSampler.Fingerprint(snippets);
        var review = new CodeReview
        {
            Assessment = assessment,
            EmployeeId = employee.Id,
            SnippetsJson = JsonSerializer.Serialize(snippets, Json),
            SnippetHash = hash,
            SnippetCount = snippets.Count,
            LinesSent = snippets.Sum(s => s.EndLine - s.StartLine + 1),
            Redactions = redactions
        };
        var previous = await _db.CodeReviews.AsNoTracking()
            .Where(r => r.EmployeeId == employee.Id && r.SnippetHash == hash && r.Status == ReviewStatus.Completed && r.ResultJson != null)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (previous != null)
        {
            review.Status = ReviewStatus.Completed;
            review.ResultJson = previous.ResultJson;
            review.Model = previous.Model;
            review.CompletedAt = DateTime.UtcNow;
            review.ReusedFromId = previous.ReusedFromId ?? previous.Id;
            if (JsonSerializer.Deserialize<CodeReviewResult>(previous.ResultJson!, Json) is { } prevResult)
            {
                // the same code was reviewed before: carry over the plan items the person already finished
                var done = await _db.Recommendations.AsNoTracking()
                    .Where(r => r.AssessmentId == previous.AssessmentId && r.Source == RecommendationSources.Rater && r.Completed)
                    .Select(r => r.Title).ToListAsync(ct);
                AddPlanItems(assessment, prevResult, done);
            }
        }
        _db.CodeReviews.Add(review);
        return review;
    }

    /// <summary>
    /// Puts the review's improvements into the assessment's development plan (Source = rater), so the employee sees them next
    /// to the rule-based items, can open the code and tick them off.
    /// </summary>
    internal static void AddPlanItems(Assessment assessment, CodeReviewResult result, IReadOnlyCollection<string> completedTitles)
    {
        assessment.Recommendations.RemoveAll(r => r.Source == RecommendationSources.Rater);
        foreach (var item in CodeReviewPlan.Build(result))
        {
            assessment.Recommendations.Add(new Recommendation
            {
                Skill = item.Skill,
                Priority = item.Priority,
                Title = item.Title,
                Detail = item.Detail,
                Source = RecommendationSources.Rater,
                FilePath = item.File,
                Line = item.Line,
                Completed = completedTitles.Contains(item.Title, StringComparer.OrdinalIgnoreCase)
            });
        }
    }

    public async Task<ReviewOutcome> ProcessAsync(int reviewId, CancellationToken ct)
    {
        var review = await _db.CodeReviews.Include(r => r.Assessment).ThenInclude(a => a!.Recommendations)
            .FirstOrDefaultAsync(r => r.Id == reviewId, ct);
        if (review?.Assessment == null || review.Status != ReviewStatus.Pending) return ReviewOutcome.Skipped;

        var cfg = await GetConfigAsync(ct);
        if (!cfg.Enabled || !cfg.KeyConfigured) return ReviewOutcome.Paused;
        var since = DateTime.UtcNow.Date;
        var today = await _db.CodeReviews.CountAsync(r => r.CompletedAt >= since && r.ReusedFromId == null && r.Model != null && r.Status == ReviewStatus.Completed, ct);
        if (today >= cfg.DailyLimit) return ReviewOutcome.Paused;

        var employee = await _db.Employees.AsNoTracking().FirstAsync(e => e.Id == review.EmployeeId, ct);
        if (cfg.RequireConsent && !employee.AiReviewConsent)
        {
            Fail(review, "Çalışanın Rater (EvalOps) değerlendirmesi onayı yok.");
            await _db.SaveChangesAsync(ct);
            return ReviewOutcome.Skipped;
        }

        var snippets = JsonSerializer.Deserialize<List<ReviewSnippet>>(review.SnippetsJson, Json) ?? new();
        if (snippets.Count == 0)
        {
            Fail(review, "Değerlendirilecek kod parçası yok.");
            await _db.SaveChangesAsync(ct);
            return ReviewOutcome.Skipped;
        }

        review.Status = ReviewStatus.Running;
        review.StartedAt = DateTime.UtcNow;
        review.Attempts++;
        await _db.SaveChangesAsync(ct);

        try
        {
            var key = await _settings.GetAsync(SettingKeys.AnthropicApiKey, ct) ?? "";
            var languages = string.IsNullOrEmpty(review.Assessment.LanguagesJson)
                ? new Dictionary<string, int>()
                : JsonSerializer.Deserialize<Dictionary<string, int>>(review.Assessment.LanguagesJson) ?? new();
            var user = CodeReviewPrompt.BuildUserMessage(snippets, employee.Level, employee.Specialty, languages);
            var call = await _anthropic.CallToolAsync(key, cfg.Model, CodeReviewPrompt.System, user, CodeReviewPrompt.ToolSchema,
                CodeReviewPrompt.ToolName, 4000, ct);
            var result = CodeReviewValidator.Normalize(call.Input, snippets);
            review.ResultJson = JsonSerializer.Serialize(result, Json);
            review.Model = string.IsNullOrEmpty(call.Model) ? cfg.Model : call.Model;
            review.InputTokens = call.InputTokens;
            review.OutputTokens = call.OutputTokens;
            review.Status = ReviewStatus.Completed;
            review.Error = null;
            review.CompletedAt = DateTime.UtcNow;
            var completed = review.Assessment.Recommendations
                .Where(r => r.Source == RecommendationSources.Rater && r.Completed).Select(r => r.Title).ToList();
            AddPlanItems(review.Assessment, result, completed);
            await _db.SaveChangesAsync(ct);
            return ReviewOutcome.Done;
        }
        catch (IntegrationException ex)
        {
            if (ex.Retryable && review.Attempts < 3)
            {
                review.Status = ReviewStatus.Pending;
                review.Error = Neutral(ex.Message);
            }
            else Fail(review, ex.Message);
            await _db.SaveChangesAsync(CancellationToken.None);
            return ex.Retryable ? ReviewOutcome.Paused : ReviewOutcome.Retry;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            _logger.LogWarning(ex, "Code review {Id} produced an invalid result", review.Id);
            Fail(review, "Model geçersiz bir değerlendirme döndürdü.");
            await _db.SaveChangesAsync(CancellationToken.None);
            return ReviewOutcome.Retry;
        }
    }

    /// <summary>Errors are shown on the Rater (EvalOps) tab: keep them free of the underlying provider's name.</summary>
    internal static string Neutral(string message) => message
        .Replace("Anthropic API'ye", "Değerlendirme motoruna")
        .Replace("Anthropic API", "Değerlendirme motoru")
        .Replace("Anthropic", "Değerlendirme motoru")
        .Replace("Claude", "Değerlendirme motoru");

    private static void Fail(CodeReview review, string message)
    {
        message = Neutral(message);
        review.Status = ReviewStatus.Failed;
        review.Error = message.Length > 500 ? message[..500] : message;
        review.CompletedAt = DateTime.UtcNow;
    }
}
