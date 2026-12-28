using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>
/// R-089 over HTTP and on PostgreSQL: a patient booking for themselves gets only the 30-minute visit and at most
/// 3 upcoming visits (Scheduled or Confirmed, start still ahead); staff are not limited (BUSINESS_FLOWS F-03.13, F-03.14).
/// </summary>
[Collection(ApiCollection.Name)]
public class PatientBookingContractTests : IAsyncLifetime
{
    private const string DurationRule = "A patient can book only 30-minute appointments";
    private const string LimitRule = "You already have 3 upcoming appointments. Cancel one before booking another.";

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public PatientBookingContractTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Theory]
    [InlineData(29)]
    [InlineData(31)]
    [InlineData(5)]
    [InlineData(480)]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.13")]
    public async Task PostAppointment_PatientOtherThan30Minutes_Returns400WithTheRule_AndBooksNothing(int minutes)
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        using var client = _factory.ClientFor(patient);

        using var response = await client.PostAsJsonAsync("/api/Appointment",
            Booking(patientId, await _data.CreateDoctorAsync(), daysAhead: 10, minutes), TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.BadRequest, DurationRule);
        Assert.Equal(0, await CountAsync(patientId));
        Assert.Equal(0, await _data.NotificationCountAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.13")]
    public async Task PostAppointment_PatientWithoutDuration_Returns201_For30Minutes()
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        using var client = _factory.ClientFor(patient);

        using var response = await client.PostAsJsonAsync("/api/Appointment",
            new { patientId, doctorId = await _data.CreateDoctorAsync(), scheduledAt = Slot(10) }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        using var admin = _data.Admin;
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal(30, stored.GetProperty("durationMinutes").GetInt32());
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task PostAppointment_PatientWithTwoUpcoming_Returns201_AndStoresIt()
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        var doctorId = await _data.CreateDoctorAsync();
        await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 7);
        await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 8);
        using var client = _factory.ClientFor(patient);

        using var response = await client.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, daysAhead: 9), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        Assert.Equal(3, await CountAsync(patientId));
        Assert.Equal(new[] { "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", id));
        Assert.Equal(3, await _data.NotificationCountAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task PostAppointment_PatientWithThreeUpcoming_Returns409WithTheLimit_AndBooksNothing()
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        var doctorId = await _data.CreateDoctorAsync();
        for (var day = 7; day <= 9; day++) await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: day);
        using var client = _factory.ClientFor(patient);

        using var response = await client.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, daysAhead: 10), TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, LimitRule);
        Assert.Equal(3, await CountAsync(patientId));
        Assert.Equal(3, await _data.NotificationCountAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task PostAppointment_PatientWithTwoUpcomingOneCancelledOneStarted_Returns201()
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        var doctorId = await _data.CreateDoctorAsync();
        await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 7);
        await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 8);
        var cancelled = await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 9);
        using var admin = _data.Admin;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/Appointment/{cancelled}/cancel", null)).StatusCode);
        await _data.StartedAppointmentAsync(patientId, doctorId);
        using var client = _factory.ClientFor(patient);

        using var response = await client.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, daysAhead: 10), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(5, await CountAsync(patientId));
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task PostAppointment_StaffForAPatientWithThreeUpcoming_Returns201For45Minutes(string role)
    {
        var patientId = await _data.CreatePatientAsync();
        var doctorId = await _data.CreateDoctorAsync();
        for (var day = 7; day <= 9; day++) await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: day);
        using var staff = _factory.ClientFor(TestUser.Create(role.ToLowerInvariant(), role));

        using var response = await staff.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, daysAhead: 10, minutes: 45), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(45, (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("durationMinutes").GetInt32());
        Assert.Equal(4, await CountAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Risk", "R-002")]
    [Trait("Scenario", "F-03.8")]
    public async Task PostAppointment_PatientForAnotherPatientWithWrongDuration_Returns403Empty_AndBooksNothing()
    {
        var (patientA, _) = await _data.LinkedPatientAsync();
        var patientB = await _data.CreatePatientAsync();
        var body = Booking(patientB, await _data.CreateDoctorAsync(), daysAhead: 10, minutes: 45);
        using var client = _factory.ClientFor(patientA);

        using var response = await client.PostAsJsonAsync("/api/Appointment", body, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // ownership first, not the duration rule's 400 (Q-073)
        Assert.Equal(0, await CountAsync(patientB));
        using var admin = _data.Admin; // positive control (rule 21 c): the same body from staff is booked
        using var staff = await admin.PostAsJsonAsync("/api/Appointment", body, TestData.Json);
        Assert.Equal((HttpStatusCode.Created, 1), (staff.StatusCode, await CountAsync(patientB)));
    }

    private static string Slot(int daysAhead) =>
        DateTime.UtcNow.Date.AddDays(daysAhead).AddHours(9).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static object Booking(int patientId, int doctorId, int daysAhead, int minutes = 30) =>
        new { patientId, doctorId, scheduledAt = Slot(daysAhead), durationMinutes = minutes, reason = "Synthetic check-up" };

    private async Task<int> CountAsync(int patientId)
    {
        using var admin = _data.Admin;
        return (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?patientId={patientId}", TestData.Json)).GetArrayLength();
    }
}
