using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-088: two saves of the same appointment, both based on the same version, at the same moment. The version is
/// compared under the appointment's row lock, so the second save sees the first one's version and is refused
/// (BUSINESS_FLOWS F-04.6). R-170: a deletion waits for the same lock, so it sees a completion (F-16.11). R-084: reopening a
/// cancelled appointment and archiving its patient lock the patient's row, so the second sees the first. Runs against real PostgreSQL.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class ConcurrentAppointmentEditTests : IAsyncLifetime
{
    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public ConcurrentAppointmentEditTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.6")]
    public async Task PutAppointment_TwoSavesWithTheSameVersionAtOnce_OneIsSaved_TheOtherGets409()
    {
        var patientId = await _data.CreatePatientAsync();
        var id = await _data.CreateAppointmentAsync(patientId, await _data.CreateDoctorAsync(), daysAhead: 9);
        using var a = _factory.ClientFor(TestUser.Nurse());
        using var b = _factory.ClientFor(TestUser.Nurse());
        var loaded = await a.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync($"/api/Appointment/{id}")).StatusCode); // both signed in
        Assert.Equal(1, loaded.GetProperty("version").GetInt32()); // rule 18

        HttpResponseMessage[] responses;
        await using (var locked = await RowLockHolder.LockAppointmentAsync(_fixture.ConnectionString, id))
        {
            var sending = new[]
            {
                a.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(loaded, "Confirmed"), TestData.Json),
                b.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(loaded, "Scheduled"), TestData.Json),
            };
            await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30),
                "both saves to wait on the appointment row, so the second reads the first one's version");
            await locked.ReleaseAsync();
            responses = await Task.WhenAll(sending);
        }

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict,
            "Someone else changed this appointment in the meantime. Reload it and try again.");
        var winner = new[] { "Confirmed", "Scheduled" }.Where((_, i) => responses[i].StatusCode == HttpStatusCode.OK).Single();
        var stored = await a.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal((winner, 2), (stored.GetProperty("status").GetString(), stored.GetProperty("version").GetInt32())); // rule 20
        Assert.Equal(new[] { "Appointment.Updated", "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", id));
        Assert.Equal(2, await _data.NotificationCountAsync(patientId));
        foreach (var r in responses) r.Dispose();
    }

    [Fact]
    [Trait("Risk", "R-170")]
    [Trait("Scenario", "F-16.11")]
    public async Task DeleteAppointment_WhileTheDoctorCompletesIt_Returns409_TheCompletedVisitStays()
    {
        var (doctor, doctorId) = await _data.LinkedDoctorAsync();
        var id = await _data.StartedAppointmentAsync(await _data.CreatePatientAsync(), doctorId);
        using var byDoctor = _factory.ClientFor(doctor);
        using var admin = _data.Admin;
        var loaded = await byDoctor.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal("Scheduled", loaded.GetProperty("status").GetString()); // rule 18: deletable until it is completed

        await using var locked = await RowLockHolder.LockAppointmentAsync(_fixture.ConnectionString, id);
        var completing = byDoctor.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(loaded, "Completed"), TestData.Json);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 1, TimeSpan.FromSeconds(30), "the completion to wait first");
        var deleting = admin.DeleteAsync($"/api/Appointment/{id}");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30), "the deletion to queue behind it");
        await locked.ReleaseAsync();
        using var completed = await completing;
        using var deleted = await deleting;

        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        await ErrorBody.AssertRefusedAsync(deleted, HttpStatusCode.Conflict,
            "A completed appointment cannot be deleted; it is part of the patient's history.");
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal("Completed", stored.GetProperty("status").GetString()); // rule 20
        Assert.Equal(new[] { "Appointment.Updated", "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", id));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-06.3")]
    public async Task CancelAppointment_TwiceAtOnce_IsDoneOnce_TheSecondGets409()
    {
        var patientId = await _data.CreatePatientAsync();
        var id = await _data.CreateAppointmentAsync(patientId, await _data.CreateDoctorAsync(), daysAhead: 8);
        using var admin = _data.Admin;

        await AssertDoneOnceAsync(id, patientId, () => admin.PostAsync($"/api/Appointment/{id}/cancel", null),
            "A Cancelled appointment cannot be cancelled", "Cancelled", "Appointment.Updated");
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Risk", "R-022")]
    [Trait("Scenario", "F-11.1")]
    public async Task CorrectStatus_TwiceAtOnce_IsDoneOnce_TheSecondGets409()
    {
        var patientId = await _data.CreatePatientAsync();
        var (doctor, doctorId) = await _data.LinkedDoctorAsync();
        var id = await _data.StartedAppointmentAsync(patientId, doctorId);
        using var admin = _data.Admin;
        using var byDoctor = _factory.ClientFor(doctor);
        var loaded = await byDoctor.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        using var missed = await byDoctor.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(loaded, "NoShow"), TestData.Json);
        Assert.Equal(HttpStatusCode.OK, missed.StatusCode); // rule 18

        await AssertDoneOnceAsync(id, patientId, () => admin.PostAsJsonAsync($"/api/Appointment/{id}/correct-status",
                new { status = "Completed", reason = "The visit took place" }, TestData.Json),
            "A Completed appointment cannot be corrected to Completed", "Completed", "Appointment.StatusCorrected");
    }

    /// <summary>
    /// Sends the same request twice while the test holds the appointment's row. The second looks at the status again after the
    /// first one's commit, so the action is done, audited and notified once.
    /// </summary>
    private async Task AssertDoneOnceAsync(int id, int patientId, Func<Task<HttpResponseMessage>> send, string refusal, string status, string audited)
    {
        var auditBefore = await _data.AuditActionsAsync("Appointment", id);
        var notificationsBefore = await _data.NotificationCountAsync(patientId);
        await using var locked = await RowLockHolder.LockAppointmentAsync(_fixture.ConnectionString, id);
        var sending = new[] { send(), send() };
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30), "both requests to wait on the appointment row");
        await locked.ReleaseAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict, refusal);
        using var admin = _data.Admin;
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json); // rule 20
        Assert.Equal(status, stored.GetProperty("status").GetString());
        Assert.Equal(new[] { audited }.Concat(auditBefore).ToArray(), await _data.AuditActionsAsync("Appointment", id));
        Assert.Equal(notificationsBefore + 1, await _data.NotificationCountAsync(patientId));
        foreach (var r in responses) r.Dispose();
    }

    // Both requests look first (is the patient archived? has the patient a future appointment?) and then write, so without
    // the patient's lock both would succeed and an archived patient would have a visit again.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-084")]
    [Trait("Scenario", "F-02.14")]
    public async Task ArchiveThePatientAndReopenTheirCancelledAppointment_AtOnce_TheFirstWins(bool archiveFirst)
    {
        var patientId = await _data.CreatePatientAsync();
        var id = await _data.CreateAppointmentAsync(patientId, await _data.CreateDoctorAsync(), daysAhead: 7);
        using var admin = _data.Admin;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/Appointment/{id}/cancel", null)).StatusCode);
        Task<HttpResponseMessage> Archive() => admin.DeleteAsync($"/api/Patient/{patientId}");
        Task<HttpResponseMessage> Reopen() => admin.PostAsJsonAsync($"/api/Appointment/{id}/correct-status",
            new { status = "Scheduled", reason = "Cancelled by mistake" }, TestData.Json);

        await using var locked = await RowLockHolder.LockPatientExceptKeyAsync(_fixture.ConnectionString, patientId);
        var sendingFirst = archiveFirst ? Archive() : Reopen();
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 1, TimeSpan.FromSeconds(30), "the first request to wait on the patient");
        var sendingSecond = archiveFirst ? Reopen() : Archive();
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30), "the second request to queue behind it");
        await locked.ReleaseAsync();
        using var first = await sendingFirst;
        using var second = await sendingSecond;

        Assert.Equal(archiveFirst ? HttpStatusCode.NoContent : HttpStatusCode.OK, first.StatusCode);
        await ErrorBody.AssertRefusedAsync(second, HttpStatusCode.Conflict, archiveFirst
            ? "The patient is archived."
            : "The patient has future appointments. Cancel them before archiving the patient.");
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json); // rule 20
        Assert.Equal(archiveFirst ? "Cancelled" : "Scheduled", stored.GetProperty("status").GetString());
        Assert.Equal(archiveFirst ? new[] { "Patient.Archived", "Patient.Created" } : new[] { "Patient.Created" },
            await _data.AuditActionsAsync("Patient", patientId));
    }
}
