using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>
/// A final appointment cannot be moved: only its notes can change (AppointmentService.UpdateAsync). The rule itself is
/// proven for every final status in the unit test Update_MoveFinalAppointment_IsConflict_AndNothingChanges; this class
/// pins the HTTP answer and the stored row for a cancelled appointment, which needs no started visit. "Move and reopen"
/// is the request that only the final-status check refuses; the exact detail shows which check refused it.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Contracts")]
public class FinalAppointmentMoveTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public FinalAppointmentMoveTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(fixture.Factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Theory]
    [InlineData("Cancelled")]
    [InlineData("Scheduled")]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-05.5")]
    public async Task PutAppointment_MoveCancelledAppointment_Returns409_AndChangesNothing(string statusSent)
    {
        var patientId = await _data.CreatePatientAsync();
        var appointmentId = await _data.CreateAppointmentAsync(patientId, await _data.CreateDoctorAsync(), daysAhead: 7);
        using var admin = _data.Admin;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/Appointment/{appointmentId}/cancel", null)).StatusCode);
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var before = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json);
        Assert.Equal("Cancelled", before.GetProperty("status").GetString()); // precondition (rule 18)
        var moveTo = before.GetProperty("scheduledAt").GetDateTime().AddDays(2);

        var response = await nurse.PutAsJsonAsync($"/api/Appointment/{appointmentId}",
            TestData.UpdateBody(before, statusSent, moveTo), TestData.Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("A Cancelled appointment cannot be changed; only its notes can be updated",
            (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("detail").GetString());
        Assert.Equal(before.GetRawText(),
            (await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json)).GetRawText());
        Assert.Equal(new[] { "Appointment.Updated", "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", appointmentId));
        Assert.Equal(2, await _data.NotificationCountAsync(patientId));
    }
}
