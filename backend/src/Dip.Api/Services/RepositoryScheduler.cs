using Dip.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Services;

/// <summary>Queues analyses for repositories whose automatic interval has elapsed (checked every few minutes).</summary>
public sealed class RepositoryScheduler : BackgroundService
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);
    private readonly IServiceScopeFactory _scopes;
    private readonly AnalysisQueue _queue;
    private readonly ILogger<RepositoryScheduler> _logger;

    public RepositoryScheduler(IServiceScopeFactory scopes, AnalysisQueue queue, ILogger<RepositoryScheduler> logger)
    {
        _scopes = scopes;
        _queue = queue;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        using var timer = new PeriodicTimer(CheckInterval);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Repository scheduler tick failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static bool IsDue(GitRepository repo, DateTime nowUtc) =>
        repo.AutoAnalyzeHours is > 0 &&
        (repo.LastAnalyzedAt == null || repo.LastAnalyzedAt.Value.AddHours(repo.AutoAnalyzeHours.Value) <= nowUtc);

    private async Task TickAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DipDbContext>();
        var now = DateTime.UtcNow;
        var repos = await db.Repositories.Where(r => r.AutoAnalyzeHours != null && r.AutoAnalyzeHours > 0).ToListAsync(ct);
        foreach (var repo in repos.Where(r => IsDue(r, now)))
        {
            var busy = await db.AnalysisRuns.AnyAsync(r => r.RepositoryId == repo.Id &&
                (r.Status == RunStatus.Queued || r.Status == RunStatus.Running), ct);
            if (busy) continue;
            var run = new AnalysisRun { RepositoryId = repo.Id, RequestedBy = "scheduler" };
            db.AnalysisRuns.Add(run);
            await db.SaveChangesAsync(ct);
            await _queue.EnqueueAsync(run.Id, ct);
            _logger.LogInformation("Scheduled analysis queued for {Repo} (run {RunId})", repo.Name, run.Id);
        }
    }
}
