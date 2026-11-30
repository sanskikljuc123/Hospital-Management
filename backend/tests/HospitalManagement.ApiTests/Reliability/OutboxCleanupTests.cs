using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Data;
using Domain.Entities;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Services.Integrations;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-072, TEST_STRATEGY §8 rule 4: the clean-up every class that books runs in DisposeAsync
/// (<see cref="TestData.RemoveOwnNotificationsAsync"/>) removes its own patients' notifications, of every kind, and
/// nothing of another test.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class OutboxCleanupTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _own;
    private readonly TestData _foreign;
    private long? _otherTypeId;

    public OutboxCleanupTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _own = new TestData(_factory);
        _foreign = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // This class's own rows, whatever the test left: the foreign patient's notification and the message of another type.
    // Every clean-up runs even if one fails, and every failure is reported.
    public async Task DisposeAsync()
    {
        var errors = new List<Exception>();
        foreach (var cleanUp in new Func<Task>[] { _own.RemoveOwnNotificationsAsync, _foreign.RemoveOwnNotificationsAsync, RemoveOtherTypeAsync })
        {
            try
            {
                await cleanUp();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                errors.Add(e);
            }
        }
        if (errors.Count > 0) throw new AggregateException(errors);
    }

    private async Task RemoveOtherTypeAsync()
    {
        if (_otherTypeId is not { } id) return;
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().OutboxMessages
            .Where(m => m.Id == id).ExecuteDeleteAsync();
    }

    [Fact]
    [Trait("Risk", "R-072")]
    public async Task RemoveOwnNotifications_OwnAndForeignPatients_DeletesEveryOwnNotificationOfEveryStateAndNothingElse()
    {
        var doctorId = await _own.CreateDoctorAsync();
        var ownPatient = await _own.CreatePatientAsync();
        var appointmentId = await _own.CreateAppointmentAsync(ownPatient, doctorId, daysAhead: 23);
        using var admin = _own.Admin;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/Appointment/{appointmentId}/cancel", null)).StatusCode);
        // Created and booked outside TestData's helpers, registered by hand: a key on booked appointment ids would miss it.
        var directPatient = await CreatePatientDirectlyAsync(admin);
        _own.RegisterPatient(directPatient);
        var direct = await admin.PostAsJsonAsync("/api/Appointment", new
        {
            patientId = directPatient, doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(24).AddHours(9),
            durationMinutes = 30, reason = "Synthetic check-up"
        }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, direct.StatusCode);
        var foreignPatient = await _foreign.CreatePatientAsync();
        await _foreign.CreateAppointmentAsync(foreignPatient, await _foreign.CreateDoctorAsync(), daysAhead: 23);
        var otherTypeId = await AddMessageOfAnotherTypeAsync(ownPatient);
        _otherTypeId = otherTypeId;
        // Every state the clean-up must remove (rule 13): the own scheduled one delivered, the update failed.
        await MarkAsync(ownPatient, "Scheduled", failed: false);
        await MarkAsync(ownPatient, "Updated", failed: true);
        // Positive control (rules 4, 18): the same read-back finds every notification before the clean-up.
        Assert.Equal(["Scheduled delivered", "Updated failed"], await NotificationsForAsync(ownPatient));
        Assert.Equal(["Scheduled pending"], await NotificationsForAsync(directPatient));
        Assert.Equal(["Scheduled pending"], await NotificationsForAsync(foreignPatient));

        await _own.RemoveOwnNotificationsAsync();

        Assert.Empty(await NotificationsForAsync(ownPatient));
        Assert.Empty(await NotificationsForAsync(directPatient));
        Assert.Equal(["Scheduled pending"], await NotificationsForAsync(foreignPatient));
        Assert.Equal(1, await CountByIdAsync(otherTypeId));
    }

    private async Task<int> CreatePatientDirectlyAsync(HttpClient admin)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var response = await admin.PostAsJsonAsync("/api/Patient", new
        {
            userName = $"Test Patient {tag}", phone = 10000000, email = $"patient.{tag}@hospital.test",
            serviceId = await _own.ServiceIdAsync()
        }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
    }

    /// <summary>
    /// Names the own patient, so only the type condition keeps the clean-up away from it. Delivered already, so no
    /// processor run or health check of another class sees it.
    /// </summary>
    private async Task<long> AddMessageOfAnotherTypeAsync(int patientId)
    {
        var now = DateTime.UtcNow;
        var message = new OutboxMessage
        {
            Type = "CleanupTestMessage", Payload = $$"""{"PatientId": {{patientId}}}""", CreatedAt = now, NextAttemptAt = now, ProcessedAt = now
        };
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    /// <summary>
    /// Read straight from the database (rule 2): kind and state ("pending", "delivered", "failed") of one patient's
    /// notifications, oldest first.
    /// </summary>
    private async Task<List<string>> NotificationsForAsync(int patientId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // Filtered in PostgreSQL on the jsonb fields, so no other test's row is read (TEST_STRATEGY §8, rule 3).
        var rows = await db.Database.SqlQuery<NotificationRow>($"""
            SELECT "Payload" ->> 'Kind' AS "Kind", "ProcessedAt", "FailedAt" FROM "OutboxMessages"
            WHERE "Type" = {NotificationService.MessageType} AND "Payload" ->> 'PatientId' = {Text(patientId)}
            ORDER BY "Id"
            """).ToListAsync();
        return rows.Select(r => r.Kind + " " + (r.FailedAt != null ? "failed" : r.ProcessedAt != null ? "delivered" : "pending"))
            .ToList();
    }

    /// <summary>Sets the state of one patient's notification of one kind, as the processor would: delivered or failed.</summary>
    private async Task MarkAsync(int patientId, string kind, bool failed)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var id = Assert.Single(await db.Database.SqlQuery<long>($"""
            SELECT "Id" AS "Value" FROM "OutboxMessages"
            WHERE "Type" = {NotificationService.MessageType} AND "Payload" ->> 'PatientId' = {Text(patientId)}
              AND "Payload" ->> 'Kind' = {kind}
            """).ToListAsync());
        var now = DateTime.UtcNow;
        var target = db.OutboxMessages.Where(m => m.Id == id);
        var changed = failed
            ? await target.ExecuteUpdateAsync(u => u.SetProperty(m => m.FailedAt, now).SetProperty(m => m.LastError, "synthetic failure"))
            : await target.ExecuteUpdateAsync(u => u.SetProperty(m => m.ProcessedAt, now));
        Assert.Equal(1, changed);
    }

    private static string Text(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private sealed class NotificationRow
    {
        public string? Kind { get; set; }
        public DateTime? ProcessedAt { get; set; }
        public DateTime? FailedAt { get; set; }
    }

    private async Task<int> CountByIdAsync(long id)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().OutboxMessages.CountAsync(m => m.Id == id);
    }
}
