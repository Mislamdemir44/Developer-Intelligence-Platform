using System.Text.Json;
using Dip.Analysis;
using Dip.Api.Auth;
using Microsoft.EntityFrameworkCore;

namespace Dip.Api.Data;

public static class Seed
{
    public static readonly IReadOnlyDictionary<string, int> DefaultTargets = new Dictionary<string, int>
    {
        [Levels.Junior] = 45,
        [Levels.Mid] = 60,
        [Levels.Senior] = 75,
        [Levels.Expert] = 88,
    };

    public static async Task RunAsync(DipDbContext db, IConfiguration config, ILogger logger, bool forcePasswordChange = true)
    {
        if (!await db.Users.AnyAsync())
        {
            var email = config["Seed:AdminEmail"] ?? "admin@dip.local";
            var password = config["Seed:AdminPassword"] ?? "Admin123!";
            // Outside Development the well-known demo password is refused: set Seed__AdminPassword (DIP_ADMIN_PASSWORD).
            if (forcePasswordChange && (password == "Admin123!" || PasswordPolicy.Validate(password) != null))
                throw new InvalidOperationException("Seed:AdminPassword is the public demo password or too weak. Set a strong DIP_ADMIN_PASSWORD.");
            db.Users.Add(new AppUser { Email = email, PasswordHash = BCrypt.Net.BCrypt.HashPassword(password), Role = Roles.Admin, MustChangePassword = forcePasswordChange });
            logger.LogWarning("Seeded admin user {Email}. Change the password after first login.", email);
        }

        // One benchmark set (Junior..Expert) per specialty; specialties added in later versions are created on startup.
        var existing = (await db.Benchmarks.Select(b => b.Specialty).Distinct().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, (title, specialtyWeights)) in BenchmarkDefinition.Specialties)
        {
            if (existing.Contains(key)) continue;
            var weights = JsonSerializer.Serialize(specialtyWeights.ToDictionary(k => k.Key.ToString(), v => v.Value));
            foreach (var (level, target) in DefaultTargets)
            {
                db.Benchmarks.Add(new Benchmark
                {
                    Name = $"{level} {title}",
                    Specialty = key,
                    Level = level,
                    TargetScore = target,
                    WeightsJson = weights
                });
            }
        }

        if (!await db.Departments.AnyAsync())
        {
            var dept = new Department { Name = "Yazılım Geliştirme" };
            dept.Teams.Add(new Team { Name = "Platform" });
            db.Departments.Add(dept);
        }

        await db.SaveChangesAsync();
    }
}
