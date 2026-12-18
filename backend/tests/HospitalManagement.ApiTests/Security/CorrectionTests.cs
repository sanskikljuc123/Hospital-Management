using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Addenda on a signed record and the patient's correction requests (BUSINESS_FLOWS F-20; RISK_REGISTER Q-163 … Q-169;
/// R-145 … R-150). The visit's doctor (<c>_signer</c>), a colleague and a nurse all work in one department, so all three
/// are in the patient's care team; <c>_outsider</c> is a linked doctor of another department who never saw the patient.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class CorrectionTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    private TestUser _signer = null!, _colleague = null!, _nurse = null!, _outsider = null!, _patient = null!, _otherPatient = null!;
    private int _colleagueId, _nurseId, _patientId, _otherPatientId, _otherDepartment;

    public CorrectionTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        var department = await _data.CreateDepartmentAsync();
        _otherDepartment = await _data.CreateDepartmentAsync();
        (_signer, _) = await _data.LinkedDoctorAsync(department);
        (_colleague, _colleagueId) = await _data.LinkedDoctorAsync(department);
        (_nurse, _nurseId) = await _data.LinkedNurseAsync(department);
        (_outsider, _) = await _data.LinkedDoctorAsync(_otherDepartment);
        (_patient, _patientId) = await _data.LinkedPatientAsync();
        (_otherPatient, _otherPatientId) = await _data.LinkedPatientAsync();
    }

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private async Task<HttpResponseMessage> PostAsync(TestUser user, string path, object? body = null)
    {
        using var client = _factory.ClientFor(user);
        return await client.PostAsJsonAsync(path, body ?? new { }, TestData.Json);
    }

    private async Task<JsonElement> ReadAsync(TestUser user, string path)
    {
        using var client = _factory.ClientFor(user);
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
    }

    /// <summary>The record as the nurse reads it, without its addenda, to show that the signed original did not change.</summary>
    private async Task<string> OriginalAsync(int recordId)
    {
        var record = await ReadAsync(_nurse, $"/api/MedicalRecord/{recordId}");
        return string.Join("|", record.EnumerateObject().Where(p => p.Name != "addenda").Select(p => $"{p.Name}={p.Value.GetRawText()}"));
    }

    private async Task<string[]> AddendaTextsAsync(TestUser reader, int recordId) =>
        (await ReadAsync(reader, $"/api/MedicalRecord/{recordId}")).GetProperty("addenda").EnumerateArray()
            .Select(a => a.GetProperty("text").GetString()!).ToArray();

    /// <summary>A signed record of the patient by <c>_signer</c>, with its doctor visible to the nurse (rule 18).</summary>
    private Task<int> SignedAsync(int? patientId = null) => _data.CreateSignedRecordAsync(_signer, patientId ?? _patientId, "Original diagnosis");

    private async Task<int> AddendumAsync(TestUser author, int recordId, string text, string field = "Notes")
    {
        using var response = await PostAsync(author, $"/api/MedicalRecord/{recordId}/addenda", new { field, text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
    }

    private async Task<int> RequestAsync(TestUser patient, int recordId, string text = "The diagnosis is not mine")
    {
        using var response = await PostAsync(patient, $"/api/MedicalRecord/{recordId}/correction-requests", new { text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
    }

    /// <summary>Status, decider, reason and addendum of a request, read from the database (an independent channel, rule 2).</summary>
    private async Task<(string Status, int? DecidedBy, string? Reason, int? AddendumId)> StoredRequestAsync(int requestId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var r = await db.CorrectionRequests.AsNoTracking().SingleAsync(x => x.Id == requestId);
        return (r.Status.ToString(), r.DecidedByDoctorId, r.RefusalReason, r.AddendumId);
    }

    private async Task<int[]> RequestIdsOfRecordAsync(int recordId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.CorrectionRequests.AsNoTracking().Where(r => r.MedicalRecordId == recordId).OrderBy(r => r.Id).Select(r => r.Id).ToArrayAsync();
    }

    private static async Task<string[]> ErrorFieldsAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray();

    private static async Task AssertEmpty403Async(HttpResponseMessage response) =>
        Assert.Equal((HttpStatusCode.Forbidden, ""), (response.StatusCode, await response.Content.ReadAsStringAsync()));

    // ---- Addenda ----

    [Fact]
    [Trait("Risk", "R-146")]
    [Trait("Scenario", "F-20.1")]
    public async Task AddAddendum_TeamDoctorNotSigner_Returns201_OriginalUnchanged_AuditIdsOnly()
    {
        var id = await SignedAsync();
        var before = await OriginalAsync(id);

        using var response = await PostAsync(_colleague, $"/api/MedicalRecord/{id}/addenda", new { field = "Diagnosis", text = "Read: J20.9" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var addendum = Assert.Single((await ReadAsync(_nurse, $"/api/MedicalRecord/{id}")).GetProperty("addenda").EnumerateArray());
        Assert.Equal(("Diagnosis", "Read: J20.9", _colleagueId, "Doctor"),
            (addendum.GetProperty("field").GetString(), addendum.GetProperty("text").GetString(),
                addendum.GetProperty("authorDoctorId").GetInt32(), addendum.GetProperty("authorRole").GetString()));
        Assert.Equal(before, await OriginalAsync(id));
        Assert.Equal(new[] { "MedicalRecord.AddendumAdded", "MedicalRecord.Signed", "MedicalRecord.Created" },
            await _data.AuditActionsAsync("MedicalRecord", id));
        // The audit entry holds ids and the field, never the text (Q-167): the whole payload is an allowlist (rule 4).
        var details = JsonDocument.Parse((await _data.AuditEntriesAsync("MedicalRecord", id)).First().GetProperty("details").GetString()!).RootElement;
        Assert.Equal(new[] { "PatientId", "AddendumId", "Field", "AuthorDoctorId", "AuthorNurseId", "CorrectionRequestId" },
            details.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(("Diagnosis", _colleagueId), (details.GetProperty("Field").GetString(), details.GetProperty("AuthorDoctorId").GetInt32()));
    }

    [Fact]
    [Trait("Risk", "R-145")]
    [Trait("Scenario", "F-20.2")]
    public async Task AddAddendum_Draft_Returns409_StoresNothing()
    {
        var draft = await _data.CreateRecordAsync(_signer, _patientId);

        using var response = await PostAsync(_colleague, $"/api/MedicalRecord/{draft}/addenda", new { field = "Notes", text = "Late note" });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "An addendum can be added only to a signed medical record");
        Assert.Empty(await AddendaTextsAsync(_nurse, draft));
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", draft));
    }

    [Fact]
    [Trait("Risk", "R-145")]
    [Trait("Risk", "R-111")]
    [Trait("Scenario", "F-20.3")]
    public async Task AddAddendum_OutsiderOrUnknownId_SameEmpty403_StoresNothing()
    {
        var id = await SignedAsync();

        using var outside = await PostAsync(_outsider, $"/api/MedicalRecord/{id}/addenda", new { field = "Notes", text = "Outsider" });
        using var unknown = await PostAsync(_colleague, $"/api/MedicalRecord/{TestData.MissingId}/addenda", new { field = "Notes", text = "Unknown" });

        await AssertEmpty403Async(outside);
        await AssertEmpty403Async(unknown);
        Assert.Empty(await AddendaTextsAsync(_nurse, id));
        // Positive control (rule 4): a doctor of the team adds the same addendum.
        await AddendumAsync(_colleague, id, "Team");
        Assert.Equal(new[] { "Team" }, await AddendaTextsAsync(_nurse, id));
    }

    // Break exception: the role check is the ClinicalStaff policy on the action, which authz_mutants.py removes and loosens role by role (G10).
    [Theory]
    [InlineData("Patient")]
    [InlineData("Admin")]
    [Trait("Risk", "R-145")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-20.4")]
    public async Task AddAddendum_AsPatientOrAdmin_Returns403Empty_StoresNothing(string role)
    {
        var id = await SignedAsync();
        var audit = await _data.AuditActionsAsync("MedicalRecord", id);

        using var response = await PostAsync(role == "Patient" ? _patient : TestUser.Create("addendum", role),
            $"/api/MedicalRecord/{id}/addenda", new { field = "Notes", text = "Not staff" });

        await AssertEmpty403Async(response);
        Assert.Empty(await AddendaTextsAsync(_nurse, id));
        Assert.Equal(audit, await _data.AuditActionsAsync("MedicalRecord", id));
        // Positive control (rule 4): a doctor of the team adds one to the same record.
        await AddendumAsync(_colleague, id, "Allowed");
        Assert.Equal(new[] { "Allowed" }, await AddendaTextsAsync(_nurse, id));
    }

    [Theory]
    [InlineData("Diagnosis")]
    [InlineData("Treatment")]
    [Trait("Risk", "R-145")]
    [Trait("Risk", "R-140")]
    [Trait("Scenario", "F-20.5")]
    public async Task AddAddendum_NurseOnDiagnosisOrTreatment_Returns403WithReason_StoresNothing(string field)
    {
        var id = await SignedAsync();

        using var response = await PostAsync(_nurse, $"/api/MedicalRecord/{id}/addenda", new { field, text = "Nurse's correction" });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, "A nurse can change only vital signs and notes");
        Assert.Empty(await AddendaTextsAsync(_nurse, id));
        // Positive control (rule 4): the same nurse adds an addendum on a vital sign.
        await AddendumAsync(_nurse, id, "Pulse was 92", "PulseBpm");
    }

    [Fact]
    [Trait("Risk", "R-148")]
    [Trait("Scenario", "F-20.6")]
    public async Task Patient_ReadsNurseAndDoctorAddenda_OldestFirst_NurseShownByRoleOnly()
    {
        var id = await SignedAsync();
        await AddendumAsync(_nurse, id, "First", "PulseBpm");
        await AddendumAsync(_colleague, id, "Second", "Diagnosis");

        var ofPatient = (await ReadAsync(_patient, $"/api/MedicalRecord/{id}")).GetProperty("addenda").EnumerateArray().ToArray();
        var ofNurse = (await ReadAsync(_nurse, $"/api/MedicalRecord/{id}")).GetProperty("addenda").EnumerateArray().ToArray();

        Assert.Equal(new (string?, string?, JsonValueKind, JsonValueKind)[] { ("First", "Nurse", JsonValueKind.Null, JsonValueKind.Null), ("Second", "Doctor", JsonValueKind.String, JsonValueKind.Null) },
            ofPatient.Select(a => (a.GetProperty("text").GetString(), a.GetProperty("authorRole").GetString(),
                a.GetProperty("authorName").ValueKind, a.GetProperty("authorNurseId").ValueKind)).ToArray());
        // Positive control (rule 4): staff see the nurse's id and name.
        Assert.Equal((_nurseId, JsonValueKind.String), (ofNurse[0].GetProperty("authorNurseId").GetInt32(), ofNurse[0].GetProperty("authorName").ValueKind));
        Assert.Equal(new[] { "First", "Second" }, await AddendaTextsAsync(_patient, id));
    }

    // Break exception: no code routes PUT or DELETE on an addendum; a break would have to add an endpoint, not change a line.
    [Fact]
    [Trait("Risk", "R-146")]
    [Trait("Scenario", "F-20.1")]
    public async Task Addenda_PutOrDeleteOfAnAddendum_IsNotRouted_AndTheAddendumStays()
    {
        var id = await SignedAsync();
        var addendum = await AddendumAsync(_colleague, id, "Kept");
        using var client = _factory.ClientFor(_colleague);

        using var put = await client.PutAsJsonAsync($"/api/MedicalRecord/{id}/addenda/{addendum}", new { field = "Notes", text = "Changed" }, TestData.Json);
        using var delete = await client.DeleteAsync($"/api/MedicalRecord/{id}/addenda/{addendum}");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (put.StatusCode, delete.StatusCode));
        Assert.Equal(new[] { "Kept" }, await AddendaTextsAsync(_nurse, id));
    }

    [Theory]
    [InlineData(2000, HttpStatusCode.Created, 1)]
    [InlineData(2001, HttpStatusCode.BadRequest, 0)]
    [Trait("Risk", "R-150")]
    [Trait("Scenario", "F-20.11")]
    public async Task AddAddendumOrRequest_TextAtAndAboveTheLimit(int length, HttpStatusCode expected, int stored)
    {
        var id = await SignedAsync();
        var text = new string('a', length);

        using var addendum = await PostAsync(_colleague, $"/api/MedicalRecord/{id}/addenda", new { field = "Notes", text });
        using var request = await PostAsync(_patient, $"/api/MedicalRecord/{id}/correction-requests", new { text });

        Assert.Equal((expected, expected), (addendum.StatusCode, request.StatusCode));
        Assert.Equal((stored, stored), ((await AddendaTextsAsync(_nurse, id)).Length, (await RequestIdsOfRecordAsync(id)).Length));
    }

    [Fact]
    [Trait("Risk", "R-150")]
    [Trait("Scenario", "F-20.11")]
    public async Task AddAddendumTooLong_OrRequestBlank_Returns400NamingTheText()
    {
        var id = await SignedAsync();

        using var addendum = await PostAsync(_colleague, $"/api/MedicalRecord/{id}/addenda", new { field = "Notes", text = new string('a', 2001) });
        using var request = await PostAsync(_patient, $"/api/MedicalRecord/{id}/correction-requests", new { text = "  " });

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (addendum.StatusCode, request.StatusCode));
        Assert.Equal(new[] { "Text" }, await ErrorFieldsAsync(addendum));
        Assert.Equal(new[] { "Text" }, await ErrorFieldsAsync(request));
        Assert.Empty(await AddendaTextsAsync(_nurse, id));
        Assert.Empty(await RequestIdsOfRecordAsync(id));
    }

    // ---- Requests ----

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.8")]
    public async Task RequestCorrection_OwnSigned_Returns201Open_SignerResponsible_AuditWithoutText()
    {
        var id = await SignedAsync();

        using var response = await PostAsync(_patient, $"/api/MedicalRecord/{id}/correction-requests", new { text = "My allergy is missing" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        var requestId = body.GetProperty("id").GetInt32();
        Assert.Equal(("Open", null, null, null), await StoredRequestAsync(requestId));
        // The record's doctor, read back independently (rule 2); every test doctor has a unique name.
        Assert.Equal((await ReadAsync(_nurse, $"/api/MedicalRecord/{id}")).GetProperty("doctorName").GetString(),
            body.GetProperty("responsibleDoctorName").GetString());
        Assert.Equal(new[] { "MedicalRecord.CorrectionRequested", "MedicalRecord.Signed", "MedicalRecord.Created" },
            await _data.AuditActionsAsync("MedicalRecord", id));
        Assert.Equal($"{{\"PatientId\":{_patientId},\"CorrectionRequestId\":{requestId}}}",
            (await _data.AuditEntriesAsync("MedicalRecord", id)).First().GetProperty("details").GetString());
    }

    [Theory]
    [InlineData("another patient's record")]
    [InlineData("own draft")]
    [InlineData("unknown id")]
    [Trait("Risk", "R-147")]
    [Trait("Risk", "R-148")]
    [Trait("Scenario", "F-20.9")]
    public async Task RequestCorrection_OtherPatientsRecord_OwnDraft_UnknownId_SameEmpty403_StoresNothing(string target)
    {
        var othersRecord = await SignedAsync(_otherPatientId);
        var ownDraft = await _data.CreateRecordAsync(_signer, _patientId);
        var id = target switch { "another patient's record" => othersRecord, "own draft" => ownDraft, _ => TestData.MissingId };

        using var response = await PostAsync(_patient, $"/api/MedicalRecord/{id}/correction-requests", new { text = "Probe" });

        await AssertEmpty403Async(response);
        Assert.Empty(await RequestIdsOfRecordAsync(othersRecord));
        Assert.Empty(await RequestIdsOfRecordAsync(ownDraft));
        // Positive control (rule 4): the other patient asks for a correction of their own record.
        var allowed = await RequestAsync(_otherPatient, othersRecord);
        Assert.Equal(new[] { allowed }, await RequestIdsOfRecordAsync(othersRecord));
    }

    // Break exception: the role check is the PatientOnly policy, which authz_mutants.py removes and loosens role by role (G10).
    [Theory]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [InlineData("Admin")]
    [Trait("Risk", "R-147")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-20.9")]
    public async Task RequestCorrection_AsStaff_Returns403Empty_StoresNothing(string role)
    {
        var id = await SignedAsync();
        // The doctor and the nurse are in the care team, so the empty 403 is the role check (Q-140 4).
        var user = role switch { "Doctor" => _signer, "Nurse" => _nurse, _ => TestUser.Create("request", role) };

        var audit = await _data.AuditActionsAsync("MedicalRecord", id);

        using var response = await PostAsync(user, $"/api/MedicalRecord/{id}/correction-requests", new { text = "Staff" });

        await AssertEmpty403Async(response);
        Assert.Empty(await RequestIdsOfRecordAsync(id));
        Assert.Equal(audit, await _data.AuditActionsAsync("MedicalRecord", id));
        // Positive control (rule 4): the patient asks for a correction of the same record.
        var allowed = await RequestAsync(_patient, id);
        Assert.Equal(new[] { allowed }, await RequestIdsOfRecordAsync(id));
    }

    // Break exception: the service's check (B-0556) and the unique index (B-0577) each give this 409 alone, as for drafts (Q-158).
    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.10")]
    public async Task RequestCorrection_SecondOpen_Returns409WithReason_OneStays()
    {
        var id = await SignedAsync();
        var first = await RequestAsync(_patient, id);

        using var response = await PostAsync(_patient, $"/api/MedicalRecord/{id}/correction-requests", new { text = "Again" });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "This medical record already has an open correction request");
        Assert.Equal(new[] { first }, await RequestIdsOfRecordAsync(id));
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.10")]
    public async Task OpenCorrectionIndex_SecondOpenInsertedDirectly_IsRefusedByTheDatabase()
    {
        var id = await SignedAsync();
        var first = await RequestAsync(_patient, id);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        Task<int> InsertAsync(string status) => db.Database.ExecuteSqlAsync($"""
            INSERT INTO "CorrectionRequests" ("MedicalRecordId", "PatientId", "Text", "Status", "CreatedAt", "DecidedAt")
            VALUES ({id}, {_patientId}, 'Direct', {status}, now(), now())
            """);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync("Open"));

        Assert.Equal(("23505", "IX_CorrectionRequests_MedicalRecordId_Open"), (refused.SqlState, refused.ConstraintName));
        Assert.Equal(new[] { first }, await RequestIdsOfRecordAsync(id));
        // Positive control (rule 4): a withdrawn request of the same record is stored.
        Assert.Equal(1, await InsertAsync("Withdrawn"));
    }

    // Break exception: both the service's check and the unique index give this 409 alone (as Q-158 for drafts).
    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.10")]
    public async Task RequestCorrection_TwoAtOnce_ExactlyOneOpen()
    {
        var id = await SignedAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(i =>
            PostAsync(_patient, $"/api/MedicalRecord/{id}/correction-requests", new { text = $"At once {i}" })));

        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        Assert.Single(await RequestIdsOfRecordAsync(id));
        foreach (var r in responses) r.Dispose();
    }

    // ---- Decisions ----

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.12")]
    public async Task Accept_TeamDoctor_AddendumAndAcceptedLinked_PatientSeesBoth()
    {
        var id = await SignedAsync();
        var requestId = await RequestAsync(_patient, id);

        using var response = await PostAsync(_colleague, $"/api/MedicalRecord/correction-requests/{requestId}/accept",
            new { field = "Diagnosis", text = "Corrected: J20.9" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await StoredRequestAsync(requestId);
        Assert.Equal(("Accepted", (int?)_colleagueId, (string?)null), (stored.Status, stored.DecidedBy, stored.Reason));
        var addendum = Assert.Single((await ReadAsync(_patient, $"/api/MedicalRecord/{id}")).GetProperty("addenda").EnumerateArray());
        Assert.Equal((stored.AddendumId!.Value, requestId, "Corrected: J20.9"),
            (addendum.GetProperty("id").GetInt32(), addendum.GetProperty("correctionRequestId").GetInt32(), addendum.GetProperty("text").GetString()));
        var own = Assert.Single((await ReadAsync(_patient, "/api/MedicalRecord/correction-requests")).EnumerateArray());
        Assert.Equal(("Accepted", "Corrected: J20.9"), (own.GetProperty("status").GetString(), own.GetProperty("addendumText").GetString()));
        Assert.Equal(new[] { "MedicalRecord.CorrectionAccepted", "MedicalRecord.AddendumAdded", "MedicalRecord.CorrectionRequested",
            "MedicalRecord.Signed", "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.12")]
    public async Task AcceptedWithoutAddendum_OrRefusedWithoutReason_IsRefusedByTheDatabase()
    {
        var id = await SignedAsync();
        var requestId = await RequestAsync(_patient, id);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        var doctor = await _data.DoctorIdOfAsync(_signer);

        var accepted = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            UPDATE "CorrectionRequests" SET "Status" = 'Accepted', "DecidedByDoctorId" = {doctor} WHERE "Id" = {requestId}
            """));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            UPDATE "CorrectionRequests" SET "Status" = 'Refused', "DecidedByDoctorId" = {doctor} WHERE "Id" = {requestId}
            """));

        Assert.Equal(new[] { ("23514", "CK_CorrectionRequests_AcceptedHasAddendum"), ("23514", "CK_CorrectionRequests_RefusedHasReason") },
            new[] { accepted, refused }.Select(e => (e.SqlState, e.ConstraintName ?? "")).ToArray());
        Assert.Equal("Open", (await StoredRequestAsync(requestId)).Status);
        // Positive control (rule 4): refused with a reason is stored.
        Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
            UPDATE "CorrectionRequests" SET "Status" = 'Refused', "DecidedByDoctorId" = {doctor}, "RefusalReason" = 'r' WHERE "Id" = {requestId}
            """));
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.13")]
    public async Task Refuse_WithReason_PatientSeesReasonVerbatim()
    {
        var id = await SignedAsync();
        var requestId = await RequestAsync(_patient, id);

        using var response = await PostAsync(_signer, $"/api/MedicalRecord/correction-requests/{requestId}/refuse",
            new { reason = "The X-ray confirms the diagnosis." });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var own = Assert.Single((await ReadAsync(_patient, "/api/MedicalRecord/correction-requests")).EnumerateArray());
        Assert.Equal(("Refused", "The X-ray confirms the diagnosis.", JsonValueKind.Null),
            (own.GetProperty("status").GetString(), own.GetProperty("refusalReason").GetString(), own.GetProperty("addendumText").ValueKind));
        Assert.Empty(await AddendaTextsAsync(_patient, id));
        var details = JsonDocument.Parse((await _data.AuditEntriesAsync("MedicalRecord", id)).First().GetProperty("details").GetString()!).RootElement;
        Assert.Equal(new[] { "PatientId", "CorrectionRequestId", "DecidedByDoctorId" }, details.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.13")]
    public async Task Refuse_BlankReason_Returns400NamingTheReason_StaysOpen()
    {
        var requestId = await RequestAsync(_patient, await SignedAsync());

        using var response = await PostAsync(_signer, $"/api/MedicalRecord/correction-requests/{requestId}/refuse", new { reason = "   " });

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(new[] { "Reason" }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        Assert.Equal("Open", (await StoredRequestAsync(requestId)).Status);
    }

    // Break exception: the request's row lock and the "still open" check each give this invariant alone (as R-056 for drafts).
    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.14")]
    public async Task AcceptTwiceAtOnce_ExactlyOneAddendum()
    {
        var id = await SignedAsync();
        var requestId = await RequestAsync(_patient, id);

        var responses = await Task.WhenAll(new[] { _signer, _colleague }.Select(d =>
            PostAsync(d, $"/api/MedicalRecord/correction-requests/{requestId}/accept", new { field = "Notes", text = "Answer" })));

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        Assert.Equal(new[] { "Answer" }, await AddendaTextsAsync(_nurse, id));
        Assert.Equal("Accepted", (await StoredRequestAsync(requestId)).Status);
        foreach (var r in responses) r.Dispose();
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.14")]
    public async Task Decide_AlreadyDecided_Returns409WithReason_Unchanged()
    {
        var requestId = await RequestAsync(_patient, await SignedAsync());
        using (var refused = await PostAsync(_signer, $"/api/MedicalRecord/correction-requests/{requestId}/refuse", new { reason = "No" }))
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);

        using var response = await PostAsync(_colleague, $"/api/MedicalRecord/correction-requests/{requestId}/accept", new { field = "Notes", text = "Late" });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "This correction request has already been decided");
        var stored = await StoredRequestAsync(requestId);
        Assert.Equal(("Refused", "No", (int?)null), (stored.Status, stored.Reason, stored.AddendumId));
    }

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.14")]
    public async Task Accept_DoctorOutsideTeamOrUnknownRequest_SameEmpty403_StaysOpen()
    {
        var recordId = await SignedAsync();
        var requestId = await RequestAsync(_patient, recordId);
        var audit = await _data.AuditActionsAsync("MedicalRecord", recordId);

        using var outside = await PostAsync(_outsider, $"/api/MedicalRecord/correction-requests/{requestId}/accept", new { field = "Notes", text = "Outsider" });
        using var unknown = await PostAsync(_signer, $"/api/MedicalRecord/correction-requests/{TestData.MissingId}/accept", new { field = "Notes", text = "Unknown" });

        await AssertEmpty403Async(outside);
        await AssertEmpty403Async(unknown);
        Assert.Equal(("Open", (int?)null, (string?)null, (int?)null), await StoredRequestAsync(requestId));
        Assert.Empty(await AddendaTextsAsync(_nurse, recordId));
        Assert.Equal(audit, await _data.AuditActionsAsync("MedicalRecord", recordId));
    }

    // Break exception: the role check is the DoctorOnly policy, which authz_mutants.py removes and loosens role by role (G10).
    [Theory]
    [InlineData("Nurse")]
    [InlineData("Patient")]
    [InlineData("Admin")]
    [Trait("Risk", "R-149")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-20.14")]
    public async Task AcceptOrRefuse_AsNursePatientAdmin_Returns403Empty_StaysOpen(string role)
    {
        var recordId = await SignedAsync();
        var requestId = await RequestAsync(_patient, recordId);
        var audit = await _data.AuditActionsAsync("MedicalRecord", recordId);
        var user = role switch { "Nurse" => _nurse, "Patient" => _patient, _ => TestUser.Create("decider", role) };

        using var accept = await PostAsync(user, $"/api/MedicalRecord/correction-requests/{requestId}/accept", new { field = "Notes", text = "No" });
        using var refuse = await PostAsync(user, $"/api/MedicalRecord/correction-requests/{requestId}/refuse", new { reason = "No" });

        await AssertEmpty403Async(accept);
        await AssertEmpty403Async(refuse);
        Assert.Equal(("Open", (int?)null, (string?)null, (int?)null), await StoredRequestAsync(requestId));
        Assert.Empty(await AddendaTextsAsync(_nurse, recordId));
        Assert.Equal(audit, await _data.AuditActionsAsync("MedicalRecord", recordId));
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.15")]
    public async Task Withdraw_OwnOpen_IsWithdrawn()
    {
        var requestId = await RequestAsync(_patient, await SignedAsync());

        using var response = await PostAsync(_patient, $"/api/MedicalRecord/correction-requests/{requestId}/withdraw");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("Withdrawn", null, null, null), await StoredRequestAsync(requestId));
    }

    // Break exception: the role check is the PatientOnly policy, which authz_mutants.py removes and loosens role by role (G10).
    [Theory]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [InlineData("Admin")]
    [Trait("Risk", "R-147")]
    [Trait("Risk", "R-020")]
    [Trait("Scenario", "F-20.15")]
    public async Task Withdraw_AsStaff_Returns403Empty_StaysOpen(string role)
    {
        var recordId = await SignedAsync();
        var requestId = await RequestAsync(_patient, recordId);
        var audit = await _data.AuditActionsAsync("MedicalRecord", recordId);
        // The doctor and the nurse are in the care team, so the empty 403 is the role check (Q-140 4).
        var user = role switch { "Doctor" => _signer, "Nurse" => _nurse, _ => TestUser.Create("withdraw", role) };

        using var response = await PostAsync(user, $"/api/MedicalRecord/correction-requests/{requestId}/withdraw");

        await AssertEmpty403Async(response);
        Assert.Equal(("Open", (int?)null, (string?)null, (int?)null), await StoredRequestAsync(requestId));
        Assert.Equal(audit, await _data.AuditActionsAsync("MedicalRecord", recordId));
        // Positive control (rule 4): the patient withdraws the same request.
        using var own = await PostAsync(_patient, $"/api/MedicalRecord/correction-requests/{requestId}/withdraw");
        Assert.Equal((HttpStatusCode.OK, "Withdrawn"), (own.StatusCode, (await StoredRequestAsync(requestId)).Status));
    }

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.15")]
    public async Task Withdraw_OtherPatientsRequestOrUnknown_SameEmpty403_StaysOpen()
    {
        var recordId = await SignedAsync(_otherPatientId);
        var requestId = await RequestAsync(_otherPatient, recordId);
        var audit = await _data.AuditActionsAsync("MedicalRecord", recordId);

        using var others = await PostAsync(_patient, $"/api/MedicalRecord/correction-requests/{requestId}/withdraw");
        using var unknown = await PostAsync(_patient, $"/api/MedicalRecord/correction-requests/{TestData.MissingId}/withdraw");

        await AssertEmpty403Async(others);
        await AssertEmpty403Async(unknown);
        Assert.Equal(("Open", (int?)null, (string?)null, (int?)null), await StoredRequestAsync(requestId));
        Assert.Equal(audit, await _data.AuditActionsAsync("MedicalRecord", recordId));
    }

    // ---- Lists ----

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.16")]
    public async Task ListRequests_Patient_SeesOnlyOwn()
    {
        var own = await RequestAsync(_patient, await SignedAsync());
        var others = await RequestAsync(_otherPatient, await SignedAsync(_otherPatientId));

        var ofPatient = await ReadAsync(_patient, "/api/MedicalRecord/correction-requests");
        var ofOther = await ReadAsync(_otherPatient, "/api/MedicalRecord/correction-requests");

        Assert.Equal(new[] { own }, ofPatient.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray());
        Assert.Equal(new[] { others }, ofOther.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.17")]
    public async Task ListRequests_Doctor_OnlyOpenOfTheTeam()
    {
        var open = await RequestAsync(_patient, await SignedAsync());
        var withdrawn = await RequestAsync(_patient, await SignedAsync());
        using (var w = await PostAsync(_patient, $"/api/MedicalRecord/correction-requests/{withdrawn}/withdraw"))
            Assert.Equal(HttpStatusCode.OK, w.StatusCode);

        var ofColleague = (await ReadAsync(_colleague, "/api/MedicalRecord/correction-requests")).EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray();
        var ofOutsider = (await ReadAsync(_outsider, "/api/MedicalRecord/correction-requests")).EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray();

        Assert.Contains(open, ofColleague);
        Assert.DoesNotContain(withdrawn, ofColleague);
        Assert.DoesNotContain(open, ofOutsider);
    }
}
