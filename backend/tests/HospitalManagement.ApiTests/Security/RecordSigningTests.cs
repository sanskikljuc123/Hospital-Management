using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Drafts, signing and deleting a draft (BUSINESS_FLOWS F-16; RISK_REGISTER Q-131 … Q-136): a patient never sees a draft
/// (R-101), a signed record never changes (R-100), only the author deletes a draft and it leaves a trace (R-105), a stale
/// save is refused (R-056), and an appointment a record points to cannot be deleted (R-058).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class RecordSigningTests : IAsyncLifetime
{
    private const string StaleRevision = "Someone else saved this medical record in the meantime. Reload it and try again.";

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    private TestUser _d1 = null!, _d2 = null!, _nurse = null!, _patient = null!;
    private int _d1Id, _patientId;

    public RecordSigningTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        // Both doctors and the nurse work in one department, so all three are in the patient's care team once
        // _d1 has seen the patient (Q-140): _d2 is the colleague who amends, the nurse reads.
        var department = await _data.CreateDepartmentAsync();
        (_d1, _d1Id) = await _data.LinkedDoctorAsync(department);
        (_d2, _) = await _data.LinkedDoctorAsync(department);
        (_nurse, _) = await _data.LinkedNurseAsync(department);
        (_patient, _patientId) = await _data.LinkedPatientAsync();
    }

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-053")]
    [Trait("Scenario", "F-16.1")]
    public async Task CreateRecord_WithoutAppointment_Returns400_AndCreatesNothing()
    {
        var existing = await _data.CreateRecordAsync(_d1, _patientId); // the list below is not empty (rule 4)
        using var d1 = _factory.ClientFor(_d1);

        var response = await d1.PostAsJsonAsync("/api/MedicalRecord", new { patientId = _patientId, diagnosis = "Synthetic" }, TestData.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        // The model validation names the field; the service's own refusal (a detail, no "errors") is only the backstop.
        Assert.True(problem.TryGetProperty("errors", out _), $"the model validation did not refuse it: {problem}");
        Assert.Equal(new[] { "AppointmentId" }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        Assert.Equal(new[] { existing }, await RecordIdsAsync());
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.1")]
    public async Task CreateRecord_WithoutDiagnosis_IsADraftAtRevisionOne()
    {
        var visit = await _data.StartedAppointmentAsync(_patientId, _d1Id);
        using var d1 = _factory.ClientFor(_d1);

        var response = await d1.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = visit, notes = "Waiting for tests", status = "Signed", signedByDoctorId = _d1Id },
            TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var record = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        // A body that claims "Signed" is ignored: every new record is a draft.
        Assert.Equal(("Draft", JsonValueKind.Null, JsonValueKind.Null, 1),
            (record.GetProperty("status").GetString(), record.GetProperty("diagnosis").ValueKind,
                record.GetProperty("signedByDoctorId").ValueKind, record.GetProperty("revision").GetInt32()));
    }

    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Scenario", "F-16.2")]
    public async Task Patient_ReadsOwnDraft_GetsTheSameAnswerAsAnUnknownId()
    {
        var signed = await _data.CreateSignedRecordAsync(_d1, _patientId);
        var draft = await _data.CreateRecordAsync(_d1, _patientId, "Draft diagnosis");
        using var patient = _factory.ClientFor(_patient);
        // Preconditions (rule 18): the patient reads their signed record, and a nurse reads the draft.
        Assert.Equal(HttpStatusCode.OK, (await patient.GetAsync($"/api/MedicalRecord/{signed}")).StatusCode);
        using var nurse = _factory.ClientFor(_nurse);
        Assert.Equal("Draft diagnosis", (await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{draft}", TestData.Json))
            .GetProperty("diagnosis").GetString());

        using var ownDraft = await patient.GetAsync($"/api/MedicalRecord/{draft}");
        using var unknown = await patient.GetAsync($"/api/MedicalRecord/{TestData.MissingId}");

        Assert.Equal((HttpStatusCode.Forbidden, ""), (ownDraft.StatusCode, await ownDraft.Content.ReadAsStringAsync()));
        Assert.Equal((unknown.StatusCode, await unknown.Content.ReadAsStringAsync()),
            (ownDraft.StatusCode, await ownDraft.Content.ReadAsStringAsync()));
    }

    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Scenario", "F-16.2")]
    public async Task Patient_ListsOwnRecords_SeesOnlySigned()
    {
        var signed = await _data.CreateSignedRecordAsync(_d1, _patientId);
        var draft = await _data.CreateRecordAsync(_d1, _patientId);
        using var patient = _factory.ClientFor(_patient);

        var own = await patient.GetFromJsonAsync<JsonElement>("/api/MedicalRecord", TestData.Json);

        Assert.Equal(new[] { signed }, own.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray());
        // Positive control (rule 4): clinical staff list both.
        Assert.Equal(new[] { signed, draft }.Order().ToArray(), (await RecordIdsAsync()).Order().ToArray());
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.4")]
    public async Task SignRecord_ByTheVisitsDoctor_IsSigned_AndAudited()
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId, "Signed diagnosis");
        using var d1 = _factory.ClientFor(_d1);

        var response = await d1.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var nurse = _factory.ClientFor(_nurse);
        var stored = await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{id}", TestData.Json); // another identity (rule 2)
        Assert.Equal(("Signed", _d1Id, "Signed diagnosis"),
            (stored.GetProperty("status").GetString(), stored.GetProperty("signedByDoctorId").GetInt32(), stored.GetProperty("diagnosis").GetString()));
        Assert.Equal(new[] { "MedicalRecord.Signed", "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.5")]
    public async Task SignRecord_ByALinkedDoctorNotOnTheVisit_Returns403_AndStaysDraft()
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId);
        using var d2 = _factory.ClientFor(_d2);

        var response = await d2.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, "Only the doctor of the record's appointment can sign it");
        Assert.Equal("Draft", (await ReadAsNurseAsync(id)).GetProperty("status").GetString());
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    // Break exception: the role check is the controller's DoctorOnly attribute, which authz_mutants.py removes and loosens role by role (G10); a find/replace break would repeat that mutant.
    [Theory]
    [InlineData("Nurse")]
    [InlineData("Admin")]
    [InlineData("Patient")]
    [Trait("Risk", "R-100")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-16.5")]
    public async Task SignRecord_AsNurseAdminOrPatient_Returns403_AndStaysDraft(string role)
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId);
        // The nurse is in the care team, so the empty 403 is the role check, not the team check (Q-140 4).
        using var client = _factory.ClientFor(role switch { "Patient" => _patient, "Nurse" => _nurse, _ => TestUser.Create("signer", role) });

        var response = await client.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json);

        Assert.Equal((HttpStatusCode.Forbidden, ""), (response.StatusCode, await response.Content.ReadAsStringAsync()));
        Assert.Equal("Draft", (await ReadAsNurseAsync(id)).GetProperty("status").GetString());
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.6")]
    public async Task UpdateRecord_Signed_Returns409_AndChangesNothing()
    {
        var id = await _data.CreateSignedRecordAsync(_d1, _patientId, "Signed diagnosis");
        var before = (await ReadAsNurseAsync(id)).GetRawText();
        using var d1 = _factory.ClientFor(_d1);

        var response = await d1.PutAsJsonAsync($"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "Changed" }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict,
            "A signed medical record cannot be changed; corrections are added as an addendum");
        Assert.Equal(before, (await ReadAsNurseAsync(id)).GetRawText());
        Assert.Equal(1, (await HistoryAsync(id)).GetArrayLength());
        Assert.Equal(new[] { "MedicalRecord.Signed", "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Fact]
    [Trait("Risk", "R-056")]
    [Trait("Scenario", "F-16.3")]
    [Trait("Scenario", "F-09.3")]
    public async Task UpdateRecord_StaleRevision_Returns409_AndTheFirstSaveStays()
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId, "Original");
        using var d1 = _factory.ClientFor(_d1);
        using var d2 = _factory.ClientFor(_d2);
        // Both opened revision 1; the second doctor saves first.
        Assert.Equal(HttpStatusCode.OK,
            (await d2.PutAsJsonAsync($"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "First save" }, TestData.Json)).StatusCode);

        var response = await d1.PutAsJsonAsync($"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "Second save" }, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, StaleRevision);
        Assert.Equal("First save", (await ReadAsNurseAsync(id)).GetProperty("diagnosis").GetString());
        Assert.Equal(new[] { "Original", "First save" },
            (await HistoryAsync(id)).EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray());
    }

    // Rule 20: the invariant on the stored state after both requests, not only their status codes.
    // Break exception: without the row lock the second save fails only when both requests read before either commits, which a single run cannot force; the lock's text is reviewed in MedicalRecordLocking.cs.
    [Fact]
    [Trait("Risk", "R-056")]
    [Trait("Scenario", "F-16.3")]
    public async Task UpdateRecord_TwoSavesOfTheSameRevisionAtOnce_ExactlyOneIsStored()
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId, "Original");
        using var d1 = _factory.ClientFor(_d1);
        using var d2 = _factory.ClientFor(_d2);

        var responses = await Task.WhenAll(
            d1.PutAsJsonAsync($"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "Save by one" }, TestData.Json),
            d2.PutAsJsonAsync($"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "Save by two" }, TestData.Json));

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        var history = (await HistoryAsync(id)).EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray();
        Assert.Equal(2, history.Length);
        Assert.Equal(history[1], (await ReadAsNurseAsync(id)).GetProperty("diagnosis").GetString());
    }

    // Rule 20: the invariant on the stored state after both requests. With the row lock one of them waits and then
    // sees the other: a signature first refuses the save (409), a save first makes the signature's revision stale (409).
    // Without it both can succeed, and the record is signed with content its doctor never saw (R-100).
    // Break exception: without the row lock both requests succeed only when both read before either commits, which a single run cannot force; the lock's text is reviewed in MedicalRecordLocking.cs.
    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.4")]
    public async Task SaveAndSignOfTheSameRevisionAtOnce_ASignedRecordKeepsTheContentItsDoctorSaw()
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId, "Original");
        using var d1 = _factory.ClientFor(_d1);
        using var d2 = _factory.ClientFor(_d2);

        var responses = await Task.WhenAll(
            d2.PutAsJsonAsync($"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "Saved at the same moment" }, TestData.Json),
            d1.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json));

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        var stored = await ReadAsNurseAsync(id);
        var state = (stored.GetProperty("status").GetString(), (await HistoryAsync(id)).GetArrayLength(), stored.GetProperty("diagnosis").GetString());
        Assert.Contains(state, new (string?, int, string?)[] { ("Signed", 1, "Original"), ("Draft", 2, "Saved at the same moment") });
    }

    [Theory]
    [InlineData("sign")]
    [InlineData("delete")]
    [Trait("Risk", "R-021")]
    [Trait("Risk", "R-105")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-16.5")]
    [Trait("Scenario", "F-17.6")]
    public async Task UnlinkedDoctor_SignsOrDeletesADraft_Returns403Empty_AndTheDraftStays(string action)
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId, "Unlinked target");
        var before = (await ReadAsNurseAsync(id)).GetRawText();
        using var unlinked = _factory.ClientFor(TestUser.Doctor());

        using var response = action == "sign"
            ? await unlinked.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json)
            : await unlinked.DeleteAsync($"/api/MedicalRecord/{id}");

        // A doctor without a profile has no care team, so the team check refuses first, with nothing in the body (Q-140 4).
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.Equal(before, (await ReadAsNurseAsync(id)).GetRawText());
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.7")]
    public async Task DeleteRecord_DraftByAuthor_VanishesForEveryone_HistoryKept()
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId, "Mistaken draft");
        Assert.Equal(new[] { id }, await RecordIdsAsync()); // positive control for the empty list below (rule 4)
        using var d1 = _factory.ClientFor(_d1);

        var response = await d1.DeleteAsync($"/api/MedicalRecord/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var nurse = _factory.ClientFor(_nurse);
        using var byId = await nurse.GetAsync($"/api/MedicalRecord/{id}");
        await ErrorBody.AssertRefusedAsync(byId, HttpStatusCode.NotFound, $"Medical record with ID {id} not found");
        Assert.Empty(await RecordIdsAsync());
        Assert.Equal(new[] { "Mistaken draft" },
            (await HistoryAsync(id)).EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray());
        Assert.Equal(new[] { "MedicalRecord.DraftDeleted", "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.8")]
    public async Task DeleteRecord_ByAnotherDoctor_Returns403_AndTheDraftStays()
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId);
        using var d2 = _factory.ClientFor(_d2);

        var response = await d2.DeleteAsync($"/api/MedicalRecord/{id}");

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, "Only the doctor who wrote the draft can delete it");
        Assert.Equal(new[] { id }, await RecordIdsAsync());
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.8")]
    public async Task DeleteRecord_Signed_Returns409_AndTheRecordStays()
    {
        var id = await _data.CreateSignedRecordAsync(_d1, _patientId);
        using var d1 = _factory.ClientFor(_d1);

        var response = await d1.DeleteAsync($"/api/MedicalRecord/{id}");

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "A signed medical record cannot be deleted");
        Assert.Equal(new[] { id }, await RecordIdsAsync());
        Assert.Equal(new[] { "MedicalRecord.Signed", "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    // Break exception: the role check is the controller's DoctorOnly attribute, which authz_mutants.py removes and loosens role by role (G10); a find/replace break would repeat that mutant.
    [Theory]
    [InlineData("Nurse")]
    [InlineData("Admin")]
    [InlineData("Patient")]
    [Trait("Risk", "R-105")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-16.8")]
    public async Task DeleteRecord_AsNurseAdminOrPatient_Returns403_AndTheDraftStays(string role)
    {
        var id = await _data.CreateRecordAsync(_d1, _patientId);
        // The nurse is in the care team, so the empty 403 is the role check, not the team check (Q-140 4).
        using var client = _factory.ClientFor(role switch { "Patient" => _patient, "Nurse" => _nurse, _ => TestUser.Create("remover", role) });

        var response = await client.DeleteAsync($"/api/MedicalRecord/{id}");

        Assert.Equal((HttpStatusCode.Forbidden, ""), (response.StatusCode, await response.Content.ReadAsStringAsync()));
        Assert.Equal(new[] { id }, await RecordIdsAsync());
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Theory]
    [InlineData("signed")]
    [InlineData("deleted draft")]
    [Trait("Risk", "R-058")]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.9")]
    public async Task DeleteAppointment_WithAMedicalRecord_Returns409_AndBothStay(string record)
    {
        var (recordId, visit) = await _data.CreateRecordWithVisitAsync(_d1, _patientId);
        var deleted = record == "deleted draft";
        using var d1 = _factory.ClientFor(_d1);
        using var arranged = deleted
            ? await d1.DeleteAsync($"/api/MedicalRecord/{recordId}")
            : await d1.PostAsJsonAsync($"/api/MedicalRecord/{recordId}/sign", new { revision = 1 }, TestData.Json);
        Assert.Equal(deleted ? HttpStatusCode.NoContent : HttpStatusCode.OK, arranged.StatusCode); // rule 18
        var free = await _data.StartedAppointmentAsync(_patientId, _d1Id);
        using var admin = _data.Admin;

        var response = await admin.DeleteAsync($"/api/Appointment/{visit}");
        // Positive control (rule 4): a visit no record points to is deleted.
        var control = await admin.DeleteAsync($"/api/Appointment/{free}");

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict,
            "This appointment has medical records and cannot be deleted; cancel it instead if it has not started");
        Assert.Equal(HttpStatusCode.NoContent, control.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/Appointment/{visit}")).StatusCode);
        Assert.Equal(1, (await HistoryAsync(recordId)).GetArrayLength());
        Assert.Equal(new[] { "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", visit));
    }

    private async Task<JsonElement> ReadAsNurseAsync(int id)
    {
        using var nurse = _factory.ClientFor(_nurse);
        return await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{id}", TestData.Json);
    }

    private async Task<JsonElement> HistoryAsync(int id)
    {
        using var nurse = _factory.ClientFor(_nurse);
        return await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord/{id}/history", TestData.Json);
    }

    /// <summary>The records of this test's own patient, as clinical staff list them.</summary>
    private async Task<int[]> RecordIdsAsync()
    {
        using var nurse = _factory.ClientFor(_nurse);
        return (await nurse.GetFromJsonAsync<JsonElement>($"/api/MedicalRecord?patientId={_patientId}", TestData.Json))
            .EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray();
    }
}
