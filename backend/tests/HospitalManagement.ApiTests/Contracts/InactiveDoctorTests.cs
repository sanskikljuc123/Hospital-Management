using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>
/// R-055 over HTTP: deactivating a doctor tells the administrator how many future appointments remain, changes none of
/// them, and <c>doctorInactive=true</c> lists them for staff within the other filters (F-12.2).
/// </summary>
[Collection(ApiCollection.Name)]
public class InactiveDoctorTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public InactiveDoctorTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private static string Now => Uri.EscapeDataString(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));

    private static async Task SetStatusAsync(HttpClient staff, int id, string status)
    {
        var current = await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        using var response = await staff.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(current, status), TestData.Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // setup (rule 18)
    }

    private async Task DeactivateAsync(TestUser user)
    {
        using var admin = _data.Admin;
        using var response = await admin.PutAsJsonAsync($"/api/User/{await _data.ProvisionAsync(user)}/status", new { isActive = false }, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // setup (rule 18)
    }

    [Fact]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task PutUserStatus_DoctorWithFutureAppointments_Returns200WithTheNumber_AndChangesNoAppointment()
    {
        var (doctor, doctorId) = await _data.LinkedDoctorAsync();
        var userId = await _data.ProvisionAsync(doctor);
        var patientId = await _data.CreatePatientAsync();
        var scheduled = await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 7);
        var confirmed = await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 8);
        var cancelled = await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 9);
        await _data.StartedAppointmentAsync(patientId, doctorId);
        using var admin = _data.Admin;
        await SetStatusAsync(admin, confirmed, "Confirmed");
        await SetStatusAsync(admin, cancelled, "Cancelled");
        var all = $"/api/Appointment?doctorId={doctorId}";
        var toReassign = $"{all}&open=true&doctorInactive=true&from={Now}";
        var before = await admin.GetStringAsync(all);
        var notifications = await _data.NotificationCountAsync(patientId);
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>(toReassign, TestData.Json)).GetArrayLength());

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/status", new { isActive = false }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal((false, 2), (answer.GetProperty("isActive").GetBoolean(), answer.GetProperty("futureAppointments").GetInt32()));
        var listed = await admin.GetFromJsonAsync<JsonElement>(toReassign, TestData.Json);
        Assert.Equal(new[] { scheduled, confirmed }, listed.EnumerateArray().Select(a => a.GetProperty("id").GetInt32()).ToArray());
        // Nothing is moved, cancelled or announced by itself: all four are the same, byte for byte.
        Assert.Equal(before, await admin.GetStringAsync(all));
        Assert.Equal(notifications, await _data.NotificationCountAsync(patientId));
    }

    [Theory]
    [InlineData("", "started, A, cancelled, B, active")]
    [InlineData("&doctorInactive=false", "started, A, cancelled, B, active")]
    [InlineData("&doctorInactive=true", "started, A, cancelled, B")]
    [InlineData("&doctorInactive=true&open=true&from={now}", "A, B")]
    [InlineData("&doctorInactive=true&doctorId={a}", "started, A, cancelled")]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task GetAppointments_DoctorInactive_CombinesWithTheOtherFilters(string filter, string expected)
    {
        var (patient, otherPatient) = (await _data.CreatePatientAsync(), await _data.CreatePatientAsync());
        var (a, doctorA) = await _data.LinkedDoctorAsync();
        var (b, doctorB) = await _data.LinkedDoctorAsync();
        var (_, active) = await _data.LinkedDoctorAsync();
        var cancelled = await _data.CreateAppointmentAsync(patient, doctorA, daysAhead: 8);
        var names = new Dictionary<int, string>
        {
            [await _data.StartedAppointmentAsync(patient, doctorA)] = "started",
            [await _data.CreateAppointmentAsync(patient, doctorA, daysAhead: 7)] = "A",
            [cancelled] = "cancelled",
            [await _data.CreateAppointmentAsync(patient, doctorB, daysAhead: 9)] = "B",
            [await _data.CreateAppointmentAsync(patient, active, daysAhead: 10)] = "active",
            [await _data.CreateAppointmentAsync(otherPatient, doctorA, daysAhead: 11)] = "other patient"
        };
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        await SetStatusAsync(nurse, cancelled, "Cancelled");
        await DeactivateAsync(a);
        await DeactivateAsync(b);

        var list = await nurse.GetFromJsonAsync<JsonElement>(
            $"/api/Appointment?patientId={patient}{filter.Replace("{now}", Now).Replace("{a}", doctorA.ToString(CultureInfo.InvariantCulture))}", TestData.Json);

        Assert.Equal(expected, string.Join(", ", list.EnumerateArray().Select(x => names[x.GetProperty("id").GetInt32()])));
    }
}
