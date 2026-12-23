using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>Record author and editor, SECURITY_TESTING §3 "Record author and editor"; BUSINESS_FLOWS F-08, F-09.</summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class RecordAuthorTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    private TestUser _d1 = null!, _d2 = null!, _nurse = null!;
    private int _d1Id, _d2Id, _patientId;
    private string _patientEmail = "";

    public RecordAuthorTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        // One department for both doctors and the nurse: the care team of every patient _d1 sees (Q-140).
        var department = await _data.CreateDepartmentAsync();
        (_d1, _d1Id) = await _data.LinkedDoctorAsync(department);
        (_d2, _d2Id) = await _data.LinkedDoctorAsync(department);
        (_nurse, _) = await _data.LinkedNurseAsync(department);
        _patientEmail = $"writer.{Guid.NewGuid():N}@hospital.test";
        _patientId = await _data.CreatePatientAsync(_patientEmail);
    }

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-010")]
    [Trait("Scenario", "F-08.2")]
    public async Task CreateRecord_BodyNamesAnotherDoctor_AuthorIsTheCaller()
    {
        var visit = await _data.StartedAppointmentAsync(_patientId, _d1Id);
        using var client = _factory.ClientFor(_d1);

        var response = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = visit, doctorId = _d2Id, diagnosis = "Synthetic diagnosis" }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var record = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(_d1Id, record.GetProperty("doctorId").GetInt32());
    }

    // Break exception: only the count of stored records changed, read from the database instead of a nurse's list, which the care team now limits (Q-140); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-010")]
    [Trait("Scenario", "F-08.3")]
    public async Task CreateRecord_ForAnotherDoctorsAppointment_Returns400_AndCreatesNothing()
    {
        var appointmentOfD2 = await _data.CreateAppointmentAsync(_patientId, _d2Id, daysAhead: 9);
        using var client = _factory.ClientFor(_d1);
        var before = await CountRecordsAsync();

        var response = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = appointmentOfD2, diagnosis = "Synthetic" }, TestData.Json);

        // The reason, not only the code: a 400 from model validation would also pass a status check (rule 18).
        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal($"Appointment with ID {appointmentOfD2} not found for this patient and doctor", problem.GetProperty("detail").GetString());
        Assert.Equal(before, await CountRecordsAsync());
    }

    // F-08.3. POST /api/MedicalRecord asks no access policy (the author comes from the account), so the comparison of the
    // visit's patient with the record's (MedicalRecordService.CreateAsync) is the only control between a doctor and another
    // patient's record. The visit is the caller's own and has started, so only its patient differs (rule 21).
    [Fact]
    [Trait("Risk", "R-010")]
    [Trait("Scenario", "F-08.3")]
    public async Task CreateRecord_ForOwnStartedVisitOfAnotherPatient_Returns400_AndWritesNothingForEitherPatient()
    {
        var otherPatientId = await _data.CreatePatientAsync();
        var visitOfOther = await _data.StartedAppointmentAsync(otherPatientId, _d1Id);
        using var client = _factory.ClientFor(_d1);
        // Rule 21 c: the visit exists and is the caller's, with the other patient.
        var visit = await client.GetFromJsonAsync<JsonElement>($"/api/Appointment/{visitOfOther}", TestData.Json);
        Assert.Equal((otherPatientId, _d1Id), (visit.GetProperty("patientId").GetInt32(), visit.GetProperty("doctorId").GetInt32()));
        var before = (await CountRecordsAsync(), await _data.RecordCountInDbAsync(otherPatientId));

        var response = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = visitOfOther, diagnosis = "Synthetic diagnosis TEST-R010" }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.BadRequest,
            $"Appointment with ID {visitOfOther} not found for this patient and doctor");
        Assert.Equal(before, (await CountRecordsAsync(), await _data.RecordCountInDbAsync(otherPatientId)));
        Assert.Empty(await RecordsCreatedByAsync(_d1));
        // Positive control (rules 4 and 21 c): the same visit takes a record of its own patient, and the same audit query finds it.
        var own = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = otherPatientId, appointmentId = visitOfOther, diagnosis = "Synthetic diagnosis TEST-R010" }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        var ownId = (await own.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        Assert.Equal(new[] { ownId.ToString(CultureInfo.InvariantCulture) }, await RecordsCreatedByAsync(_d1));
    }

    // F-08.3 for a nurse (Q-158): any doctor's visit of the record's patient, never another patient's. The visit is in her
    // department and the body holds only notes and a vital sign, so neither the department nor the field rule refuses it.
    [Fact]
    [Trait("Risk", "R-010")]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-08.3")]
    public async Task CreateRecord_AsNurse_ForAVisitOfAnotherPatient_Returns400_AndWritesNothingForEitherPatient()
    {
        var otherPatientId = await _data.CreatePatientAsync();
        var visitOfOther = await _data.StartedAppointmentAsync(otherPatientId, _d1Id); // _d1's department is the nurse's
        using var client = _factory.ClientFor(_nurse);
        var visit = await client.GetFromJsonAsync<JsonElement>($"/api/Appointment/{visitOfOther}", TestData.Json);
        Assert.Equal(otherPatientId, visit.GetProperty("patientId").GetInt32()); // rule 21 c
        var before = (await CountRecordsAsync(), await _data.RecordCountInDbAsync(otherPatientId));

        var response = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = visitOfOther, notes = "Measured at arrival TEST-R010", pulseBpm = 72 }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.BadRequest,
            $"Appointment with ID {visitOfOther} not found for this patient");
        Assert.Equal(before, (await CountRecordsAsync(), await _data.RecordCountInDbAsync(otherPatientId)));
        Assert.Empty(await RecordsCreatedByAsync(_nurse));
        // Positive control (rules 4 and 21 c): the same body for the visit's own patient is stored and audited.
        var own = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = otherPatientId, appointmentId = visitOfOther, notes = "Measured at arrival TEST-R010", pulseBpm = 72 }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        var ownId = (await own.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        Assert.Equal(new[] { ownId.ToString(CultureInfo.InvariantCulture) }, await RecordsCreatedByAsync(_nurse));
    }

    // Break exception: only the count of stored records changed, read from the database instead of a nurse's list, which the care team now limits (Q-140); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-053")]
    [Trait("Scenario", "F-08.4")]
    public async Task CreateRecord_ForOwnAppointmentThatHasNotStarted_Returns409_AndCreatesNothing()
    {
        var futureAppointment = await _data.CreateAppointmentAsync(_patientId, _d1Id, daysAhead: 10);
        using var client = _factory.ClientFor(_d1);
        var before = await CountRecordsAsync();

        var response = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = futureAppointment, diagnosis = "Synthetic" }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, []);
        Assert.Equal("A medical record can only be attached to an appointment that has started and was not cancelled or missed",
            problem.GetProperty("detail").GetString());
        Assert.Equal(before, await CountRecordsAsync());
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-021")]
    [Trait("Scenario", "F-01.2")]
    public async Task UnlinkedDoctor_CreatesRecord_Returns403()
    {
        // A complete body, so model validation passes and the refusal is the missing link (rule 21).
        var visit = await _data.StartedAppointmentAsync(_patientId, _d1Id);
        using var client = _factory.ClientFor(TestUser.Doctor());
        var before = await CountRecordsAsync();

        var response = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = visit, diagnosis = "Synthetic" }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, "This account is not linked to a doctor profile");
        Assert.Equal(before, await CountRecordsAsync());
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-09.1")]
    public async Task AnotherDoctorAmendsRecord_EditorAndRevisionAreRecorded()
    {
        var recordId = await _data.CreateRecordAsync(_d1, _patientId, "Original diagnosis");
        using var d2 = _factory.ClientFor(_d2);

        var response = await d2.PutAsJsonAsync($"/api/MedicalRecord/{recordId}",
            new { revision = 1, diagnosis = "Amended diagnosis", treatment = "Rest" }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var record = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(_d1Id, record.GetProperty("doctorId").GetInt32());
        Assert.Equal(_d2Id, record.GetProperty("lastEditedByDoctorId").GetInt32());
        Assert.Equal(2, record.GetProperty("revision").GetInt32());

        var history = await d2.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}/history", TestData.Json);
        var revisions = history.EnumerateArray().ToList();
        Assert.Equal(2, revisions.Count);
        Assert.Equal("Original diagnosis", revisions[0].GetProperty("diagnosis").GetString());
        Assert.Equal(_d1Id, revisions[0].GetProperty("editedByDoctorId").GetInt32());
        Assert.Equal("Amended diagnosis", revisions[1].GetProperty("diagnosis").GetString());
        Assert.Equal(_d2Id, revisions[1].GetProperty("editedByDoctorId").GetInt32());
        Assert.Equal(new[] { "Diagnosis", "Treatment" },
            revisions[1].GetProperty("changedFields").EnumerateArray().Select(f => f.GetString()).ToArray());
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-09.2")]
    public async Task EditWithoutChanges_CreatesNoRevision()
    {
        var recordId = await _data.CreateRecordAsync(_d1, _patientId, "Unchanged diagnosis");
        using var d1 = _factory.ClientFor(_d1);

        var response = await d1.PutAsJsonAsync($"/api/MedicalRecord/{recordId}",
            new { revision = 1, diagnosis = "Unchanged diagnosis" }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var history = await d1.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}/history", TestData.Json);
        Assert.Equal(1, history.GetArrayLength());
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-09.5")]
    public async Task Patient_ReadsHistoryOfOwnRecord_Returns403()
    {
        // Signed, so the patient may read the record itself (R-101).
        var recordId = await _data.CreateSignedRecordAsync(_d1, _patientId);
        // The record's own patient, so the refusal is the history rule (clinical staff only), not the ownership check
        // that refuses anyone else's record. Precondition (rule 18): the same account reads the record itself.
        using var client = _factory.ClientFor(await NonDoctorAsync("Patient"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/MedicalRecord/{recordId}")).StatusCode);

        var response = await client.GetAsync($"/api/MedicalRecord/{recordId}/history");

        await AssertHistoryRefusedAsync(response, recordId);
    }

    [Fact]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-09.5")]
    public async Task Admin_ReadsHistory_Returns403()
    {
        var recordId = await _data.CreateRecordAsync(_d1, _patientId);
        using var client = _factory.ClientFor(TestUser.Admin());

        var response = await client.GetAsync($"/api/MedicalRecord/{recordId}/history");

        await AssertHistoryRefusedAsync(response, recordId);
    }

    // Only a linked doctor or nurse may amend a record (R-010, R-020). The authorization matrix shows the role refusal;
    // this test shows that nothing was stored: no new version, no editor, no audit entry. A nurse's saves are in
    // NurseDraftTests (Q-158, Q-159).
    // Break exception: the role check is the controller's ClinicalStaff attribute, which authz_mutants.py removes and loosens role by role (G10); a find/replace break would repeat that mutant.
    [Theory]
    [InlineData("Admin")]
    [InlineData("Patient")]
    [Trait("Risk", "R-010")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-09.1")]
    public async Task AmendRecord_AsAdminOrPatient_Returns403_AndChangesNothing(string role)
    {
        var recordId = await _data.CreateRecordAsync(_d1, _patientId, "Original diagnosis");
        using var client = _factory.ClientFor(await NonDoctorAsync(role));
        using var nurse = _factory.ClientFor(_nurse);
        var before = (await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}", TestData.Json)).GetRawText();

        var response = await client.PutAsJsonAsync($"/api/MedicalRecord/{recordId}",
            new { revision = 1, diagnosis = "Amended by " + role }, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.Equal(before, (await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}", TestData.Json)).GetRawText());
        var history = await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}/history", TestData.Json);
        Assert.Equal(new[] { "Original diagnosis" },
            history.EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray());
        // The exact list: the query finds the creation (positive control), so an amendment would be a second entry.
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", recordId));
    }

    // Q-063: the administrator's row is R-020 (Admin is not in the class roles), the patient's R-010 (only a linked
    // doctor or nurse may author a record; a nurse's drafts are in NurseDraftTests, Q-158).
    // Break exception: the role check is the controller's ClinicalStaff attribute, which authz_mutants.py removes and loosens role by role (G10); a find/replace break would repeat that mutant.
    [Theory]
    [InlineData("Admin")]
    [InlineData("Patient")]
    [Trait("Risk", "R-010")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-08.5")]
    public async Task CreateRecord_AsAdminOrPatient_Returns403_AndCreatesNothing(string role)
    {
        var (existing, visit) = await _data.CreateRecordWithVisitAsync(_d1, _patientId); // the list below is not empty (rule 4)
        var writer = await NonDoctorAsync(role);
        using var client = _factory.ClientFor(writer);

        var response = await client.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = visit, diagnosis = "Synthetic diagnosis TEST-000851" }, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        using var nurse = _factory.ClientFor(_nurse);
        var records = await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord?patientId={_patientId}", TestData.Json);
        Assert.Equal(new[] { existing }, records.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray());
        using var admin = _data.Admin;
        var byWriter = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=MedicalRecord.Created&userId={Uri.EscapeDataString(writer.Subject)}", TestData.Json);
        Assert.Empty(byWriter.EnumerateArray());
        // Positive control (rule 4): the same audit query finds the record the linked doctor wrote above.
        var byDoctor = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=MedicalRecord.Created&userId={Uri.EscapeDataString(_d1.Subject)}", TestData.Json);
        Assert.Equal(existing.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Assert.Single(byDoctor.EnumerateArray()).GetProperty("entityId").GetString());
    }

    /// <summary>A role refusal with an empty body (Q-073), of a history that exists and clinical staff read (rule 4).</summary>
    private async Task AssertHistoryRefusedAsync(HttpResponseMessage response, int recordId)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        using var nurse = _factory.ClientFor(_nurse);
        var history = await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{recordId}/history", TestData.Json);
        Assert.Equal(1, history.GetArrayLength());
    }

    /// <summary>A caller who is not a doctor; the patient is linked to this test's patient, so it is refused even for its own record.</summary>
    private async Task<TestUser> NonDoctorAsync(string role)
    {
        // A nurse of the care team, so her refusal is the role check, not the team check (Q-140 4).
        if (role == "Nurse") return _nurse;
        var user = TestUser.Create("writer", role) with { Email = _patientEmail }; // a patient link needs the patient's email (Q-065)
        if (role == "Patient") await _data.LinkAsync(user, patientId: _patientId); // arrange only, no assertion (rule 15)
        return user;
    }

    /// <summary>
    /// The records of this test's own patient in the database, so another test's records cannot change the count and no
    /// reader's access rule can hide a record that was stored (Q-140).
    /// </summary>
    private Task<int> CountRecordsAsync() => _data.RecordCountInDbAsync(_patientId);

    /// <summary>Ids of the records the account created, from the audit log (this test's own account, so no other test's entry).</summary>
    private async Task<string[]> RecordsCreatedByAsync(TestUser writer)
    {
        using var admin = _data.Admin;
        var entries = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=MedicalRecord.Created&userId={Uri.EscapeDataString(writer.Subject)}", TestData.Json);
        return entries.EnumerateArray().Select(e => e.GetProperty("entityId").GetString()!).ToArray();
    }
}
