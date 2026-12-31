using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Object-level access, docs/testing/SECURITY_TESTING.md §3 and BUSINESS_FLOWS F-10: a patient reaches only
/// the patient record linked to their account; "missing" and "not yours" look the same.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class BolaTests : IAsyncLifetime
{
    private const int MissingId = TestData.MissingId;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    private TestUser _patientA = null!, _patientB = null!;
    private int _patientAId, _patientBId, _doctorId, _appointmentA, _appointmentB, _recordA, _recordB, _stayA, _stayB;

    public BolaTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        (_patientA, _patientAId) = await _data.LinkedPatientAsync();
        (_patientB, _patientBId) = await _data.LinkedPatientAsync();
        var department = await _data.CreateDepartmentAsync();
        var (doctor, doctorId) = await _data.LinkedDoctorAsync(department);
        _doctorId = doctorId;
        _appointmentA = await _data.CreateAppointmentAsync(_patientAId, doctorId, daysAhead: 7);
        _appointmentB = await _data.CreateAppointmentAsync(_patientBId, doctorId, daysAhead: 8);
        _recordA = await _data.CreateSignedRecordAsync(doctor, _patientAId);
        _recordB = await _data.CreateSignedRecordAsync(doctor, _patientBId);
        _stayA = await _data.AdmitAsync(doctor, _patientAId, department, doctorId);
        _stayB = await _data.AdmitAsync(doctor, _patientBId, department, doctorId);
    }

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Theory]
    [InlineData("/api/Patient/{0}")]
    [InlineData("/api/Appointment/{0}")]
    [InlineData("/api/MedicalRecord/{0}")]
    [InlineData("/api/Admission/{0}")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Suite", "Smoke")]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-003")]
    [Trait("Scenario", "F-10.1")]
    public async Task Patient_ReadsOwnItem_Returns200(string pathFormat)
    {
        using var client = _factory.ClientFor(_patientA);

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, pathFormat, OwnId(pathFormat)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // 200 alone would also pass if the API answered with another patient's data: the body must be the item asked for.
        var item = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(OwnId(pathFormat), item.GetProperty("id").GetInt32());
        var owner = pathFormat.Contains("Patient/") ? item.GetProperty("id") : item.GetProperty("patientId");
        Assert.Equal(_patientAId, owner.GetInt32());
    }

    [Theory]
    [InlineData("/api/Patient/{0}")]
    [InlineData("/api/Appointment/{0}")]
    [InlineData("/api/MedicalRecord/{0}")]
    [InlineData("/api/Admission/{0}")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-003")]
    [Trait("Scenario", "F-10.2")]
    public async Task Patient_ReadsOtherPatientsItem_Returns403(string pathFormat)
    {
        using var client = _factory.ClientFor(_patientA);

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, pathFormat, OtherId(pathFormat)));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // nothing of patient B leaks
    }

    [Theory]
    [InlineData("/api/Patient/{0}")]
    [InlineData("/api/Appointment/{0}")]
    [InlineData("/api/MedicalRecord/{0}")]
    [InlineData("/api/Admission/{0}")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Risk", "R-004")]
    [Trait("Scenario", "F-10.2")]
    public async Task Patient_ReadsMissingId_Returns403LikeOtherPatientsId(string pathFormat)
    {
        using var client = _factory.ClientFor(_patientA);

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, pathFormat, MissingId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // like another patient's id: nothing tells them apart
    }

    // Medical records are not here: an unknown record id is an empty 403 for staff too (Q-140 4), CareTeamAccessTests.
    [Theory]
    [InlineData("/api/Appointment/{0}", "Appointment with ID {0} not found")]
    [InlineData("/api/Admission/{0}", "Admission with ID {0} not found")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Risk", "R-004")]
    public async Task Staff_ReadsMissingId_Returns404(string pathFormat, string detailFormat)
    {
        using var client = _factory.ClientFor(TestUser.Nurse());

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, pathFormat, MissingId));

        // The handler's "not found", not a 404 of an unmatched route.
        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.NotFound, string.Format(CultureInfo.InvariantCulture, detailFormat, MissingId));
    }

    [Theory]
    [InlineData("/api/Appointment")]
    [InlineData("/api/MedicalRecord")]
    [InlineData("/api/Admission")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Scenario", "F-10.1")]
    public async Task Patient_ListsItems_SeesOnlyOwn_EvenWhenAskingForAnotherPatient(string path)
    {
        using var client = _factory.ClientFor(_patientA);

        var items = await client.GetFromJsonAsync<JsonElement>($"{path}?patientId={_patientBId}", TestData.Json);

        Assert.NotEmpty(items.EnumerateArray());
        Assert.All(items.EnumerateArray(), i => Assert.Equal(_patientAId, i.GetProperty("patientId").GetInt32()));
    }

    [Theory]
    [InlineData("/api/Appointment")]
    [InlineData("/api/MedicalRecord")]
    [InlineData("/api/Admission")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Scenario", "F-10.3")]
    [Trait("Scenario", "F-01.3")]
    public async Task UnlinkedPatient_ListsItems_GetsEmptyList(string path)
    {
        using var client = _factory.ClientFor(TestUser.Patient());

        var items = await client.GetFromJsonAsync<JsonElement>(path, TestData.Json);

        // Positive control (rule 4): Patient_ListsItems_SeesOnlyOwn_EvenWhenAskingForAnotherPatient lists these endpoints
        // over the same class data as a linked patient and finds items, so the tables are not empty: the empty list here
        // is the unlinked account's.
        Assert.Empty(items.EnumerateArray());
    }

    // A patient account not linked to any patient record owns nothing: asking for a real patient's item by id must be
    // refused exactly like asking for someone else's item, with nothing in the body (F-10.3, SECURITY_TESTING §3).
    [Theory]
    [InlineData("/api/Patient/{0}")]
    [InlineData("/api/Appointment/{0}")]
    [InlineData("/api/MedicalRecord/{0}")]
    [InlineData("/api/Admission/{0}")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-003")]
    [Trait("Scenario", "F-10.3")]
    [Trait("Scenario", "F-01.3")]
    public async Task UnlinkedPatient_ReadsAPatientsItem_Returns403_AndNothingLeaks(string pathFormat)
    {
        using var client = _factory.ClientFor(TestUser.Patient());

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, pathFormat, OwnId(pathFormat)));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    // A made-up id must get the same answer as a real patient's id above, or an unlinked account could learn which ids
    // exist (PatientAccessPolicy.CheckAsync: a missing resource is Forbidden for everyone who is not staff).
    [Theory]
    [InlineData("/api/Patient/{0}")]
    [InlineData("/api/Appointment/{0}")]
    [InlineData("/api/MedicalRecord/{0}")]
    [InlineData("/api/Admission/{0}")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Risk", "R-004")]
    [Trait("Scenario", "F-01.3")]
    public async Task UnlinkedPatient_ReadsMissingId_Returns403LikeAnExistingId(string pathFormat)
    {
        using var client = _factory.ClientFor(TestUser.Patient());

        var response = await client.GetAsync(string.Format(CultureInfo.InvariantCulture, pathFormat, MissingId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    // Break exception: only the count of the patient's bookings changed, because each record now needs a visit of its own (Q-131); the ownership check and its breaks are unchanged.
    [Fact]
    [Trait("Risk", "R-002")]
    [Trait("Scenario", "F-01.3")]
    public async Task UnlinkedPatient_CancelsAnAppointment_Returns403_AndLeavesItUnchanged()
    {
        using var client = _factory.ClientFor(TestUser.Patient());
        using var staff = _factory.ClientFor(TestUser.Nurse());

        var response = await client.PostAsync($"/api/Appointment/{_appointmentA}/cancel", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        var appointment = await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentA}", TestData.Json);
        Assert.Equal("Scheduled", appointment.GetProperty("status").GetString());
        Assert.Equal(new[] { "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", _appointmentA));
        // Rule 5: no "appointment updated" notification was queued; the 2 are patient A's bookings, the appointment and
        // the visit of the record (positive control).
        Assert.Equal(2, await _data.NotificationCountAsync(_patientAId));
    }

    [Fact]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-03.8")]
    public async Task Patient_BooksForAnotherPatient_Returns403_AndCreatesNothing()
    {
        using var client = _factory.ClientFor(_patientA);
        using var staff = _factory.ClientFor(TestUser.Nurse());
        var before = await CountAppointmentsAsync(staff, _patientBId);

        var response = await client.PostAsJsonAsync("/api/Appointment", new
        {
            // A real doctor and a free slot: without the ownership check this booking would succeed.
            patientId = _patientBId, doctorId = _doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(20).AddHours(9),
            durationMinutes = 30
        }, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // an ownership 403 reveals nothing (R-017)
        Assert.Equal(before, await CountAppointmentsAsync(staff, _patientBId));
    }

    // A made-up patient id must be refused like another patient's id above: without the ownership check the service
    // would answer 400 "Patient with ID … not found" here and 201 there, which tells a patient which ids exist (R-004).
    [Fact]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-004")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-03.8")]
    [Trait("Scenario", "F-10.2")]
    public async Task Patient_BooksForMissingPatientId_Returns403LikeAnotherPatient_AndCreatesNothing()
    {
        using var client = _factory.ClientFor(_patientA);
        using var staff = _factory.ClientFor(TestUser.Nurse());
        var before = await CountDoctorAppointmentsAsync(staff);

        var response = await client.PostAsJsonAsync("/api/Appointment", new
        {
            // A real doctor and a free future slot: the only thing wrong is the patient id, which does not exist.
            patientId = MissingId, doctorId = _doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(22).AddHours(9),
            durationMinutes = 30
        }, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // not the service's "Patient with ID … not found"
        Assert.Equal(before, await CountDoctorAppointmentsAsync(staff));
        // Rule 5: no booking notification was queued; the 2 are patient A's bookings, the appointment and the visit of
        // the record (positive control).
        Assert.Equal(2, await _data.NotificationCountAsync(_patientAId));
    }

    [Fact]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-050")]
    [Trait("Scenario", "F-10.1")]
    public async Task Patient_ListsOpenAppointmentsOfAnotherPatient_SeesOnlyOwn()
    {
        var query = $"/api/Appointment?open=true&patientId={_patientBId}";
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        using var client = _factory.ClientFor(_patientA);
        // Positive control (rule 21): staff get patient B's open visit with the same request.
        var asStaff = await nurse.GetFromJsonAsync<JsonElement>(query, TestData.Json);
        Assert.Contains(_appointmentB, asStaff.EnumerateArray().Select(i => i.GetProperty("id").GetInt32()));

        var items = await client.GetFromJsonAsync<JsonElement>(query, TestData.Json);

        Assert.Equal(new[] { _patientAId }, items.EnumerateArray().Select(i => i.GetProperty("patientId").GetInt32()).Distinct().ToArray());
    }

    [Fact]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-017")]
    [Trait("Risk", "R-055")]
    [Trait("Risk", "R-175")]
    [Trait("Scenario", "F-10.1")]
    public async Task Patient_ListsAppointmentsOfInactiveDoctors_GetsTheSameOwnList()
    {
        var (left, leftId) = await _data.LinkedDoctorAsync();
        var visit = await _data.CreateAppointmentAsync(_patientAId, leftId, daysAhead: 9);
        using var admin = _data.Admin;
        using var deactivated = await admin.PutAsJsonAsync($"/api/User/{await _data.ProvisionAsync(left)}/status", new { isActive = false }, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode); // setup (rule 18)
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        using var client = _factory.ClientFor(_patientA);
        // Positive control (rule 21): the filter narrows the same patient's list for staff.
        Assert.Equal(new[] { visit }, await IdsAsync(nurse, $"/api/Appointment?doctorInactive=true&patientId={_patientAId}"));
        var own = await IdsAsync(client, "/api/Appointment");
        Assert.Contains(_appointmentA, own);

        Assert.Equal(own, await IdsAsync(client, "/api/Appointment?doctorInactive=true"));
    }

    private static async Task<int[]> IdsAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<JsonElement>(url, TestData.Json)).EnumerateArray().Select(a => a.GetProperty("id").GetInt32()).ToArray();

    // Break exception: only the count of the patient's bookings changed, because each record now needs a visit of its own (Q-131); the ownership check and its breaks are unchanged.
    [Fact]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-06.4")]
    public async Task Patient_CancelsAnotherPatientsAppointment_Returns403_AndLeavesItUnchanged()
    {
        using var client = _factory.ClientFor(_patientA);
        using var staff = _factory.ClientFor(TestUser.Nurse());

        var response = await client.PostAsync($"/api/Appointment/{_appointmentB}/cancel", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // an ownership 403 reveals nothing (R-017)
        var appointment = await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentB}", TestData.Json);
        Assert.Equal("Scheduled", appointment.GetProperty("status").GetString());
        // Rule 5: nothing audited and no "appointment cancelled" notification queued for patient B; the entry is patient
        // B's booking and the 2 are B's bookings, the appointment and the visit of the record (positive control for both).
        Assert.Equal(new[] { "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", _appointmentB));
        Assert.Equal(2, await _data.NotificationCountAsync(_patientBId));
    }

    // A made-up appointment id must be refused like another patient's appointment above, with nothing in the body:
    // a 404 "not found" here would tell a patient which ids exist (R-004, F-06.4).
    [Fact]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-004")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-06.4")]
    public async Task Patient_CancelsMissingAppointmentId_Returns403LikeAnotherPatients_AndChangesNothing()
    {
        using var client = _factory.ClientFor(_patientA);
        using var staff = _factory.ClientFor(TestUser.Nurse());

        var response = await client.PostAsync($"/api/Appointment/{MissingId}/cancel", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // no "not found" detail: same as another patient's id
        // Rule 5: patient A's own appointment is untouched, nothing audited and no notification queued; the entry is A's
        // booking and the 2 are A's bookings, the appointment and the visit of the record (positive control for both).
        var own = await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_appointmentA}", TestData.Json);
        Assert.Equal("Scheduled", own.GetProperty("status").GetString());
        Assert.Equal(new[] { "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", _appointmentA));
        Assert.Equal(2, await _data.NotificationCountAsync(_patientAId));
    }

    private int OwnId(string pathFormat) => pathFormat.Contains("Patient/") ? _patientAId
        : pathFormat.Contains("Appointment") ? _appointmentA
        : pathFormat.Contains("Admission") ? _stayA : _recordA;

    private int OtherId(string pathFormat) => pathFormat.Contains("Patient/") ? _patientBId
        : pathFormat.Contains("Appointment") ? _appointmentB
        : pathFormat.Contains("Admission") ? _stayB : _recordB;

    private static async Task<int> CountAppointmentsAsync(HttpClient staff, int patientId) =>
        (await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment?patientId={patientId}", TestData.Json))
        .GetArrayLength();

    private async Task<int> CountDoctorAppointmentsAsync(HttpClient staff) =>
        (await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment?doctorId={_doctorId}", TestData.Json))
        .GetArrayLength();
}
