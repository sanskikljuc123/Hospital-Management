using Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Services.Integrations;
using Testcontainers.PostgreSql;

namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// One real PostgreSQL container (same major version as docker-compose) and one API host per test run.
/// Isolation comes from data, not from separate databases: every test creates its own users, patients,
/// doctors and appointments with unique values and never relies on rows created by another test.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    // A password of its own per run, so a test can search the logs for it (R-017, Q-047): the default equals the user name.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        // The tag of docker-compose.yml. Not pinned to its digest: Testcontainers 3.10 cannot take one (R-040).
        .WithImage("postgres:17-alpine")
        .WithPassword("pw" + Guid.NewGuid().ToString("N"))
        .Build();

    public ApiFactory Factory { get; private set; } = null!;

    /// <summary>For a test class that needs its own host with test doubles, on the same database.</summary>
    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        Factory = new ApiFactory(_container.GetConnectionString());
        // Start the host once so migrations run before the first test.
        using var client = Factory.CreateClient();
        (await client.GetAsync("/alive")).EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        try
        {
            // Factory is null only when InitializeAsync failed; that failure is the one to report.
            if (Factory is not null) await AssertNoNotificationLeftAsync();
        }
        finally
        {
            try
            {
                if (Factory is not null) await Factory.DisposeAsync();
            }
            finally
            {
                await _container.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// TEST_STRATEGY §8, rule 4 (R-072): every class that books, changes or cancels an appointment removes its patients'
    /// notifications in DisposeAsync (TestData.RemoveOwnNotificationsAsync). A notification still here at the end fails the
    /// run, with its ids, instead of turning /health Degraded for whatever runs next.
    /// </summary>
    private async Task AssertNoNotificationLeftAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // Ids and kind only: the payload holds no personal data, and the message must not either.
        var left = await db.Database.SqlQuery<string>($"""
            SELECT concat('patient ', "Payload" ->> 'PatientId', ', appointment ', "Payload" ->> 'AppointmentId', ', ',
                          "Payload" ->> 'Kind') AS "Value"
            FROM "OutboxMessages" WHERE "Type" = {NotificationService.MessageType} ORDER BY "Id"
            """).ToListAsync();
        if (left.Count > 0)
            throw new InvalidOperationException(
                $"{left.Count} appointment notification(s) left in the outbox after the API tests ({string.Join("; ", left)}). " +
                "Causes: a test class that books, changes or cancels appointments without calling " +
                "TestData.RemoveOwnNotificationsAsync in DisposeAsync; a patient created outside TestData and not registered " +
                "with RegisterPatient; or a clean-up that failed (see the earlier failure). TEST_STRATEGY §8, rule 4");
    }
}

[CollectionDefinition(Name)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "xUnit names a collection definition this way")]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
