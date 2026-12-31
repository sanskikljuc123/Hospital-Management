using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Services.Integrations;

namespace HospitalManagement.ApiTests.Catalog;

/// <summary>
/// Doctors, patients and services after moving them to the common service pattern (architecture review C-2):
/// DTOs only, no over-posting, references validated, deletes that never lose data, audit without personal data.
/// </summary>
[Collection(ApiCollection.Name)]
public class CatalogTests : IAsyncLifetime
{
    // The fields each list may carry, from contracts/openapi.json. An allowlist, not a list of forbidden names: a new
    // field that leaks an account link or navigation data under any name fails here (assertion rule 4).
    private static readonly Dictionary<string, string[]> DocumentedFields = new()
    {
        // As a nurse reads it: the directory entry, without birthday and address (Q-148, Q-151).
        ["/api/Doctor"] = ["id", "firstName", "lastName", "departmentId", "serviceIds", "acceptsAppointments"],
        ["/api/Patient"] = ["id", "firstName", "lastName", "dateOfBirth", "phone", "email", "serviceId", "serviceName", "archivedAt"],
        ["/api/Service"] = ["id", "name", "description", "departmentId"],
    };

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public CatalogTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Theory]
    [InlineData("/api/Doctor")]
    [InlineData("/api/Patient")]
    [InlineData("/api/Service")]
    [Trait("Category", "Security")]
    [Trait("Risk", "R-054")]
    [Trait("Risk", "R-068")]
    [Trait("Scenario", "F-10.4")]
    public async Task Lists_DoNotExposeAccountLinksOrNavigationData(string path)
    {
        await _data.LinkedDoctorAsync();
        await _data.LinkedPatientAsync();
        using var client = _factory.ClientFor(TestUser.Nurse());

        var items = await client.GetFromJsonAsync<JsonElement>(path, TestData.Json);

        Assert.NotEmpty(items.EnumerateArray());
        Assert.All(items.EnumerateArray(), item =>
            Assert.Empty(item.EnumerateObject().Select(p => p.Name).Except(DocumentedFields[path])));
    }

    [Fact]
    [Trait("Category", "Security")]
    [Trait("Risk", "R-054")]
    [Trait("Scenario", "F-10.4")]
    public async Task Patient_ReadsOwnRecord_GetsNoAccountLink()
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        using var client = _factory.ClientFor(patient);

        var item = await client.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json);

        Assert.Equal(patientId, item.GetProperty("id").GetInt32());
        Assert.Empty(item.EnumerateObject().Select(p => p.Name).Except(DocumentedFields["/api/Patient"]));
    }

    [Fact]
    [Trait("Category", "Security")]
    [Trait("Risk", "R-016")]
    public async Task CreateService_WithExtraFields_SetsOnlyDocumentedFields()
    {
        using var admin = _data.Admin;
        using var staff = _factory.ClientFor(TestUser.Nurse());
        // The injected rows point at records that exist, so only the API's binding can keep them out.
        var existingServiceId = await _data.ServiceIdAsync();
        var doctorId = await _data.CreateDoctorAsync();
        var injected = "Injected Patient " + Guid.NewGuid().ToString("N")[..6];
        var name = "Over-posting test " + Guid.NewGuid().ToString("N")[..6];

        var response = await admin.PostAsJsonAsync("/api/Service", new
        {
            id = 424242,
            name,
            patients = new[] { new { firstName = "Injected", lastName = injected, serviceId = existingServiceId } },
            doctorServices = new[] { new { doctorId, serviceId = existingServiceId } }
        }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var service = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        var id = service.GetProperty("id").GetInt32();
        Assert.NotEqual(424242, id);
        Assert.Equal(name, (await admin.GetFromJsonAsync<JsonElement>($"/api/Service/{id}", TestData.Json))
            .GetProperty("name").GetString());
        var patients = (await staff.GetFromJsonAsync<JsonElement>("/api/Patient", TestData.Json)).EnumerateArray().ToList();
        Assert.NotEmpty(patients);
        Assert.DoesNotContain(patients, p => p.GetProperty("lastName").GetString() == injected);
        var doctor = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);
        Assert.Empty(doctor.GetProperty("serviceIds").EnumerateArray());
    }

    [Fact]
    [Trait("Risk", "R-057")]
    public async Task DeleteService_StillUsedByAPatient_Returns409_AndKeepsThePatient()
    {
        var serviceId = await _data.ServiceIdAsync();
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;

        var response = await admin.DeleteAsync($"/api/Service/{serviceId}");

        // The service's own check, not the foreign key behind it, which answers 409 with another detail (R-057).
        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "The service is still used by patients or doctors");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/Patient/{patientId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/Service/{serviceId}")).StatusCode);
    }

    [Fact]
    [Trait("Risk", "R-057")]
    public async Task DeleteService_Unused_Returns204()
    {
        using var admin = _data.Admin;
        var created = await admin.PostAsJsonAsync("/api/Service", new { name = "Unused " + Guid.NewGuid().ToString("N")[..6] }, TestData.Json);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/Service/{id}")).StatusCode);
        await ErrorBody.AssertRefusedAsync(await admin.GetAsync($"/api/Service/{id}"), HttpStatusCode.NotFound, $"Service with ID {id} not found");
    }

    [Fact]
    [Trait("Risk", "R-019")]
    [Trait("Scenario", "F-12.3")]
    public async Task DeleteDoctor_WithAppointments_Returns409()
    {
        var (_, doctorId) = await _data.LinkedDoctorAsync();
        var patientId = await _data.CreatePatientAsync();
        await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 12);
        using var admin = _data.Admin;

        var response = await admin.DeleteAsync($"/api/Doctor/{doctorId}");

        // Refused by the database's foreign key and answered by DbUpdateExceptionHandler (R-019).
        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "The record is referenced by other data or violates a uniqueness rule.");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/Doctor/{doctorId}")).StatusCode);
    }

    // Which of the four blocks on its own is CatalogRulesTests (unit); here the answer over HTTP and what PostgreSQL stores.
    [Fact]
    [Trait("Risk", "R-096")]
    [Trait("Scenario", "F-15.7")]
    public async Task DeleteDepartment_StillUsed_Returns409_AfterEveryoneLeft_Returns204_AndTheMovedKeepTheirNewDepartment()
    {
        var departmentId = await _data.CreateDepartmentAsync();
        var otherDepartmentId = await _data.CreateDepartmentAsync();
        var doctorId = await _data.CreateDoctorAsync(departmentId);
        var nurseId = await _data.CreateNurseAsync(departmentId);
        var assignedNurseId = await _data.CreateNurseAsync(otherDepartmentId);
        using var admin = _data.Admin;
        var serviceName = "Test service " + Guid.NewGuid().ToString("N")[..6];
        using var created = await admin.PostAsJsonAsync("/api/Service", new { name = serviceName, departmentId }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var serviceId = (await created.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        using var assigned = await admin.PostAsJsonAsync($"/api/Nurse/{assignedNurseId}/assignment",
            new { departmentId, endsAt = DateTime.UtcNow.AddHours(2) }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);
        async Task<string> Field(string path, string name) =>
            (await admin.GetFromJsonAsync<JsonElement>(path, TestData.Json)).GetProperty(name).GetRawText();
        async Task<string[]> Departments() =>
        [
            await Field($"/api/Doctor/{doctorId}", "departmentId"), await Field($"/api/Nurse/{nurseId}", "departmentId"),
            await Field($"/api/Service/{serviceId}", "departmentId"), await Field($"/api/Nurse/{assignedNurseId}", "assignedDepartmentId")
        ];
        var id = departmentId.ToString(CultureInfo.InvariantCulture);
        var other = otherDepartmentId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(new[] { id, id, id, id }, await Departments()); // rule 18

        using var refused = await admin.DeleteAsync($"/api/Department/{departmentId}");

        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Conflict,
            "The department still has doctors, nurses or services. Move them to another department, and end temporary assignments to it, before deleting it.");
        Assert.Equal(new[] { id, id, id, id }, await Departments());
        Assert.Equal(new[] { "Department.Created" }, await _data.AuditActionsAsync("Department", departmentId));

        await _data.MoveDoctorAsync(doctorId, otherDepartmentId);
        await _data.MoveNurseAsync(nurseId, null);
        using var moved = await admin.PutAsJsonAsync($"/api/Service/{serviceId}", new { name = serviceName, departmentId = otherDepartmentId }, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        using var ended = await admin.DeleteAsync($"/api/Nurse/{assignedNurseId}/assignment");
        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        Assert.Equal(new int?[] { departmentId }, await AssignmentDepartmentsAsync(assignedNurseId)); // ended, but still names it

        using var deleted = await admin.DeleteAsync($"/api/Department/{departmentId}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await ErrorBody.AssertRefusedAsync(await admin.GetAsync($"/api/Department/{departmentId}"), HttpStatusCode.NotFound,
            $"Department with ID {departmentId} not found");
        Assert.Equal(new[] { other, "null", other, "null" }, await Departments());
        Assert.Equal(new int?[] { null }, await AssignmentDepartmentsAsync(assignedNurseId)); // the row stays as history
        Assert.Equal(new[] { "Department.Deleted", "Department.Created" }, await _data.AuditActionsAsync("Department", departmentId));
    }

    /// <summary>The department of each of the nurse's assignments, ended ones included, which the API does not show.</summary>
    private async Task<int?[]> AssignmentDepartmentsAsync(int nurseId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.NurseAssignments.AsNoTracking().Where(a => a.NurseId == nurseId).OrderBy(a => a.Id)
            .Select(a => a.DepartmentId).ToArrayAsync();
    }

    // F-02.5 (R-044, RISK_REGISTER Q-094): deleting a patient archives them. A future appointment refuses it with this
    // decided text (rule 2); appointments and records stay.
    private const string FutureAppointmentsDetail =
        "The patient has future appointments. Cancel them before archiving the patient.";

    [Fact]
    [Trait("Risk", "R-019")]
    [Trait("Risk", "R-044")]
    [Trait("Scenario", "F-02.5")]
    public async Task DeletePatient_WithFutureAppointment_Returns409_AndChangesNothing()
    {
        var (_, doctorId) = await _data.LinkedDoctorAsync();
        var patientId = await _data.CreatePatientAsync();
        var appointmentId = await _data.CreateAppointmentAsync(patientId, doctorId, daysAhead: 12);
        using var admin = _data.Admin;
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var patientBefore = await nurse.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json);
        var appointmentBefore = Assert.Single((await nurse.GetFromJsonAsync<JsonElement>(
            $"/api/Appointment?patientId={patientId}", TestData.Json)).EnumerateArray());
        Assert.Equal(appointmentId, appointmentBefore.GetProperty("id").GetInt32()); // rule 18: the patient has it
        // Rule 5 positive control (rule 4): the booking left exactly one notification for this patient, about this
        // appointment, so the comparison after the refusal compares something.
        var notificationsBefore = await PatientNotificationsAsync(patientId);
        var booked = Assert.Single(notificationsBefore);
        using var payload = JsonDocument.Parse(booked.Payload);
        Assert.Equal(appointmentId, payload.RootElement.GetProperty("AppointmentId").GetInt32());

        var response = await admin.DeleteAsync($"/api/Patient/{patientId}");

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, []);
        Assert.Equal(FutureAppointmentsDetail, problem.GetProperty("detail").GetString());
        await AssertPatientKeptAsync(admin, nurse, patientId, patientBefore);
        Assert.Equal(JsonValueKind.Null, patientBefore.GetProperty("archivedAt").ValueKind); // rule 8: still active
        // Rule 5: the refused archive left the patient's notifications as they were, every column that can change.
        Assert.Equal(notificationsBefore, await PatientNotificationsAsync(patientId));
        // Rule 5: the appointment is still the patient's only one, unchanged.
        var appointmentAfter = Assert.Single((await nurse.GetFromJsonAsync<JsonElement>(
            $"/api/Appointment?patientId={patientId}", TestData.Json)).EnumerateArray());
        Assert.True(JsonElement.DeepEquals(appointmentBefore, appointmentAfter),
            $"Appointment {appointmentId} changed: before {appointmentBefore.GetRawText()}, after {appointmentAfter.GetRawText()}");
    }

    // Q-094 4 reversed the old expectation (409 for any record): a record no longer blocks, it stays with the archived
    // patient. Rule 5 still holds for the record: it is unchanged.
    [Fact]
    [Trait("Risk", "R-019")]
    [Trait("Risk", "R-044")]
    [Trait("Risk", "R-085")]
    [Trait("Scenario", "F-02.5")]
    public async Task DeletePatient_WithMedicalRecord_ArchivesThePatient_AndKeepsTheRecord()
    {
        var (doctor, _) = await _data.LinkedDoctorAsync();
        var patientId = await _data.CreatePatientAsync();
        var diagnosis = "Synthetic diagnosis " + Guid.NewGuid().ToString("N")[..8];
        var recordId = await _data.CreateRecordAsync(doctor, patientId, diagnosis);
        using var admin = _data.Admin;
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        // The record is read by its author, who is in the patient's care team (Q-140); the patient registry by a nurse.
        using var author = _factory.ClientFor(doctor);
        var patientBefore = await nurse.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json);
        var recordBefore = await author.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}", TestData.Json);
        Assert.Equal(patientId, recordBefore.GetProperty("patientId").GetInt32()); // rule 18: the record is this patient's
        Assert.Contains(await IdsAsync(nurse, "/api/Patient"), id => id == patientId); // rule 4: the list finds the patient
        var before = DateTime.UtcNow;

        var response = await admin.DeleteAsync($"/api/Patient/{patientId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        // The patient is still read by staff, with every field as before and the time of the archive.
        var after = await nurse.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json);
        var archivedAt = after.GetProperty("archivedAt").GetDateTime();
        Assert.Equal(DateTimeKind.Utc, archivedAt.Kind);
        Assert.InRange(archivedAt, before.AddSeconds(-5), DateTime.UtcNow.AddSeconds(5)); // clocks of test and API host
        Assert.Equal(Without(patientBefore, "archivedAt"), Without(after, "archivedAt"));
        // Left out of the staff list, listed for an Admin with ?archived=true (Q-095 C).
        Assert.DoesNotContain(await IdsAsync(nurse, "/api/Patient"), id => id == patientId);
        Assert.Contains(await IdsAsync(admin, "/api/Patient?archived=true"), id => id == patientId);
        // The record is still there, unchanged, with the diagnosis the doctor wrote.
        var recordAfter = await author.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}", TestData.Json);
        Assert.Equal(diagnosis, recordAfter.GetProperty("diagnosis").GetString());
        Assert.True(JsonElement.DeepEquals(recordBefore, recordAfter),
            $"Medical record {recordId} changed: before {recordBefore.GetRawText()}, after {recordAfter.GetRawText()}");
        var audit = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?entityType=Patient&entityId={patientId}", TestData.Json);
        Assert.Equal(["Patient.Archived", "Patient.Created"],
            audit.EnumerateArray().Select(e => e.GetProperty("action").GetString()).Order(StringComparer.Ordinal));
    }

    private static async Task<List<int>> IdsAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<JsonElement>(url, TestData.Json)).EnumerateArray().Select(p => p.GetProperty("id").GetInt32()).ToList();

    /// <summary>The object's properties without one of them, as raw JSON per name, for an exact comparison of the rest.</summary>
    private static Dictionary<string, string> Without(JsonElement element, string name) =>
        element.EnumerateObject().Where(p => p.Name != name).ToDictionary(p => p.Name, p => p.Value.GetRawText());

    /// <summary>
    /// The patient's appointment notifications in the outbox, oldest first, with every column that can change. Read in
    /// PostgreSQL on the type and the jsonb PatientId, as TestData.RemoveOwnNotificationsAsync does, so no other test's row
    /// is read. The dispatcher does not run in the test host, so nothing else changes them during the test.
    /// </summary>
    private async Task<List<OutboxRow>> PatientNotificationsAsync(int patientId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var id = patientId.ToString(CultureInfo.InvariantCulture);
        return await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM "OutboxMessages"
                WHERE "Type" = {NotificationService.MessageType} AND "Payload" ->> 'PatientId' = {id}
                """)
            .AsNoTracking()
            .OrderBy(m => m.Id)
            .Select(m => new OutboxRow(m.Id, m.Payload, m.Attempts, m.NextAttemptAt, m.ProcessedAt, m.FailedAt, m.LastError))
            .ToListAsync();
    }

    private sealed record OutboxRow(
        long Id, string Payload, int Attempts, DateTime NextAttemptAt, DateTime? ProcessedAt, DateTime? FailedAt, string? LastError);

    /// <summary>Rule 5: the patient is still readable and unchanged, and the only audit entry is its creation.</summary>
    private static async Task AssertPatientKeptAsync(HttpClient admin, HttpClient nurse, int patientId, JsonElement before)
    {
        var read = await nurse.GetAsync($"/api/Patient/{patientId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var after = await read.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.True(JsonElement.DeepEquals(before, after),
            $"Patient {patientId} changed: before {before.GetRawText()}, after {after.GetRawText()}");
        // An allowlist (rule 4): "Patient.Created" shows the query finds this patient's entries; no "Patient.Archived".
        var audit = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?entityType=Patient&entityId={patientId}", TestData.Json);
        Assert.Equal(["Patient.Created"], audit.EnumerateArray().Select(e => e.GetProperty("action").GetString()));
    }

    [Theory]
    [InlineData("serviceIds")]
    [InlineData("departmentId")]
    [Trait("Risk", "R-076")]
    public async Task CreateDoctor_UnknownReference_Returns400(string field)
    {
        using var admin = _data.Admin;
        await _data.CreateDoctorAsync(); // the list below is not empty, so the absence can be seen
        var lastName = "Refused " + Guid.NewGuid().ToString("N")[..8];
        var email = $"refused.{Guid.NewGuid():N}@hospital.test";
        object body = field == "serviceIds"
            ? new { firstName = "Test", lastName, serviceIds = new[] { TestData.MissingId }, email, employeeNumber = "TEST-REFUSED" }
            : new { firstName = "Test", lastName, departmentId = TestData.MissingId, email, employeeNumber = "TEST-REFUSED" };

        var response = await admin.PostAsJsonAsync("/api/Doctor", body, TestData.Json);

        // The reason, not only the code: a 400 from model validation would also pass a status check (rule 18).
        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal(field == "serviceIds" ? "One or more service IDs do not exist" : $"Department with ID {TestData.MissingId} not found",
            problem.GetProperty("detail").GetString());
        var doctors = (await admin.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json)).EnumerateArray().ToList();
        Assert.NotEmpty(doctors);
        Assert.DoesNotContain(doctors, d => d.GetProperty("lastName").GetString() == lastName);
    }

    [Fact]
    [Trait("Scenario", "F-02.2")]
    [Trait("Risk", "R-076")]
    public async Task CreatePatient_UnknownService_Returns400()
    {
        using var admin = _data.Admin;
        await _data.CreatePatientAsync(); // the list below is not empty, so the absence can be seen
        var userName = "Refused Patient " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/Patient",
            TestData.NewPatient(userName, $"unknown.service.{Guid.NewGuid():N}@hospital.test", TestData.MissingId), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal($"Service with ID {TestData.MissingId} not found", problem.GetProperty("detail").GetString());
        var patients = (await admin.GetFromJsonAsync<JsonElement>("/api/Patient", TestData.Json)).EnumerateArray().ToList();
        Assert.NotEmpty(patients);
        Assert.DoesNotContain(patients, p => TestData.FullName(p) == userName);
    }

    [Fact]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.1")]
    public async Task UpdatePatient_ReturnsTheUpdatedPatient()
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var email = $"renamed.{Guid.NewGuid():N}@hospital.test"; // one patient per email (Q-053), so unique per run

        var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.NewPatient("Renamed Patient", email, await _data.ServiceIdAsync(), phone: "+38761200000"), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var patient = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(patientId, patient.GetProperty("id").GetInt32());
        Assert.Equal("Renamed Patient", TestData.FullName(patient));
    }

    [Fact]
    [Trait("Category", "Security")]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-042")]
    public async Task PatientChanges_AreAudited_WithoutPersonalData()
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var email = $"auditcheck.{Guid.NewGuid():N}@hospital.test"; // one patient per email (Q-053), so unique per run
        var update = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.NewPatient("Audit Check Patient", email, await _data.ServiceIdAsync(), phone: "+38761300000"), TestData.Json);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode); // otherwise the absence checks below prove nothing

        var entries = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?entityType=Patient&entityId={patientId}", TestData.Json);

        var actions = entries.EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToList();
        Assert.Contains("Patient.Created", actions);
        Assert.Contains("Patient.Updated", actions);
        var raw = entries.GetRawText();
        Assert.DoesNotContain("Audit", raw);
        Assert.DoesNotContain("Check Patient", raw);
        Assert.DoesNotContain(TestData.DateOfBirth, raw);
        Assert.DoesNotContain(email, raw);
        Assert.DoesNotContain("38761300000", raw);
    }
}
