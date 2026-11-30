using System.Net;
using Data;
using Domain.Entities;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-046 on the real host and database: the "outbox" check is part of /health, its queries run on PostgreSQL, and a
/// failed notification turns /health Degraded — still 200, so an orchestrator keeps the instance in rotation.
/// The unit tests (OutboxMonitorTests) cover the boundaries.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class OutboxHealthTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private long? _messageId;

    public OutboxHealthTests(ApiFixture fixture) => _factory = fixture.Factory;

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: left behind, the failed message keeps /health Degraded for every later test within the
    // 24 h window. Removed here rather than in a finally, so a failed assertion stays the reported failure (rule 19).
    public async Task DisposeAsync()
    {
        if (_messageId is not { } id) return;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.OutboxMessages.Where(m => m.Id == id).ExecuteDeleteAsync();
    }

    [Fact]
    [Trait("Risk", "R-046")]
    public async Task FailedNotification_MakesHealthDegraded_ButStill200()
    {
        // The database is shared: other tests leave failed and overdue messages, so /health may be Degraded already.
        // Only an exact increase shows that this message was counted.
        var failedBefore = (int)(await OutboxEntryAsync()).Data["recentlyFailed"];

        var now = DateTime.UtcNow;
        var message = new OutboxMessage
        {
            Type = "HealthTestNotification", Payload = "{}", CreatedAt = now.AddMinutes(-40),
            NextAttemptAt = now.AddMinutes(-20), Attempts = 5, FailedAt = now.AddMinutes(-1),
            LastError = "InvalidOperationException: provider unavailable"
        };
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
        }
        _messageId = message.Id;

        var outbox = await OutboxEntryAsync();
        // The count first: whether Degraded alone would fail depends on the overdue rows other classes may leave.
        Assert.Equal(failedBefore + 1, (int)outbox.Data["recentlyFailed"]);
        Assert.Equal(HealthStatus.Degraded, outbox.Status);

        using var anonymous = _factory.ClientFor(null);
        var response = await anonymous.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", await response.Content.ReadAsStringAsync());
    }

    private async Task<HealthReportEntry> OutboxEntryAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(r => r.Name == "outbox");
        return report.Entries["outbox"];
    }
}
