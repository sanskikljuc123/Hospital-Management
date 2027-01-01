using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Catalog;

/// <summary>
/// The patient model and archive of R-044 on the real API and PostgreSQL (RISK_REGISTER Q-094, Q-095, Q-096): the list
/// order in the database's collation, who lists archived patients, restore, the refusals for an archived patient, the
/// request binding of the new fields, and an archive and a booking at the same moment. Expected texts are the decided
/// ones, as literals (rule 2).
/// </summary>
[Collection(ApiCollection.Name)]
public class PatientArchiveTests : IAsyncLifetime
{
    private const string ArchivedDetail = "The patient is archived.";
    private const string NotArchivedDetail = "The patient is not archived.";

    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public PatientArchiveTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<int> CreateAsync(HttpClient admin, string name)
    {
        var response = await admin.PostAsJsonAsync("/api/Patient",
            TestData.NewPatient(name, $"archive.{Tag()}@hospital.test", await _data.ServiceIdAsync()), TestData.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        _data.RegisterPatient(id);
        return id;
    }

    private static async Task ArchiveAsync(HttpClient admin, int id) =>
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/Patient/{id}")).StatusCode); // rule 18

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, string url = "/api/Patient") =>
        (await client.GetFromJsonAsync<JsonElement>(url, TestData.Json)).EnumerateArray().ToList();

    private static async Task<JsonElement> ReadAsync(HttpClient client, int id) =>
        await client.GetFromJsonAsync<JsonElement>($"/api/Patient/{id}", TestData.Json);

    [Fact]
    [Trait("Risk", "R-085")]
    [Trait("Scenario", "F-02.12")]
    [Trait("Risk", "R-044")]
    public async Task ListPatients_LeavesOutArchived_SortedByLastNameThenFirstName()
    {
        using var admin = _data.Admin;
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var tag = Tag();
        // Last names share the test's tag, so only this test's patients are compared; "Zz" sorts them after the others.
        var zedB = await CreateAsync(admin, $"Zed Zz{tag} B");
        var abeA = await CreateAsync(admin, $"Abe Zz{tag} A");
        var zedA = await CreateAsync(admin, $"Zed Zz{tag} A");
        var archived = await CreateAsync(admin, $"Ada Zz{tag} A");
        await ArchiveAsync(admin, archived);

        var listed = (await ListAsync(nurse)).Where(p => p.GetProperty("lastName").GetString()!.StartsWith($"Zz{tag}", StringComparison.Ordinal))
            .Select(p => p.GetProperty("id").GetInt32()).ToArray();
        var onlyArchived = (await ListAsync(admin, "/api/Patient?archived=true")).Select(p => p.GetProperty("id").GetInt32()).ToList();

        Assert.Equal(new[] { abeA, zedA, zedB }, listed);
        Assert.Contains(archived, onlyArchived); // positive control: the archived patient exists and is found (rule 4)
        Assert.DoesNotContain(abeA, onlyArchived);
    }

    [Theory]
    [Trait("Risk", "R-085")]
    [Trait("Risk", "R-005")]
    [InlineData("Doctor")]
    [Trait("Scenario", "F-02.12")]
    [InlineData("Nurse")]
    public async Task ListArchivedPatients_AsOtherStaffThanAdmin_Returns403WithAnEmptyBody(string role)
    {
        using var admin = _data.Admin;
        var archived = await CreateAsync(admin, $"Hidden {Tag()}");
        await ArchiveAsync(admin, archived);
        using var client = _factory.ClientFor(role == "Doctor" ? TestUser.Doctor() : TestUser.Nurse());

        using var response = await client.GetAsync("/api/Patient?archived=true");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        Assert.Contains(archived, (await ListAsync(admin, "/api/Patient?archived=true")).Select(p => p.GetProperty("id").GetInt32()));
    }

    [Fact]
    [Trait("Risk", "R-044")]
    [Trait("Scenario", "F-02.13")]
    [Trait("Risk", "R-013")]
    public async Task Restore_ReturnsThePatient_ListsThemAgain_AndAuditsArchiveAndRestore()
    {
        using var admin = _data.Admin;
        var id = await CreateAsync(admin, $"Restored {Tag()}");
        var before = await ReadAsync(admin, id);
        await ArchiveAsync(admin, id);

        using var response = await admin.PostAsync($"/api/Patient/{id}/restore", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var restored = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.True(JsonElement.DeepEquals(before, restored), $"before {before.GetRawText()}, restored {restored.GetRawText()}");
        Assert.Contains(id, (await ListAsync(admin)).Select(p => p.GetProperty("id").GetInt32()));
        Assert.Equal(new[] { "Patient.Restored", "Patient.Archived", "Patient.Created" }, await _data.AuditActionsAsync("Patient", id));
    }

    [Fact]
    [Trait("Scenario", "F-02.13")]
    [Trait("Risk", "R-044")]
    public async Task Restore_TwiceAtOnce_IsDoneOnce_TheSecondGets409()
    {
        using var admin = _data.Admin;
        var id = await CreateAsync(admin, $"Twice {Tag()}");
        using (var archived = await admin.DeleteAsync($"/api/Patient/{id}"))
            Assert.Equal(HttpStatusCode.NoContent, archived.StatusCode); // rule 18

        await using var locked = await RowLockHolder.LockPatientAsync(_fixture.ConnectionString, id);
        var sending = new[] { admin.PostAsync($"/api/Patient/{id}/restore", null), admin.PostAsync($"/api/Patient/{id}/restore", null) };
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30),
            "both restores to wait on the patient's row");
        await locked.ReleaseAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict, NotArchivedDetail);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(admin, id)).GetProperty("archivedAt").ValueKind); // rule 20
        Assert.Equal(new[] { "Patient.Restored", "Patient.Archived", "Patient.Created" }, await _data.AuditActionsAsync("Patient", id));
        foreach (var r in responses) r.Dispose();
    }

    [Fact]
    [Trait("Scenario", "F-02.13")]
    [Trait("Risk", "R-044")]
    public async Task Restore_AnActivePatient_Returns409_AndChangesNothing()
    {
        using var admin = _data.Admin;
        var id = await CreateAsync(admin, $"Active {Tag()}");
        var before = await ReadAsync(admin, id);

        using var response = await admin.PostAsync($"/api/Patient/{id}/restore", null);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, []);
        Assert.Equal(NotArchivedDetail, problem.GetProperty("detail").GetString());
        Assert.True(JsonElement.DeepEquals(before, await ReadAsync(admin, id)), "the patient changed");
        Assert.Equal(new[] { "Patient.Created" }, await _data.AuditActionsAsync("Patient", id));
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task DeleteAndRestore_AMissingPatient_Return404()
    {
        using var admin = _data.Admin;

        using var delete = await admin.DeleteAsync($"/api/Patient/{TestData.MissingId}");
        using var restore = await admin.PostAsync($"/api/Patient/{TestData.MissingId}/restore", null);

        Assert.Equal($"Patient with ID {TestData.MissingId} not found",
            ErrorBody.AssertRevealsNothing(delete, await delete.Content.ReadAsStringAsync(), HttpStatusCode.NotFound, []).GetProperty("detail").GetString());
        Assert.Equal($"Patient with ID {TestData.MissingId} not found",
            ErrorBody.AssertRevealsNothing(restore, await restore.Content.ReadAsStringAsync(), HttpStatusCode.NotFound, []).GetProperty("detail").GetString());
    }

    [Fact]
    [Trait("Scenario", "F-02.5")]
    [Trait("Risk", "R-044")]
    public async Task Delete_AnArchivedPatient_Returns404_AndKeepsTheFirstArchive()
    {
        using var admin = _data.Admin;
        var id = await CreateAsync(admin, $"Twice {Tag()}");
        await ArchiveAsync(admin, id);
        var archived = await ReadAsync(admin, id);

        using var response = await admin.DeleteAsync($"/api/Patient/{id}");

        // Q-095 B: the same answer as for a missing patient.
        Assert.Equal($"Patient with ID {id} not found",
            ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.NotFound, []).GetProperty("detail").GetString());
        Assert.True(JsonElement.DeepEquals(archived, await ReadAsync(admin, id)), "the archived patient changed");
        Assert.Equal(new[] { "Patient.Archived", "Patient.Created" }, await _data.AuditActionsAsync("Patient", id));
    }

    [Fact]
    [Trait("Scenario", "F-02.12")]
    [Trait("Risk", "R-085")]
    public async Task Update_AnArchivedPatient_Returns409_AndChangesNothing()
    {
        using var admin = _data.Admin;
        var id = await CreateAsync(admin, $"Frozen {Tag()}");
        await ArchiveAsync(admin, id);
        var archived = await ReadAsync(admin, id);

        using var response = await admin.PutAsJsonAsync($"/api/Patient/{id}", TestData.PatientBody(archived, name: $"Renamed {Tag()}"), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, []);
        Assert.Equal(ArchivedDetail, problem.GetProperty("detail").GetString());
        Assert.True(JsonElement.DeepEquals(archived, await ReadAsync(admin, id)), "the archived patient changed");
        Assert.Equal(new[] { "Patient.Archived", "Patient.Created" }, await _data.AuditActionsAsync("Patient", id));
    }

    [Fact]
    [Trait("Risk", "R-085")]
    [Trait("Scenario", "F-02.12")]
    [Trait("Risk", "R-084")]
    public async Task Book_AnArchivedPatient_Returns409_AndCreatesNothing()
    {
        var (_, doctorId) = await _data.LinkedDoctorAsync();
        using var admin = _data.Admin;
        var id = await CreateAsync(admin, $"Unbookable {Tag()}");
        await ArchiveAsync(admin, id);

        using var response = await admin.PostAsJsonAsync("/api/Appointment", new
        {
            patientId = id, doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(9).AddHours(9), durationMinutes = 30
        }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, []);
        Assert.Equal(ArchivedDetail, problem.GetProperty("detail").GetString());
        // Positive control for both queries (rule 4): CatalogTests.DeletePatient_WithFutureAppointment_Returns409_AndChangesNothing
        // finds a booked appointment and its notification with the same filters.
        Assert.Empty(await ListAsync(admin, $"/api/Appointment?patientId={id}"));
        Assert.Equal(0, await _data.NotificationCountAsync(id));
    }

    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData("dateOfBirth", "2026-02-30")]            // no such day
    [InlineData("dateOfBirth", "1990-01-01T00:00:00Z")]  // a time is not a date of birth
    [InlineData("dateOfBirth", "01.01.1990")]
    [InlineData("phone", "38761123456")]                 // no +
    [InlineData("phone", "+387 61 123 456")]
    [Trait("Scenario", "F-02.2")]
    [InlineData("firstName", "   ")]
    public async Task CreatePatient_InvalidNewField_Returns400_AndStoresNothing(string field, string value)
    {
        using var admin = _data.Admin;
        var tag = Tag();
        var body = JsonSerializer.SerializeToNode(
            TestData.NewPatient($"Invalid Zz{tag}", $"invalid.{tag}@hospital.test", await _data.ServiceIdAsync()), TestData.Json)!;
        body[field] = value;

        using var response = await admin.PostAsJsonAsync("/api/Patient", body, TestData.Json);

        // The 400 names the field under test: "firstName" by validation, "$.dateOfBirth" when the JSON does not bind.
        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        // TryGetProperty: a 400 without field errors fails with a message, not a KeyNotFoundException (rule 19).
        Assert.True(problem.TryGetProperty("errors", out var errors), $"The 400 has no field errors: {problem.GetRawText()}");
        Assert.Contains(errors.EnumerateObject().Select(e => e.Name),
            name => name.Equals(field, StringComparison.OrdinalIgnoreCase) || name.Equals("$." + field, StringComparison.Ordinal));
        Assert.DoesNotContain((await ListAsync(admin)).Select(p => p.GetProperty("lastName").GetString()), n => n == $"Zz{tag}");
        // Positive control (rule 4): the same body with the field as TestData sends it is stored and found by that filter.
        using var valid = await admin.PostAsJsonAsync("/api/Patient",
            TestData.NewPatient($"Invalid Zz{tag}", $"invalid.{tag}@hospital.test", await _data.ServiceIdAsync()), TestData.Json);
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        _data.RegisterPatient((await valid.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32());
        Assert.Single((await ListAsync(admin)).Select(p => p.GetProperty("lastName").GetString()), n => n == $"Zz{tag}");
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task CreatePatient_NewFields_AreStoredAndReturnedAsSent()
    {
        using var admin = _data.Admin;
        var tag = Tag();
        var email = $"fields.{tag}@hospital.test";
        // One day inside the limit of 130 years (Q-094), so the test also passes when UTC midnight comes while it runs.
        var dateOfBirth = DateTime.UtcNow.AddYears(-130).AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using var response = await admin.PostAsJsonAsync("/api/Patient", new
        {
            firstName = "  Ana ", lastName = $"Maria Zz{tag}", dateOfBirth, phone = "+123456789012345",
            email, serviceId = await _data.ServiceIdAsync()
        }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        _data.RegisterPatient(id);
        var read = await ReadAsync(admin, id); // independent read (rule 2)
        Assert.Equal(("Ana", $"Maria Zz{tag}", dateOfBirth, "+123456789012345", email, JsonValueKind.Null),
            (read.GetProperty("firstName").GetString(), read.GetProperty("lastName").GetString(), read.GetProperty("dateOfBirth").GetString(),
             read.GetProperty("phone").GetString(), read.GetProperty("email").GetString(), read.GetProperty("archivedAt").ValueKind));
    }

    // Q-096, R-084: the archive and the booking both lock the patient's row first, so whichever comes second sees the
    // first. Both are queued behind a lock this test holds, then released together. Rule 20: the stored state after both
    // never holds an archived patient with a future appointment.
    [Fact]
    [Trait("Scenario", "F-02.14")]
    [Trait("Risk", "R-084")]
    public async Task ArchiveAndBooking_AtTheSameMoment_NeverLeaveAnArchivedPatientWithAFutureAppointment()
    {
        var (_, doctorId) = await _data.LinkedDoctorAsync();
        using var admin = _data.Admin;
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var id = await CreateAsync(admin, $"Race {Tag()}");
        string archive, book;
        await using (var holder = await RowLockHolder.LockPatientAsync(_fixture.ConnectionString, id))
        {
            var archiving = admin.DeleteAsync($"/api/Patient/{id}");
            var booking = nurse.PostAsJsonAsync("/api/Appointment", new
            {
                patientId = id, doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(11).AddHours(9), durationMinutes = 30
            }, TestData.Json);
            await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, holder.ProcessId, 2, TimeSpan.FromSeconds(10),
                "the archive and the booking waiting on the patient's row");
            await holder.ReleaseAsync();
            using var archived = await archiving;
            using var booked = await booking;
            archive = ((int)archived.StatusCode).ToString(CultureInfo.InvariantCulture);
            book = ((int)booked.StatusCode).ToString(CultureInfo.InvariantCulture);
        }

        var patient = await ReadAsync(admin, id);
        var future = (await ListAsync(admin, $"/api/Appointment?patientId={id}"))
            .Where(a => a.GetProperty("status").GetString() is "Scheduled" or "Confirmed").ToList();
        var isArchived = patient.GetProperty("archivedAt").ValueKind != JsonValueKind.Null;
        // Exactly one of the two outcomes, and the answers say which: archived with no appointment (204, 409), or booked
        // and still active (409, 201).
        Assert.Equal(isArchived ? ("204", "409", 0) : ("409", "201", 1), (archive, book, future.Count));
    }
}
