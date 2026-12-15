using Data;
using Microsoft.EntityFrameworkCore;

namespace api.Infrastructure
{
    public static class DatabaseInitializer
    {
        /// <summary>Logged when the seed is on but the database already holds data.</summary>
        public const string SampleDataNotSeeded =
            "Sample data was not seeded because the database is not empty. To load it, reset the database: docker compose down -v";

        /// <summary>
        /// Applies pending EF Core migrations and optionally seeds sample data, controlled by
        /// Database:MigrateOnStartup and Database:SeedOnStartup. Retries while the database
        /// container is still starting.
        /// </summary>
        public static async Task InitializeDatabaseAsync(this WebApplication app, bool forceSeed)
        {
            var migrate = app.Configuration.GetValue("Database:MigrateOnStartup", false);
            var seed = forceSeed || app.Configuration.GetValue("Database:SeedOnStartup", false);
            if (!migrate && !seed) return;

            using var scope = app.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");

            if (migrate)
            {
                const int maxAttempts = 10;
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await context.Database.MigrateAsync();
                        break;
                    }
                    catch (Exception ex) when (attempt < maxAttempts)
                    {
                        logger.LogWarning("Database not ready (attempt {Attempt}/{Max}): {Message}", attempt, maxAttempts, ex.Message);
                        await Task.Delay(TimeSpan.FromSeconds(3));
                    }
                }
            }

            if (seed)
            {
                // The sample data goes only into an empty database (product owner, 2026-12-08): on an older one the API
                // still starts, and the log says how to get the sample data.
                if (await scope.ServiceProvider.GetRequiredService<Seed>().SeedSampleDataAsync() == SeedOutcome.Seeded)
                    logger.LogInformation("Sample data seeded");
                else
                    logger.LogWarning(SampleDataNotSeeded);
            }
        }
    }
}
