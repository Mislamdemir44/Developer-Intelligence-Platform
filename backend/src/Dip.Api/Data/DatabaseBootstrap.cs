using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Data;

/// <summary>Applies EF Core migrations. Databases created by the early EnsureCreated-based MVP are rebuilt in Development.</summary>
public static class DatabaseBootstrap
{
    public static async Task MigrateAsync(DipDbContext db, IHostEnvironment env, ILogger logger)
    {
        if (await IsLegacySchemaAsync(db))
        {
            if (!env.IsDevelopment())
                throw new InvalidOperationException(
                    "Database schema was created without migrations. Back up the data, drop the database and restart.");
            logger.LogWarning("Legacy (EnsureCreated) schema found in Development: dropping and recreating the database with migrations.");
            await db.Database.EnsureDeletedAsync();
        }

        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0) logger.LogInformation("Applying migrations: {Migrations}", string.Join(", ", pending));
        await db.Database.MigrateAsync();
        await UpgradeDataAsync(db, logger);
    }

    /// <summary>
    /// Idempotent data upgrades that are not schema changes. Skills became language independent:
    /// CSharp -> Language, AspNetCore -> Framework, EfCoreSql -> DataAccess.
    /// </summary>
    private static async Task UpgradeDataAsync(DipDbContext db, ILogger logger)
    {
        var renamed = 0;
        foreach (var (oldName, newName) in new[] { ("CSharp", "Language"), ("AspNetCore", "Framework"), ("EfCoreSql", "DataAccess") })
        {
            renamed += await db.Database.ExecuteSqlRawAsync("UPDATE \"SkillAssessments\" SET \"Skill\" = {0} WHERE \"Skill\" = {1}", newName, oldName);
            renamed += await db.Database.ExecuteSqlRawAsync("UPDATE \"EvidenceItems\" SET \"Skill\" = {0} WHERE \"Skill\" = {1}", newName, oldName);
            renamed += await db.Database.ExecuteSqlRawAsync("UPDATE \"Recommendations\" SET \"Skill\" = {0} WHERE \"Skill\" = {1}", newName, oldName);
            renamed += await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"Benchmarks\" SET \"WeightsJson\" = replace(\"WeightsJson\", {0}, {1}) WHERE \"WeightsJson\" LIKE {2}",
                $"\"{oldName}\"", $"\"{newName}\"", $"%\"{oldName}\"%");
        }
        if (renamed > 0) logger.LogInformation("Upgraded {Rows} rows to language-independent skill names", renamed);

        // Users created before token revocation existed get their own security stamp.
        await db.Database.ExecuteSqlRawAsync("UPDATE \"Users\" SET \"SecurityStamp\" = md5(random()::text || \"Id\"::text) WHERE \"SecurityStamp\" = '' OR \"SecurityStamp\" IS NULL");
    }

    private static async Task<bool> IsLegacySchemaAsync(DipDbContext db)
    {
        if (!await db.Database.CanConnectAsync()) return false;
        var conn = db.Database.GetDbConnection();
        var wasOpen = conn.State == System.Data.ConnectionState.Open;
        if (!wasOpen) await conn.OpenAsync();
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT (SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'Employees') > 0 " +
                "AND (SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = '__EFMigrationsHistory') = 0";
            var result = await cmd.ExecuteScalarAsync();
            return result is bool b && b;
        }
        finally
        {
            if (!wasOpen) await conn.CloseAsync();
        }
    }
}
