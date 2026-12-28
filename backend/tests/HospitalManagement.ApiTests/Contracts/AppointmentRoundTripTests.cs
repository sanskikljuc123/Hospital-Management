using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>
/// R-087: the web Appointments page edits a status or notes by sending back the <c>scheduledAt</c> string the API
/// returned (RISK_REGISTER Q-102). The API treats any difference in the time as a move, which stores Scheduled whatever
/// status was asked for (AppointmentService.UpdateAsync). This class proves the API's own string, microseconds
/// included, is not a move after JSON and PostgreSQL; one microsecond more is, so the first row could fail.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Contracts")]
public class AppointmentRoundTripTests : IAsyncLifetime
{
    private readonly TestData _data;

    public AppointmentRoundTripTests(ApiFixture fixture) => _data = new TestData(fixture.Factory);

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Theory]
    [InlineData(".123456Z", "Confirmed")]
    [InlineData(".123457Z", "Scheduled")]
    [Trait("Risk", "R-087")]
    [Trait("Scenario", "F-04.4")]
    public async Task PutAppointment_StatusOnlyWithScheduledAtAsReturned_KeepsConfirmedUnlessTheTimeDiffers(
        string sentFraction, string expectedStatus)
    {
        var patientId = await _data.CreatePatientAsync();
        var doctorId = await _data.CreateDoctorAsync();
        using var admin = _data.Admin;
        var day = DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var booked = await admin.PostAsJsonAsync("/api/Appointment", new
        {
            patientId, doctorId, scheduledAt = $"{day}T09:00:30.123456Z", durationMinutes = 30, reason = "Synthetic check-up"
        }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var id = (await booked.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var loaded = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        // Precondition (rule 18): the API returns the stored microseconds as text, the string the page sends back.
        Assert.Equal($"{day}T09:00:30.123456Z", loaded.GetProperty("scheduledAt").GetString());
        Assert.Equal("Scheduled", loaded.GetProperty("status").GetString());

        var response = await admin.PutAsJsonAsync($"/api/Appointment/{id}", new
        {
            version = loaded.GetProperty("version").GetInt32(),
            doctorId,
            serviceId = default(int?),
            scheduledAt = $"{day}T09:00:30{sentFraction}",
            durationMinutes = 30,
            status = "Confirmed",
            reason = loaded.GetProperty("reason").GetString(),
            notes = loaded.GetProperty("notes").GetString(),
        }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal(expectedStatus, stored.GetProperty("status").GetString());
        Assert.Equal($"{day}T09:00:30{sentFraction}", stored.GetProperty("scheduledAt").GetString());
    }
}
