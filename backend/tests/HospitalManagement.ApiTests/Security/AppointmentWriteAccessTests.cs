using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Appointment changes a role may not make, tried on a real appointment the caller owns or can see, with a body that
/// staff (or an administrator) could send successfully: refused with an empty 403, and nothing stored, audited or sent.
/// The role matrix checks the same refusals with a missing id and an empty body (AuthorizationMatrixTests).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class AppointmentWriteAccessTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private TestUser _patient = null!;
    private int _patientId, _appointmentId;

    public AppointmentWriteAccessTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        (_patient, _patientId) = await _data.LinkedPatientAsync();
        var doctorId = await _data.CreateDoctorAsync();
        _appointmentId = await _data.CreateAppointmentAsync(_patientId, doctorId, daysAhead: 7);
    }

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-04.2")]
    public async Task PutAppointment_PatientConfirmsOwnAppointment_Returns403_AndChangesNothing()
    {
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var before = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json);
        Assert.Equal("Scheduled", before.GetProperty("status").GetString()); // precondition (rule 18)
        var body = TestData.UpdateBody(before, "Confirmed");
        using var patient = _factory.ClientFor(_patient);

        var response = await patient.PutAsJsonAsync($"/api/Appointment/{_appointmentId}", body, TestData.Json);

        await AssertRefusedAsync(response, nurse, before.GetRawText(), ["Appointment.Created"], notifications: 1);
        // Positive control (rule 4): the same body from staff does change the appointment.
        Assert.Equal(HttpStatusCode.OK,
            (await nurse.PutAsJsonAsync($"/api/Appointment/{_appointmentId}", body, TestData.Json)).StatusCode);
        Assert.Equal("Confirmed", (await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json))
            .GetProperty("status").GetString());
    }

    [Fact]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-05.6")]
    public async Task PutAppointment_PatientMovesOwnAppointment_Returns403_AndChangesNothing()
    {
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var before = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json);
        var movedTo = before.GetProperty("scheduledAt").GetDateTime().AddDays(2);
        var body = TestData.UpdateBody(before, "Scheduled", movedTo);
        using var patient = _factory.ClientFor(_patient);

        var response = await patient.PutAsJsonAsync($"/api/Appointment/{_appointmentId}", body, TestData.Json);

        await AssertRefusedAsync(response, nurse, before.GetRawText(), ["Appointment.Created"], notifications: 1);
        // Positive control (rule 4): the same move from staff is applied.
        Assert.Equal(HttpStatusCode.OK,
            (await nurse.PutAsJsonAsync($"/api/Appointment/{_appointmentId}", body, TestData.Json)).StatusCode);
        var stored = (await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json))
            .GetProperty("scheduledAt").GetDateTime();
        Assert.Equal(movedTo, stored);
        Assert.Equal(DateTimeKind.Utc, stored.Kind); // rule 17: DateTime equality ignores Kind
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-04.2")]
    public async Task PutAppointment_PatientWithStaleVersion_Returns403Empty_NotTheStaleReason()
    {
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var before = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json);
        Assert.Equal(1, before.GetProperty("version").GetInt32()); // precondition (rule 18)
        var body = JsonSerializer.SerializeToNode(TestData.UpdateBody(before, "Confirmed"), TestData.Json)!.AsObject();
        body["version"] = 0;
        using var patient = _factory.ClientFor(_patient);

        var response = await patient.PutAsJsonAsync($"/api/Appointment/{_appointmentId}", body, TestData.Json);

        // The patient refusal comes first: a patient never learns about versions.
        await AssertRefusedAsync(response, nurse, before.GetRawText(), ["Appointment.Created"], notifications: 1);
        // Positive control (rule 4): the same body from staff reaches the version check.
        await ErrorBody.AssertRefusedAsync(await nurse.PutAsJsonAsync($"/api/Appointment/{_appointmentId}", body, TestData.Json),
            HttpStatusCode.Conflict, "Someone else changed this appointment in the meantime. Reload it and try again.");
    }

    [Theory]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [InlineData("Patient")]
    [Trait("Risk", "R-005")]
    [Trait("Scenario", "F-11.5")]
    public async Task CorrectStatus_AsNonAdmin_Returns403_AndChangesNothing(string role)
    {
        using var admin = _data.Admin;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/Appointment/{_appointmentId}/cancel", null)).StatusCode);
        var before = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json);
        var body = new { status = "Scheduled", reason = "Cancelled the wrong patient" };
        using var client = _factory.ClientFor(CallerFor(role));

        var response = await client.PostAsJsonAsync($"/api/Appointment/{_appointmentId}/correct-status", body, TestData.Json);

        await AssertRefusedAsync(response, admin, before.GetRawText(), ["Appointment.Updated", "Appointment.Created"], notifications: 2);
        // Positive control (rule 4): the same correction from an administrator is applied.
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PostAsJsonAsync($"/api/Appointment/{_appointmentId}/correct-status", body, TestData.Json)).StatusCode);
        Assert.Equal("Scheduled", (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json))
            .GetProperty("status").GetString());
    }

    /// <summary>403 with an empty body, the appointment as before, its audit trail and the patient's notifications unchanged.</summary>
    private async Task AssertRefusedAsync(HttpResponseMessage response, HttpClient reader, string before,
        string[] auditActions, int notifications)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // a role refusal reveals nothing (HospitalControllerBase)
        Assert.Equal(before,
            (await reader.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentId}", TestData.Json)).GetRawText());
        Assert.Equal(auditActions, await _data.AuditActionsAsync("Appointment", _appointmentId));
        Assert.Equal(notifications, await _data.NotificationCountAsync(_patientId));
    }

    private TestUser CallerFor(string role) => role == "Patient" ? _patient : TestUser.Create("staff", role);
}
