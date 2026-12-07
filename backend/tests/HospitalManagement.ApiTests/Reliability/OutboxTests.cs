using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Services.Integrations;
using Services.Outbox;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// ARCHITECTURE D-8: notifications are recorded in the same transaction as the appointment and delivered afterwards,
/// with retries. A failing provider never fails or slows down the booking. Uses its own host with a controllable
/// e-mail gateway; the processor is run explicitly (no background timer in tests).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Disposed in IAsyncLifetime.DisposeAsync, which the analyzer does not see")]
public class OutboxTests : IAsyncLifetime
{
    private readonly ApiFixture _fixture;
    private readonly ControllableEmail _email = new();
    private ApiFactory _factory = null!;
    private TestData _data = null!;

    public OutboxTests(ApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(_fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEmailService>();
            services.AddSingleton<IEmailService>(_email);
        });
        _data = new TestData(_factory);
        return Task.CompletedTask;
    }

    // TEST_STRATEGY §8, rule 4: the outbox is shared, so this class removes the notifications of the patients it created.
    // Left behind, a failed one turns /health Degraded and a pending one is delivered by another test's processor run.
    public async Task DisposeAsync()
    {
        try
        {
            await _data.RemoveOwnNotificationsAsync();
        }
        finally
        {
            // A failed clean-up must not leave this test's host running.
            await _factory.DisposeAsync();
        }
    }

    [Fact]
    [Trait("Risk", "R-042")]
    [Trait("Scenario", "F-03.1")]
    public async Task Booking_ProviderDown_StillSucceeds_AndNotificationWaitsInOutbox()
    {
        _email.FailuresLeft = int.MaxValue;
        var (patientId, doctorId) = await PatientAndDoctorAsync();

        var appointmentId = await BookAsync(patientId, doctorId, daysAhead: 15);

        var message = await MessageForAsync(appointmentId);
        Assert.NotNull(message);
        Assert.Null(message!.ProcessedAt);
        Assert.Empty(_email.Sent);
        // Ids and state only: no contact details are stored in the outbox.
        Assert.DoesNotContain("@", message.Payload);
    }

    [Fact]
    [Trait("Risk", "R-042")]
    [Trait("Scenario", "F-03.1")]
    public async Task Processor_DeliversToThePatient_AndMarksTheMessage()
    {
        _email.FailuresLeft = 0;
        var (patientId, doctorId) = await PatientAndDoctorAsync();
        var appointmentId = await BookAsync(patientId, doctorId, daysAhead: 16);
        using var admin = _data.Admin;
        var address = (await admin.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/Patient/{patientId}", TestData.Json))
            .GetProperty("email").GetString();

        await ProcessAllAsync();

        var message = await MessageForAsync(appointmentId);
        Assert.NotNull(message!.ProcessedAt);
        // The outbox is shared: the other classes delete their notifications when they end, but a test that left one
        // (or a parallel run) would have it delivered here too, so an "Appointment scheduled" e-mail alone proves
        // nothing: it must go to this patient, once (TEST_STRATEGY §8, rule 3).
        Assert.Single(_email.Sent, s => s.To == address && s.Subject == "Appointment scheduled");
    }

    [Fact]
    [Trait("Risk", "R-042")]
    public async Task Processor_ProviderFails_RetriesLater_AndGivesUpAfterMaxAttempts()
    {
        _email.FailuresLeft = int.MaxValue;
        var (patientId, doctorId) = await PatientAndDoctorAsync();
        var appointmentId = await BookAsync(patientId, doctorId, daysAhead: 17);

        await ProcessAllAsync();
        var afterFirst = await MessageForAsync(appointmentId);
        Assert.Equal(1, afterFirst!.Attempts);
        Assert.Null(afterFirst.ProcessedAt);
        Assert.True(afterFirst.NextAttemptAt > DateTime.UtcNow, "the retry must be scheduled in the future");
        Assert.Contains("Simulated", afterFirst.LastError);

        for (var attempt = 2; attempt <= OutboxProcessor.MaxAttempts; attempt++)
        {
            await MakeDueAsync(afterFirst.Id);
            await ProcessAllAsync();
        }

        var final = await MessageForAsync(appointmentId);
        Assert.Equal(OutboxProcessor.MaxAttempts, final!.Attempts);
        Assert.NotNull(final.FailedAt);
        Assert.Null(final.ProcessedAt);
    }

    [Fact]
    [Trait("Risk", "R-042")]
    public async Task FailedBooking_LeavesNoNotificationBehind()
    {
        var (patientId, doctorId) = await PatientAndDoctorAsync();
        var firstId = await BookAsync(patientId, doctorId, daysAhead: 18);
        using var admin = _data.Admin;
        // The slot as stored, not a second reading of now, which could fall on the next day (rule 3).
        var slot = (await admin.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/Appointment/{firstId}", TestData.Json))
            .GetProperty("scheduledAt").GetString();
        // Only this patient's messages: other tests write to the same outbox at any time (TEST_STRATEGY §8).
        // The first booking's message shows that the filter finds this patient's notifications (rule 4).
        Assert.Equal(1, await CountMessagesForPatientAsync(patientId));
        // The same for the audit: this test's administrator has exactly the first booking's entry.
        Assert.Equal(firstId.ToString(System.Globalization.CultureInfo.InvariantCulture), await SingleBookingAuditedAsync(admin));

        // Same doctor, same slot: 409, the transaction rolls back.
        var response = await admin.PostAsJsonAsync("/api/Appointment", new
        {
            patientId, doctorId, scheduledAt = slot, durationMinutes = 30
        }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "The doctor already has an appointment in that time slot");
        Assert.Equal(1, await CountMessagesForPatientAsync(patientId));
        // Rule 5: the refused booking stored no appointment and wrote no audit entry either.
        var appointments = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/Appointment?patientId={patientId}", TestData.Json);
        Assert.Equal(firstId, Assert.Single(appointments.EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Equal(firstId.ToString(System.Globalization.CultureInfo.InvariantCulture), await SingleBookingAuditedAsync(admin));
    }

    /// <summary>The entity id of the one "Appointment.Created" entry of this test's administrator.</summary>
    private async Task<string?> SingleBookingAuditedAsync(HttpClient admin)
    {
        var entries = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>(
            $"/api/AuditLog?action=Appointment.Created&userId={Uri.EscapeDataString(_data.AdminUser.Subject)}", TestData.Json);
        return Assert.Single(entries.EnumerateArray()).GetProperty("entityId").GetString();
    }

    private async Task<(int PatientId, int DoctorId)> PatientAndDoctorAsync() =>
        (await _data.CreatePatientAsync(), await _data.CreateDoctorAsync());

    private Task<int> BookAsync(int patientId, int doctorId, int daysAhead) =>
        _data.CreateAppointmentAsync(patientId, doctorId, daysAhead);

    /// <summary>
    /// The appointment notifications in the outbox, oldest first. It is the only type enqueued today
    /// (NotificationService.MessageType); a new type would need its own check in the refused-booking test. Other types are skipped before the payload is read:
    /// another test may leave a message of its own type with a payload of another shape (OutboxHealthTests).
    /// </summary>
    private static async Task<List<(Domain.Entities.OutboxMessage Message, AppointmentNotification Notification)>> NotificationsAsync(
        Data.ApplicationDbContext db)
    {
        var messages = await db.OutboxMessages.Where(m => m.Type == NotificationService.MessageType)
            .OrderBy(m => m.Id).ToListAsync();
        // The payload is jsonb: PostgreSQL normalises spacing and key order, so parse it.
        return messages.Select(m => (m, System.Text.Json.JsonSerializer.Deserialize<AppointmentNotification>(m.Payload)!)).ToList();
    }

    /// <summary>
    /// Runs the processor until nothing is due. Bounded (rule 9, Q-048): in a working drain every pending message is
    /// claimed at most once, because delivery marks it processed and a failure reschedules it or marks it failed
    /// (OutboxProcessor.DeliverAsync). More claims than pending messages means one was claimed again: fail with that,
    /// instead of looping for ever.
    /// </summary>
    private async Task ProcessAllAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var pending = await db.OutboxMessages.CountAsync(m => m.ProcessedAt == null && m.FailedAt == null);
        var claims = new List<int> { await processor.ProcessPendingAsync() };
        while (claims[^1] > 0 && claims.Sum() <= pending)
            claims.Add(await processor.ProcessPendingAsync());
        Assert.True(claims[^1] == 0,
            $"The processor claimed {claims.Sum()} message(s) in {claims.Count} rounds ({string.Join(", ", claims)}) with only " +
            $"{pending} pending: a message was claimed again, so it was neither marked delivered nor rescheduled");
    }

    private async Task<Domain.Entities.OutboxMessage?> MessageForAsync(int appointmentId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return (await NotificationsAsync(db)).LastOrDefault(n => n.Notification.AppointmentId == appointmentId).Message;
    }

    private async Task MakeDueAsync(long messageId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var message = await db.OutboxMessages.SingleAsync(m => m.Id == messageId);
        message.NextAttemptAt = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
    }

    private async Task<int> CountMessagesForPatientAsync(int patientId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return (await NotificationsAsync(db)).Count(n => n.Notification.PatientId == patientId);
    }

    /// <summary>An e-mail gateway that fails a set number of times, then records what it sends.</summary>
    private sealed class ControllableEmail : IEmailService
    {
        public int FailuresLeft { get; set; }
        public ConcurrentBag<(string To, string Subject)> Sent { get; } = new();

        public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken = default)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new InvalidOperationException("Simulated provider outage");
            }
            Sent.Add((to, subject));
            return Task.CompletedTask;
        }
    }
}
