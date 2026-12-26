using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Data;

public class DipDbContext : DbContext
{
    public DipDbContext(DbContextOptions<DipDbContext> options) : base(options) { }

    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<GitRepository> Repositories => Set<GitRepository>();
    public DbSet<AnalysisRun> AnalysisRuns => Set<AnalysisRun>();
    public DbSet<GitAuthorStat> GitAuthorStats => Set<GitAuthorStat>();
    public DbSet<ClaudeSession> ClaudeSessions => Set<ClaudeSession>();
    public DbSet<Benchmark> Benchmarks => Set<Benchmark>();
    public DbSet<Assessment> Assessments => Set<Assessment>();
    public DbSet<SkillAssessment> SkillAssessments => Set<SkillAssessment>();
    public DbSet<Evidence> EvidenceItems => Set<Evidence>();
    public DbSet<Recommendation> Recommendations => Set<Recommendation>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<RuleSetting> RuleSettings => Set<RuleSetting>();
    public DbSet<CommitRecord> CommitRecords => Set<CommitRecord>();
    public DbSet<IntegrationSetting> IntegrationSettings => Set<IntegrationSetting>();
    public DbSet<AiUsageRecord> AiUsageRecords => Set<AiUsageRecord>();
    public DbSet<CodeReview> CodeReviews => Set<CodeReview>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Department>().HasIndex(x => x.Name).IsUnique();
        b.Entity<Team>().HasOne(x => x.Department).WithMany(x => x.Teams).HasForeignKey(x => x.DepartmentId);

        b.Entity<Employee>().HasIndex(x => x.Email).IsUnique();
        b.Entity<Employee>().HasOne(x => x.Team).WithMany(x => x.Employees).HasForeignKey(x => x.TeamId)
            .OnDelete(DeleteBehavior.SetNull);

        b.Entity<AppUser>().HasIndex(x => x.Email).IsUnique();
        b.Entity<AppUser>().HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId)
            .OnDelete(DeleteBehavior.SetNull);

        b.Entity<AnalysisRun>().HasOne(x => x.Repository).WithMany().HasForeignKey(x => x.RepositoryId);
        b.Entity<GitAuthorStat>().HasIndex(x => new { x.AnalysisRunId, x.Email });

        b.Entity<ClaudeSession>().HasIndex(x => new { x.EmployeeId, x.SessionId }).IsUnique();

        b.Entity<Benchmark>().HasIndex(x => new { x.Specialty, x.Level }).IsUnique();

        b.Entity<Assessment>().HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId);
        b.Entity<Assessment>().HasOne(x => x.AnalysisRun).WithMany().HasForeignKey(x => x.AnalysisRunId);
        b.Entity<Assessment>().HasOne(x => x.Benchmark).WithMany().HasForeignKey(x => x.BenchmarkId)
            .OnDelete(DeleteBehavior.SetNull);
        b.Entity<Assessment>().HasIndex(x => new { x.EmployeeId, x.CreatedAt });
        b.Entity<Assessment>().HasMany(x => x.Skills).WithOne().HasForeignKey(x => x.AssessmentId);
        b.Entity<Assessment>().HasMany(x => x.Evidence).WithOne().HasForeignKey(x => x.AssessmentId);
        b.Entity<Assessment>().HasMany(x => x.Recommendations).WithOne().HasForeignKey(x => x.AssessmentId);

        b.Entity<Evidence>().HasIndex(x => new { x.AssessmentId, x.Skill });
        b.Entity<AuditLog>().HasIndex(x => x.Timestamp);
        b.Entity<RuleSetting>().HasKey(x => x.RuleId);
        b.Entity<CommitRecord>().HasIndex(x => new { x.EmployeeId, x.Date });
        b.Entity<CommitRecord>().HasIndex(x => x.RepositoryId);

        b.Entity<IntegrationSetting>().HasKey(x => x.Key);
        b.Entity<AiUsageRecord>().HasIndex(x => new { x.Source, x.Date, x.ActorKey }).IsUnique();
        b.Entity<AiUsageRecord>().HasIndex(x => new { x.EmployeeId, x.Date });
        b.Entity<CodeReview>().HasOne(x => x.Assessment).WithMany().HasForeignKey(x => x.AssessmentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<CodeReview>().HasIndex(x => x.AssessmentId).IsUnique();
        b.Entity<CodeReview>().HasIndex(x => new { x.EmployeeId, x.SnippetHash });
        b.Entity<CodeReview>().HasIndex(x => x.Status);
    }
}
