using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>R-050 over HTTP: <c>open=true</c> lists only the visits nobody closed, within the other filters (F-07.4).</summary>
[Collection(ApiCollection.Name)]
public class OpenAppointmentListTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public OpenAppointmentListTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Theory]
    [InlineData("", "scheduled, confirmed, no-show")]
    [InlineData("&open=false", "scheduled, confirmed, no-show")]
    [InlineData("&open=true", "scheduled, confirmed")]
    [Trait("Risk", "R-050")]
    [Trait("Scenario", "F-07.4")]
    public async Task GetAppointments_Open_KeepsOnlyUnclosedVisitsWithinTheOtherFilters(string open, string expected)
    {
        var (patient, otherPatient) = (await _data.CreatePatientAsync(), await _data.CreatePatientAsync());
        var (doctor, otherDoctor) = (await _data.CreateDoctorAsync(), await _data.CreateDoctorAsync());
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        // Each started visit is one day after the one before. Every decoy is open and misses exactly one filter.
        var tooOld = await _data.StartedAppointmentAsync(patient, doctor);
        var scheduled = await _data.StartedAppointmentAsync(patient, doctor);
        var confirmed = await _data.StartedAppointmentAsync(patient, doctor);
        var noShow = await _data.StartedAppointmentAsync(patient, doctor);
        var names = new Dictionary<int, string>
        {
            [tooOld] = "too old",
            [scheduled] = "scheduled",
            [confirmed] = "confirmed",
            [noShow] = "no-show",
            [await _data.StartedAppointmentAsync(otherPatient, doctor)] = "other patient",
            [await _data.StartedAppointmentAsync(patient, otherDoctor)] = "other doctor",
            [await _data.CreateAppointmentAsync(patient, doctor, daysAhead: 7)] = "future"
        };
        await SetStatusAsync(nurse, confirmed, "Confirmed");
        await SetStatusAsync(nurse, noShow, "NoShow");
        var first = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{scheduled}", TestData.Json);
        var from = Uri.EscapeDataString(first.GetProperty("scheduledAt").GetString()!);
        var to = Uri.EscapeDataString(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        var list = await nurse.GetFromJsonAsync<JsonElement>(
            $"/api/Appointment?patientId={patient}&doctorId={doctor}&from={from}&to={to}{open}", TestData.Json);

        Assert.Equal(expected, string.Join(", ", list.EnumerateArray().Select(a => names[a.GetProperty("id").GetInt32()])));
    }

    private static async Task SetStatusAsync(HttpClient staff, int id, string status)
    {
        var current = await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        using var response = await staff.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(current, status), TestData.Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // setup (rule 18)
    }
}
