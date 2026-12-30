using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Emergency access (BUSINESS_FLOWS F-21; RISK_REGISTER Q-170 … Q-174, R-151 … R-156): read only for 24 hours, every read
/// audited on the patient. Department X: team doctor <c>_d1</c>, who wrote the records. Department Y: holder doctor
/// <c>_d2</c>, holder nurse <c>_ny</c>, and the reference outsiders <c>_d3</c> and <c>_ny2</c>, who never hold access.
/// Patient P: signed record R with an addendum and an open correction request CR, and draft R2.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class EmergencyAccessTests : IAsyncLifetime
{
    private const string DraftDiagnosis = "Emergency diagnosis draft";
    private const string SignedDiagnosis = "Emergency diagnosis signed";
    private const string AddendumText = "Synthetic addendum for emergency access";
    private const string AdminEnded =
        "An administrator ended your emergency access to this patient. You can open a new one 24 hours after it was ended.";
    private static readonly (HttpStatusCode, string) EmptyForbidden = (HttpStatusCode.Forbidden, "");

    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private TestUser _d1 = null!, _d2 = null!, _d3 = null!, _ny = null!, _ny2 = null!, _patient = null!;
    private int _d1Id, _d2Id, _y, _p, _r, _r2, _cr;

    public EmergencyAccessTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        var x = await _data.CreateDepartmentAsync();
        _y = await _data.CreateDepartmentAsync();
        (_d1, _d1Id) = await _data.LinkedDoctorAsync(x);
        (_d2, _d2Id) = await _data.LinkedDoctorAsync(_y);
        (_d3, _) = await _data.LinkedDoctorAsync(_y);
        (_ny, _) = await _data.LinkedNurseAsync(_y);
        (_ny2, _) = await _data.LinkedNurseAsync(_y);
        (_patient, _p) = await _data.LinkedPatientAsync();
        _r = await _data.CreateSignedRecordAsync(_d1, _p, SignedDiagnosis);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(_d1, $"/api/MedicalRecord/{_r}/addenda", new { field = "Notes", text = AddendumText })).Status);
        var request = await PostAsync(_patient, $"/api/MedicalRecord/{_r}/correction-requests", new { text = "Synthetic correction request" });
        Assert.Equal(HttpStatusCode.Created, request.Status);
        _cr = JsonDocument.Parse(request.Body).RootElement.GetProperty("id").GetInt32();
        _r2 = await _data.CreateRecordAsync(_d1, _p, DraftDiagnosis);
    }

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(TestUser caller, string path)
    {
        using var client = _factory.ClientFor(caller);
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<(HttpStatusCode Status, string Body)> PostAsync(TestUser caller, string path, object? body = null)
    {
        using var client = _factory.ClientFor(caller);
        using var response = await client.PostAsJsonAsync(path, body ?? new { }, TestData.Json);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The patient's audit entries with this action: a refusal adds none (rule 5).</summary>
    private async Task<int> AuditedAsync(int patientId, string action) =>
        (await _data.AuditEntriesAsync("Patient", patientId)).Count(e => e.GetProperty("action").GetString() == action);

    private async Task<HttpResponseMessage> GrantResponseAsync(TestUser caller, object body)
    {
        using var client = _factory.ClientFor(caller);
        return await client.PostAsJsonAsync("/api/EmergencyAccess", body, TestData.Json);
    }

    private async Task<(HttpStatusCode, string)> WriteAsync(TestUser caller, string write)
    {
        using var client = _factory.ClientFor(caller);
        using var response = write switch
        {
            "PUT draft" => await client.PutAsJsonAsync($"/api/MedicalRecord/{_r2}", new { revision = 1, diagnosis = DraftDiagnosis, pulseBpm = 80 }, TestData.Json),
            "sign draft" => await client.PostAsJsonAsync($"/api/MedicalRecord/{_r2}/sign", new { revision = 1 }, TestData.Json),
            "DELETE draft" => await client.DeleteAsync($"/api/MedicalRecord/{_r2}"),
            "addendum on signed" => await client.PostAsJsonAsync($"/api/MedicalRecord/{_r}/addenda", new { field = "Notes", text = "Written under emergency" }, TestData.Json),
            "accept correction" => await client.PostAsJsonAsync($"/api/MedicalRecord/correction-requests/{_cr}/accept", new { field = "Notes", text = "Accepted under emergency" }, TestData.Json),
            "refuse correction" => await client.PostAsJsonAsync($"/api/MedicalRecord/correction-requests/{_cr}/refuse", new { reason = "Refused under emergency" }, TestData.Json),
            _ => throw new ArgumentOutOfRangeException(nameof(write))
        };
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>What a write would change, read by team doctor D1 and through the audit (rule 5).</summary>
    private async Task<string> SnapshotAsync() => string.Join("\n",
        (await GetAsync(_d1, $"/api/MedicalRecord/{_r}")).Body,
        (await GetAsync(_d1, $"/api/MedicalRecord/{_r2}")).Body,
        (await GetAsync(_d1, $"/api/MedicalRecord/{_r2}/history")).Body,
        (await GetAsync(_d1, "/api/MedicalRecord/correction-requests")).Body,
        string.Join(",", await _data.AuditActionsAsync("MedicalRecord", _r)),
        string.Join(",", await _data.AuditActionsAsync("MedicalRecord", _r2)),
        await _data.RecordCountInDbAsync(_p));

    private async Task AssertWriteRefusedAsync(TestUser holder, TestUser outsider, string write)
    {
        await _data.GrantEmergencyAccessAsync(holder, _p);
        // Rule 21 c: the access is real (the holder reads the draft) and the targets exist (D1 sees CR open).
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(holder, $"/api/MedicalRecord/{_r2}")).Status);
        Assert.Contains($"\"id\":{_cr},", (await GetAsync(_d1, "/api/MedicalRecord/correction-requests")).Body, StringComparison.Ordinal);
        var before = await SnapshotAsync();

        var withAccess = await WriteAsync(holder, write);
        var withoutAccess = await WriteAsync(outsider, write);

        // The outsider's answer, empty: no other check (a signed record, the signer rule) refused it (rule 21 b).
        Assert.Equal(EmptyForbidden, withAccess);
        Assert.Equal(withoutAccess, withAccess);
        Assert.Equal(before, await SnapshotAsync());
    }

    [Theory]
    [InlineData("PUT draft")]
    [InlineData("sign draft")]
    [InlineData("DELETE draft")]
    [InlineData("addendum on signed")]
    [InlineData("accept correction")]
    [InlineData("refuse correction")]
    [Trait("Risk", "R-151")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-21.4")]
    public Task EmergencyDoctor_EveryWrite_GetsTheEmptyOutsider403_AndChangesNothing(string write) =>
        AssertWriteRefusedAsync(_d2, _d3, write);

    [Theory]
    [InlineData("PUT draft")]
    [InlineData("DELETE draft")]
    [InlineData("addendum on signed")]
    [Trait("Risk", "R-151")]
    [Trait("Risk", "R-107")]
    [Trait("Scenario", "F-21.4")]
    public Task EmergencyNurse_EveryWrite_GetsTheEmptyOutsider403_AndChangesNothing(string write) =>
        AssertWriteRefusedAsync(_ny, _ny2, write);

    // Break exception: a new record is checked against its visit, never against the patient's care team or an emergency access, so no line ties it to the access; the test guards against one (R-151).
    [Fact]
    [Trait("Risk", "R-151")]
    [Trait("Scenario", "F-21.4")]
    public async Task EmergencyHolder_CreatesARecord_GetsTheSameAnswerAsWithoutTheAccess()
    {
        var visit = await _data.StartedAppointmentAsync(_p, _d1Id);
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        await _data.GrantEmergencyAccessAsync(_ny, _p);
        var before = await _data.RecordCountInDbAsync(_p);
        var body = new { patientId = _p, appointmentId = visit, diagnosis = "Written under emergency" };

        async Task<(HttpStatusCode, string?)> CreateAsync(TestUser caller)
        {
            var (status, text) = await PostAsync(caller, "/api/MedicalRecord", body);
            // The problem's detail, not its traceId, which differs per request; a missing detail compares as null, so the
            // failure shows the expected reason (rule 21).
            return (status, JsonDocument.Parse(text).RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
        }

        var doctor = await CreateAsync(_d2);
        var nurse = await CreateAsync(_ny);

        // The outsiders' own refusals, with their reasons, never a 201 (rule 21).
        Assert.Equal((HttpStatusCode.BadRequest, $"Appointment with ID {visit} not found for this patient and doctor"), doctor);
        Assert.Equal(await CreateAsync(_d3), doctor);
        Assert.Equal((HttpStatusCode.Forbidden, "A nurse can write only records of visits in her department"), nurse);
        Assert.Equal(await CreateAsync(_ny2), nurse);
        Assert.Equal(before, await _data.RecordCountInDbAsync(_p));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.3")]
    public async Task EmergencyHolder_ReadsTheListByIdAndHistory_DraftsAndAddendaIncluded()
    {
        Assert.Equal(EmptyForbidden, await GetAsync(_d2, $"/api/MedicalRecord/{_r2}")); // without access (rule 4)
        await _data.GrantEmergencyAccessAsync(_d2, _p);

        var list = JsonDocument.Parse((await GetAsync(_d2, $"/api/MedicalRecord?patientId={_p}")).Body).RootElement;
        var draft = await GetAsync(_d2, $"/api/MedicalRecord/{_r2}");
        var signed = JsonDocument.Parse((await GetAsync(_d2, $"/api/MedicalRecord/{_r}")).Body).RootElement;
        var history = await GetAsync(_d2, $"/api/MedicalRecord/{_r2}/history");

        Assert.Equal(new[] { _r2, _r }, list.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray());
        Assert.Equal((HttpStatusCode.OK, DraftDiagnosis), (draft.Status, JsonDocument.Parse(draft.Body).RootElement.GetProperty("diagnosis").GetString()));
        Assert.Equal((SignedDiagnosis, AddendumText), (signed.GetProperty("diagnosis").GetString(),
            signed.GetProperty("addenda").EnumerateArray().Single().GetProperty("text").GetString()));
        Assert.Equal(new[] { DraftDiagnosis }, JsonDocument.Parse(history.Body).RootElement.EnumerateArray()
            .Select(v => v.GetProperty("diagnosis").GetString()).ToArray());
        // The list without a patient shows the team only (Q-170, design answer 4): D2's team holds none of P's records.
        Assert.Equal("[]", (await GetAsync(_d2, "/api/MedicalRecord")).Body);
    }

    /// <summary>Patient <paramref name="patientId"/> (linked as <paramref name="patient"/>) asks for a correction of a new
    /// record signed by D1; the request's id.</summary>
    private async Task<int> RequestCorrectionAsync(TestUser patient, int patientId, string text)
    {
        var record = await _data.CreateSignedRecordAsync(_d1, patientId);
        var request = await PostAsync(patient, $"/api/MedicalRecord/{record}/correction-requests", new { text });
        Assert.Equal(HttpStatusCode.Created, request.Status);
        return JsonDocument.Parse(request.Body).RootElement.GetProperty("id").GetInt32();
    }

    private static int[] Ids(string body) =>
        JsonDocument.Parse(body).RootElement.EnumerateArray().Select(r => r.GetProperty("id").GetInt32()).ToArray();

    [Fact]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.3")]
    public async Task EmergencyDoctor_WithThePatient_SeesOnlyTheirOpenCorrectionRequests_OldestFirst()
    {
        var refused = await RequestCorrectionAsync(_patient, _p, "Synthetic request refused later");
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(_d1, $"/api/MedicalRecord/correction-requests/{refused}/refuse", new { reason = "Synthetic refusal" })).Status);
        var second = await RequestCorrectionAsync(_patient, _p, "Synthetic second open request");
        var (other, otherId) = await _data.LinkedPatientAsync();
        var othersRequest = await RequestCorrectionAsync(other, otherId, "Synthetic request of another patient");
        await _data.GrantEmergencyAccessAsync(_d2, _p);

        var holder = await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={_p}");

        // Positive control (rule 4): D1's team holds the other patient's request and the refused one was refused.
        Assert.Contains(othersRequest, Ids((await GetAsync(_d1, "/api/MedicalRecord/correction-requests")).Body));
        Assert.Equal(HttpStatusCode.OK, holder.Status);
        Assert.Equal(new[] { _cr, second }, Ids(holder.Body)); // P's open requests only, oldest first (Q-170, 2026-12-23)
        Assert.Equal(new[] { "Synthetic correction request", "Synthetic second open request" },
            JsonDocument.Parse(holder.Body).RootElement.EnumerateArray().Select(r => r.GetProperty("text").GetString()).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.3")]
    [Trait("Scenario", "F-21.9")]
    public async Task EmergencyDoctor_AskingForAnotherPatientOrNone_GetsTheTeamListOnly_NothingAudited()
    {
        var (other, otherId) = await _data.LinkedPatientAsync();
        await RequestCorrectionAsync(other, otherId, "Synthetic request of another patient");
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        Assert.Equal(new[] { _cr }, Ids((await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={_p}")).Body)); // rule 4
        var audited = await AuditedAsync(_p, "EmergencyAccess.Read");

        var another = await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={otherId}");
        var none = await GetAsync(_d2, "/api/MedicalRecord/correction-requests");

        // D2's team holds neither patient (Q-170 D): the answer of the team view, empty; no emergency read happened.
        Assert.Equal((HttpStatusCode.OK, "[]"), another);
        Assert.Equal((HttpStatusCode.OK, "[]"), none);
        Assert.Equal((audited, 0), (await AuditedAsync(_p, "EmergencyAccess.Read"), await AuditedAsync(otherId, "EmergencyAccess.Read")));
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.10")]
    public async Task EmergencyDoctor_PatientWithoutOpenRequests_EmptyList_IsAuditedAsWell()
    {
        var withoutRequests = await _data.CreatePatientAsync();
        await _data.CreateSignedRecordAsync(_d1, withoutRequests);
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(_d2, withoutRequests);
        var before = (await _data.AuditEntriesAsync("Patient", withoutRequests)).Select(e => e.GetProperty("id").GetInt64()).ToHashSet();

        var holder = await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={withoutRequests}");

        Assert.Equal((HttpStatusCode.OK, "[]"), holder);
        var added = (await _data.AuditEntriesAsync("Patient", withoutRequests)).Where(e => !before.Contains(e.GetProperty("id").GetInt64()));
        // The doctor looked, so the look is recorded, as for an empty list of records (Q-172).
        Assert.Equal(new[] { ("EmergencyAccess.Read", $$"""{"GrantId":{{grantId}},"Read":"CorrectionRequests","RecordId":null}""") },
            added.Select(e => (e.GetProperty("action").GetString()!, e.GetProperty("details").GetString()!)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.3")]
    public async Task EmergencyNurse_WithThePatient_CorrectionRequests_Returns403()
    {
        await _data.GrantEmergencyAccessAsync(_ny, _p);
        // Rule 21 c: the nurse's access is real, and the same call answers a doctor holding one.
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_ny, $"/api/MedicalRecord/{_r2}")).Status);
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        Assert.Equal(new[] { _cr }, Ids((await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={_p}")).Body));
        var audited = await AuditedAsync(_p, "EmergencyAccess.Read");

        var nurse = await GetAsync(_ny, $"/api/MedicalRecord/correction-requests?patientId={_p}");

        Assert.Equal(EmptyForbidden, nurse); // a nurse sees no correction requests, even under emergency access (Q-167)
        Assert.Equal(audited, await AuditedAsync(_p, "EmergencyAccess.Read"));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.5")]
    public async Task EmergencyDoctor_AfterTheEnd_CorrectionRequestsOfThePatient_AreGone()
    {
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(_d2, _p);
        Assert.Equal(new[] { _cr }, Ids((await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={_p}")).Body)); // rule 4
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(_d2, $"/api/EmergencyAccess/{grantId}/end")).Status);
        var audited = await AuditedAsync(_p, "EmergencyAccess.Read");

        var holder = await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={_p}");

        Assert.Equal((HttpStatusCode.OK, "[]"), holder);
        Assert.Equal(audited, await AuditedAsync(_p, "EmergencyAccess.Read"));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.9")]
    public async Task EmergencyAccess_OpensOnlyItsPatient_ForOnlyItsHolder_WhateverTheBodyNames()
    {
        var (_, q) = await _data.LinkedPatientAsync();
        var qRecord = await _data.CreateSignedRecordAsync(_d1, q, "Other patient's diagnosis");
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        var d2UserId = await _data.ProvisionAsync(_d2);

        // D3 names D2 as holder in the body; the access is D3's own, for Q only (the extra members are not part of the contract).
        using var forged = await GrantResponseAsync(_d3, new { patientId = q, reason = "UrgentConsultation", holderUserId = d2UserId });
        Assert.Equal(HttpStatusCode.Created, forged.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d2, $"/api/MedicalRecord/{_r}")).Status); // positive control
        Assert.Equal(EmptyForbidden, await GetAsync(_d2, $"/api/MedicalRecord/{qRecord}"));
        Assert.Equal(EmptyForbidden, await GetAsync(_d3, $"/api/MedicalRecord/{_r}"));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d3, $"/api/MedicalRecord/{qRecord}")).Status);
        var granted = (await _data.AuditEntriesAsync("Patient", q)).Single(e => e.GetProperty("action").GetString() == "EmergencyAccess.Granted");
        Assert.Equal(_d3.Subject, granted.GetProperty("userId").GetString());
    }

    [Theory]
    [InlineData("""{"patientId":0}""", "Reason")]
    [InlineData("""{"patientId":0,"reason":"Curious"}""", "$.reason")]
    [InlineData("""{"patientId":0,"reason":7}""", "Reason")]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.2")]
    public async Task Grant_MissingOrUnknownReason_Returns400NamingTheField_StoresNothing(string json, string field)
    {
        using var client = _factory.ClientFor(_d2);
        using var content = new StringContent(json.Replace("0", _p.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/api/EmergencyAccess", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("errors");
        Assert.Contains(field, errors.EnumerateObject().Select(e => e.Name));
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(0, await AuditedAsync(_p, "EmergencyAccess.Granted"));
        Assert.Equal(EmptyForbidden, await GetAsync(_d2, $"/api/MedicalRecord/{_r}"));
    }

    [Theory]
    [InlineData("Other", "          ", "With the reason Other, describe it in 10 to 200 characters other than spaces")]
    [InlineData("Other", null, "With the reason Other, describe it in 10 to 200 characters other than spaces")]
    [InlineData("UrgentConsultation", "A description of a listed reason", "A description is given only with the reason Other")]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.2")]
    public async Task Grant_InvalidDescription_Returns400WithTheRule_StoresNothing(string reason, string? reasonText, string detail)
    {
        using var response = await GrantResponseAsync(_d2, new { patientId = _p, reason, reasonText });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.BadRequest, detail);
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.DoesNotContain("EmergencyAccess.Granted", (await _data.AuditActionsAsync("Patient", _p)));
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.2")]
    public async Task Grant_OtherDescriptionOf500CharactersInAll_IsAccepted()
    {
        // 20 characters other than spaces, padded with spaces to the total limit (Q-171, design answer 5).
        using var response = await GrantResponseAsync(_d2, new { patientId = _p, reason = "Other", reasonText = new string('x', 20).PadRight(500) });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await _data.EmergencyGrantCountInDbAsync(_p)); // rule 5
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.2")]
    public async Task Grant_OtherDescriptionOf501CharactersInAll_Returns400NamingTheField_StoresNothing()
    {
        using var response = await GrantResponseAsync(_d2, new { patientId = _p, reason = "Other", reasonText = new string('x', 20).PadRight(501) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("errors");
        Assert.Equal(new[] { "ReasonText" }, errors.EnumerateObject().Select(e => e.Name).ToArray());
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(0, await AuditedAsync(_p, "EmergencyAccess.Granted"));
    }

    [Fact]
    [Trait("Risk", "R-154")]
    [Trait("Scenario", "F-21.7")]
    public async Task Grant_AsAdminOrPatient_Returns403Empty_StoresNothing()
    {
        using var admin = await GrantResponseAsync(_data.AdminUser, new { patientId = _p, reason = "UrgentConsultation" });
        using var patient = await GrantResponseAsync(_patient, new { patientId = _p, reason = "UrgentConsultation" });

        Assert.Equal(EmptyForbidden, (admin.StatusCode, await admin.Content.ReadAsStringAsync()));
        Assert.Equal(EmptyForbidden, (patient.StatusCode, await patient.Content.ReadAsStringAsync()));
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(0, await AuditedAsync(_p, "EmergencyAccess.Granted"));
    }

    [Theory]
    [InlineData("Doctor", "This account is not linked to a doctor profile")]
    [InlineData("Nurse", "This account is not linked to a nurse profile")]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.7")]
    public async Task Grant_UnlinkedDoctorOrNurse_Returns403WithTheReason_StoresNothing(string role, string detail)
    {
        var unlinked = TestUser.Create("unlinked", role);

        using var response = await GrantResponseAsync(unlinked, new { patientId = _p, reason = "UrgentConsultation" });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, detail);
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(0, await AuditedAsync(_p, "EmergencyAccess.Granted"));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.1")]
    public async Task Grant_NurseWithoutADepartment_ReadsAfterwards()
    {
        var (nurse, _) = await _data.LinkedNurseAsync(null);
        Assert.Equal(EmptyForbidden, await GetAsync(nurse, $"/api/MedicalRecord/{_r}")); // no team at all (Q-140 4)

        await _data.GrantEmergencyAccessAsync(nurse, _p, "PatientUnconscious");

        var read = await GetAsync(nurse, $"/api/MedicalRecord/{_r2}");
        Assert.Equal((HttpStatusCode.OK, DraftDiagnosis), (read.Status, JsonDocument.Parse(read.Body).RootElement.GetProperty("diagnosis").GetString()));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.7")]
    public async Task Grant_InTeamArchivedUnknownOrHeldAlready_IsRefusedWithTheReason_StoresNothing()
    {
        var (_, archived) = await _data.LinkedPatientAsync();
        using (var admin = _data.Admin)
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/Patient/{archived}")).StatusCode);
        await _data.GrantEmergencyAccessAsync(_d2, _p);

        using var inTeam = await GrantResponseAsync(_d1, new { patientId = _p, reason = "UrgentConsultation" });
        using var ofArchived = await GrantResponseAsync(_d2, new { patientId = archived, reason = "UrgentConsultation" });
        using var unknown = await GrantResponseAsync(_d2, new { patientId = TestData.MissingId, reason = "UrgentConsultation" });
        using var second = await GrantResponseAsync(_d2, new { patientId = _p, reason = "PatientUnconscious" });

        await ErrorBody.AssertRefusedAsync(inTeam, HttpStatusCode.Conflict, "This patient is already in your care team");
        await ErrorBody.AssertRefusedAsync(ofArchived, HttpStatusCode.Conflict, "The patient is archived.");
        await ErrorBody.AssertRefusedAsync(unknown, HttpStatusCode.NotFound, "Patient with ID 2147483647 not found");
        await ErrorBody.AssertRefusedAsync(second, HttpStatusCode.Conflict, "You already have emergency access to this patient");
        Assert.Equal((1, 0), (await _data.EmergencyGrantCountInDbAsync(_p), await _data.EmergencyGrantCountInDbAsync(archived)));
        // Only the setup's grant is audited (rule 5): it is also the positive control.
        Assert.Equal((1, 0), (await AuditedAsync(_p, "EmergencyAccess.Granted"), await AuditedAsync(archived, "EmergencyAccess.Granted")));
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Risk", "R-154")]
    [Trait("Scenario", "F-21.3")]
    [Trait("Scenario", "F-21.10")]
    public async Task EmergencyReads_EachIsAuditedOnThePatient_WithIdsOnly_NeverTheContent()
    {
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(_d2, _p, "PatientUnconscious");
        var before = (await _data.AuditEntriesAsync("Patient", _p)).Select(e => e.GetProperty("id").GetInt64()).ToHashSet();

        var list = await GetAsync(_d2, $"/api/MedicalRecord?patientId={_p}");
        var byId = await GetAsync(_d2, $"/api/MedicalRecord/{_r2}");
        var history = await GetAsync(_d2, $"/api/MedicalRecord/{_r2}/history");
        var corrections = await GetAsync(_d2, $"/api/MedicalRecord/correction-requests?patientId={_p}");

        // Positive control (rule 4): the content the audit must not hold was returned to the holder.
        Assert.Contains("Synthetic correction request", corrections.Body, StringComparison.Ordinal);
        Assert.Contains(DraftDiagnosis, list.Body, StringComparison.Ordinal);
        Assert.Contains(DraftDiagnosis, byId.Body, StringComparison.Ordinal);
        Assert.Contains(DraftDiagnosis, history.Body, StringComparison.Ordinal);
        var added = (await _data.AuditEntriesAsync("Patient", _p)).Where(e => !before.Contains(e.GetProperty("id").GetInt64())).ToArray();
        // Newest first: the exact entries an administrator reads, an allowlist of fields (rule 4, Q-172).
        Assert.Equal(new[]
        {
            ("EmergencyAccess.Read", _d2.Subject, $$"""{"GrantId":{{grantId}},"Read":"CorrectionRequests","RecordId":null}"""),
            ("EmergencyAccess.Read", _d2.Subject, $$"""{"GrantId":{{grantId}},"Read":"History","RecordId":{{_r2}}}"""),
            ("EmergencyAccess.Read", _d2.Subject, $$"""{"GrantId":{{grantId}},"Read":"Record","RecordId":{{_r2}}}"""),
            ("EmergencyAccess.Read", _d2.Subject, $$"""{"GrantId":{{grantId}},"Read":"List","RecordId":null}""")
        }, added.Select(e => (e.GetProperty("action").GetString()!, e.GetProperty("userId").GetString()!, e.GetProperty("details").GetString()!)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.10")]
    public async Task Grant_IsAuditedOnThePatient_WithTheReasonAndTheEnd()
    {
        var (grantId, endsAt) = await _data.GrantEmergencyAccessAsync(_d2, _p, "Other", "Called in by the night registrar");

        var entry = (await _data.AuditEntriesAsync("Patient", _p)).Single(e => e.GetProperty("action").GetString() == "EmergencyAccess.Granted");

        Assert.Equal(_d2.Subject, entry.GetProperty("userId").GetString());
        using var details = JsonDocument.Parse(entry.GetProperty("details").GetString()!);
        Assert.Equal((grantId, "Other", "Called in by the night registrar", endsAt),
            (details.RootElement.GetProperty("GrantId").GetInt32(), details.RootElement.GetProperty("Reason").GetString(),
             details.RootElement.GetProperty("ReasonText").GetString(), details.RootElement.GetProperty("EndsAt").GetDateTime().ToUniversalTime()));
        Assert.Equal(new[] { "GrantId", "Reason", "ReasonText", "EndsAt" }, details.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.10")]
    public async Task AuditLog_AdminFiltersEmergencyEntriesByPatientAndAction()
    {
        var (_, q) = await _data.LinkedPatientAsync();
        var (forP, _) = await _data.GrantEmergencyAccessAsync(_d2, _p);
        var (forQ, _) = await _data.GrantEmergencyAccessAsync(_d2, q);
        using var admin = _data.Admin;

        async Task<int[]> GrantIdsAsync(int patient) =>
            (await admin.GetFromJsonAsync<JsonElement>($"/api/AuditLog?action=EmergencyAccess.Granted&entityType=Patient&entityId={patient}", TestData.Json))
                .EnumerateArray().Select(e => JsonDocument.Parse(e.GetProperty("details").GetString()!).RootElement.GetProperty("GrantId").GetInt32()).ToArray();

        Assert.Equal(new[] { forP }, await GrantIdsAsync(_p));
        Assert.Equal(new[] { forQ }, await GrantIdsAsync(q));
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.3")]
    public async Task TeamRead_IsNotAuditedAsEmergency()
    {
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        int Reads(JsonElement[] entries) => entries.Count(e => e.GetProperty("action").GetString() == "EmergencyAccess.Read");
        var before = Reads(await _data.AuditEntriesAsync("Patient", _p));

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d1, $"/api/MedicalRecord/{_r2}")).Status);
        Assert.Equal(before, Reads(await _data.AuditEntriesAsync("Patient", _p)));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d2, $"/api/MedicalRecord/{_r2}")).Status);
        Assert.Equal(before + 1, Reads(await _data.AuditEntriesAsync("Patient", _p))); // control: the holder's read is counted
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.6")]
    public async Task EndEmergencyAccess_ByHolder_NextReadIsEmpty403_Audited()
    {
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(_d2, _p);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d2, $"/api/MedicalRecord/{_r}")).Status); // rule 18

        var ended = await PostAsync(_d2, $"/api/EmergencyAccess/{grantId}/end");

        Assert.Equal((HttpStatusCode.NoContent, ""), ended);
        Assert.Equal(EmptyForbidden, await GetAsync(_d2, $"/api/MedicalRecord/{_r}"));
        var entry = (await _data.AuditEntriesAsync("Patient", _p)).First(e => e.GetProperty("action").GetString() == "EmergencyAccess.Ended");
        Assert.Equal((_d2.Subject, $$"""{"GrantId":{{grantId}},"EndedByAdmin":false}"""),
            (entry.GetProperty("userId").GetString(), entry.GetProperty("details").GetString()));
        await ErrorBody.AssertRefusedAsync(await EndResponseAsync(_d2, grantId), HttpStatusCode.Conflict, "This emergency access has already ended");
        Assert.Equal(1, await AuditedAsync(_p, "EmergencyAccess.Ended")); // the second end audits nothing (rule 5)
        await _data.GrantEmergencyAccessAsync(_d2, _p); // their own end blocks nothing (Q-215); asserts 201
    }

    private async Task<HttpResponseMessage> EndResponseAsync(TestUser caller, int grantId)
    {
        using var client = _factory.ClientFor(caller);
        return await client.PostAsync($"/api/EmergencyAccess/{grantId}/end", null);
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task EndEmergencyAccess_ByAdmin_NextReadIsEmpty403_AuditedWithTheAdmin()
    {
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(_d2, _p);

        var ended = await PostAsync(_data.AdminUser, $"/api/EmergencyAccess/{grantId}/end");

        Assert.Equal((HttpStatusCode.NoContent, ""), ended);
        Assert.Equal(EmptyForbidden, await GetAsync(_d2, $"/api/MedicalRecord/{_r}"));
        var entry = (await _data.AuditEntriesAsync("Patient", _p)).First(e => e.GetProperty("action").GetString() == "EmergencyAccess.Ended");
        Assert.Equal((_data.AdminUser.Subject, $$"""{"GrantId":{{grantId}},"EndedByAdmin":true}"""),
            (entry.GetProperty("userId").GetString(), entry.GetProperty("details").GetString()));
    }

    [Theory]
    [InlineData("Doctor")] // NurseId IS NULL on both sides
    [InlineData("Nurse")] // DoctorId IS NULL on both sides
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AdminEndedIt_ProfileOnANewAccount_Returns409_AColleagueIsAccepted(string role)
    {
        var (holder, profileId) = role == "Doctor" ? await _data.LinkedDoctorAsync(_y) : await _data.LinkedNurseAsync(_y);
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(holder, _p);
        Assert.Equal((HttpStatusCode.NoContent, ""), await PostAsync(_data.AdminUser, $"/api/EmergencyAccess/{grantId}/end")); // rule 18
        var successor = role == "Doctor" ? TestUser.Doctor() : TestUser.Nurse();
        await (role == "Doctor" ? _data.LinkDoctorInDatabaseAsync(successor, profileId) : _data.LinkNurseInDatabaseAsync(successor, profileId));

        using var refused = await GrantResponseAsync(successor, new { patientId = _p, reason = "UrgentConsultation" });

        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Conflict, AdminEnded);
        Assert.Equal(1, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(1, await AuditedAsync(_p, "EmergencyAccess.Granted"));
        await _data.GrantEmergencyAccessAsync(role == "Doctor" ? _d2 : _ny, _p); // a colleague is not blocked; asserts 201
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_EndedByAnUnknownPerson_Returns409_StoresNothing()
    {
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(_d2, _p);
        Assert.Equal((HttpStatusCode.NoContent, ""), await PostAsync(_data.AdminUser, $"/api/EmergencyAccess/{grantId}/end")); // rule 18
        using (var scope = _factory.Services.CreateScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>().EmergencyAccessGrants
                .Where(g => g.Id == grantId && g.EndedEarlyAt != null)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.EndedBy, (string?)null)));

        using var refused = await GrantResponseAsync(_d2, new { patientId = _p, reason = "UrgentConsultation" });

        // In plain SQL, NULL <> 'subject' is not true; the null must still count as "not the holder".
        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Conflict, AdminEnded);
        Assert.Equal(1, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(1, await AuditedAsync(_p, "EmergencyAccess.Granted"));
    }

    [Fact]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.6")]
    public async Task EndEmergencyAccess_ByOtherStaffPatientOrUnknownId_SameEmpty403_AccessStays()
    {
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(_d2, _p);

        Assert.Equal(EmptyForbidden, await PostAsync(_d3, $"/api/EmergencyAccess/{grantId}/end"));
        Assert.Equal(EmptyForbidden, await PostAsync(_ny, $"/api/EmergencyAccess/{grantId}/end"));
        Assert.Equal(EmptyForbidden, await PostAsync(_patient, $"/api/EmergencyAccess/{grantId}/end"));
        Assert.Equal(EmptyForbidden, await PostAsync(_d2, $"/api/EmergencyAccess/{TestData.MissingId}/end"));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d2, $"/api/MedicalRecord/{_r}")).Status);
        Assert.DoesNotContain("EmergencyAccess.Ended", await _data.AuditActionsAsync("Patient", _p));
    }

    [Fact]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.9")]
    public async Task EmergencyAccessStatus_ShowsOnlyTheCallersOwnAccess()
    {
        var (grantId, endsAt) = await _data.GrantEmergencyAccessAsync(_d2, _p);

        var holder = JsonDocument.Parse((await GetAsync(_d2, $"/api/EmergencyAccess/patient/{_p}")).Body).RootElement;

        Assert.Equal(("Emergency", grantId, endsAt), (holder.GetProperty("access").GetString(), holder.GetProperty("grantId").GetInt32(),
            holder.GetProperty("endsAt").GetDateTime().ToUniversalTime()));
        Assert.Equal((HttpStatusCode.OK, """{"access":"None","grantId":null,"endsAt":null}"""), await GetAsync(_d3, $"/api/EmergencyAccess/patient/{_p}"));
        Assert.Equal((HttpStatusCode.OK, """{"access":"CareTeam","grantId":null,"endsAt":null}"""), await GetAsync(_d1, $"/api/EmergencyAccess/patient/{_p}"));
        Assert.Equal((HttpStatusCode.OK, """{"access":"None","grantId":null,"endsAt":null}"""),
            await GetAsync(_d2, $"/api/EmergencyAccess/patient/{TestData.MissingId}"));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-21.7")]
    public async Task DeactivatedHolder_NextRead_Returns403AccountDeactivated()
    {
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d2, $"/api/MedicalRecord/{_r}")).Status); // rule 18
        var userId = await _data.ProvisionAsync(_d2);
        using (var admin = _data.Admin)
            (await admin.PutAsJsonAsync($"/api/User/{userId}/status", new { isActive = false }, TestData.Json)).EnsureSuccessStatusCode();

        using var client = _factory.ClientFor(_d2);
        using var response = await client.GetAsync($"/api/MedicalRecord/{_r}");

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, "This account has been deactivated. Contact an administrator.");
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.7")]
    public async Task UnlinkedHolder_NextRead_IsTheEmpty403_LinkedAgain_Reads()
    {
        var (holder, doctorId) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
        await _data.GrantEmergencyAccessAsync(holder, _p);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(holder, $"/api/MedicalRecord/{_r}")).Status); // rule 18

        await _data.LinkAsync(holder); // the administrator removes the doctor link (Q-170, 2026-12-22)
        var unlinked = await GetAsync(holder, $"/api/MedicalRecord/{_r}");
        await _data.LinkAsync(holder, doctorId: doctorId);
        var linkedAgain = await GetAsync(holder, $"/api/MedicalRecord/{_r}");

        Assert.Equal(EmptyForbidden, unlinked);
        Assert.Equal(HttpStatusCode.OK, linkedAgain.Status); // the grant is still within its 24 hours (rule 4)
    }

    // Break exception: the foreign key of the grant (Restrict, in the migration) keeps the doctor, not a line of code; the test guards against it being relaxed (Q-170, 2026-12-22).
    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task DeleteDoctor_WhoHeldAGrant_Returns409_TheDoctorAndTheGrantStay()
    {
        var (holder, doctorId) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(holder, _p);
        Assert.Equal((HttpStatusCode.NoContent, ""), await PostAsync(holder, $"/api/EmergencyAccess/{grantId}/end")); // ended, still kept

        using var admin = _data.Admin;
        using var deleted = await admin.DeleteAsync($"/api/Doctor/{doctorId}");

        await ErrorBody.AssertRefusedAsync(deleted, HttpStatusCode.Conflict, "The record is referenced by other data or violates a uniqueness rule.");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/Doctor/{doctorId}")).StatusCode);
        Assert.Equal(1, await _data.EmergencyGrantCountInDbAsync(_p));
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.8")]
    public async Task Grant_FourthActive_Returns409WithTheReason_StoresNothing()
    {
        var holderUserId = await _data.ProvisionAsync(_d2);
        for (var i = 0; i < 3; i++) await _data.GrantEmergencyAccessAsync(_d2, (await _data.LinkedPatientAsync()).PatientId);

        using var fourth = await GrantResponseAsync(_d2, new { patientId = _p, reason = "UrgentConsultation" });

        await ErrorBody.AssertRefusedAsync(fourth, HttpStatusCode.Conflict, "You already have 3 active emergency accesses");
        Assert.Equal(3, await _data.ActiveEmergencyGrantsInDbAsync(holderUserId, DateTime.UtcNow));
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(0, await AuditedAsync(_p, "EmergencyAccess.Granted"));
    }

    // ---------- Emergency access beside a stay (Q-177, F-22.14) ----------

    /// <summary>The emergency reads audited on P while the holder reads the list, the draft and its history, with the answers.</summary>
    private async Task<string> ReadsAsync(TestUser caller)
    {
        var before = await AuditedAsync(_p, "EmergencyAccess.Read");
        var list = await GetAsync(caller, $"/api/MedicalRecord?patientId={_p}");
        var draft = await GetAsync(caller, $"/api/MedicalRecord/{_r2}");
        var history = await GetAsync(caller, $"/api/MedicalRecord/{_r2}/history");
        var status = await GetAsync(caller, $"/api/EmergencyAccess/patient/{_p}");
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.OK }, new[] { list.Status, status.Status });
        return $"listed {string.Join(",", Ids(list.Body))}; draft {(int)draft.Status}; history {(int)history.Status}; "
            + $"access {JsonDocument.Parse(status.Body).RootElement.GetProperty("access").GetString()}; "
            + $"audited {await AuditedAsync(_p, "EmergencyAccess.Read") - before}";
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-157")]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-22.14")]
    public async Task Holder_AdmitsThePatient_ReadsAsTeam_NotAuditedAsEmergency_StillCountsTowardThree()
    {
        var holderUserId = await _data.ProvisionAsync(_d2);
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        for (var i = 0; i < 2; i++) await _data.GrantEmergencyAccessAsync(_d2, await _data.CreatePatientAsync());
        // Control (rule 4): before the admission each of the three reads is audited as an emergency read.
        Assert.Equal($"listed {_r2},{_r}; draft 200; history 200; access Emergency; audited 3", await ReadsAsync(_d2));

        await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        var asTeam = await ReadsAsync(_d2);
        var emergencyReads = await AuditedAsync(_p, "EmergencyAccess.Read");
        var (writeStatus, written) = await WriteAsync(_d2, "PUT draft");
        var fourthPatient = await _data.CreatePatientAsync();
        using var fourth = await GrantResponseAsync(_d2, new { patientId = fourthPatient, reason = "UrgentConsultation" });

        Assert.Equal($"listed {_r2},{_r}; draft 200; history 200; access CareTeam; audited 0", asTeam);
        // A member of the team writes: the draft's second revision, not audited as an emergency either.
        Assert.Equal(HttpStatusCode.OK, writeStatus);
        var saved = JsonDocument.Parse(written).RootElement;
        Assert.Equal((2, 80), (saved.GetProperty("revision").GetInt32(), saved.GetProperty("pulseBpm").GetInt32()));
        Assert.Equal(emergencyReads, await AuditedAsync(_p, "EmergencyAccess.Read"));
        await ErrorBody.AssertRefusedAsync(fourth, HttpStatusCode.Conflict, "You already have 3 active emergency accesses");
        Assert.Equal(3, await _data.ActiveEmergencyGrantsInDbAsync(holderUserId, DateTime.UtcNow));
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(fourthPatient));
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-151")]
    [Trait("Scenario", "F-22.14")]
    public async Task Holder_AdmissionCancelledWithin24Hours_ReadsOnlyAndAuditedAgain()
    {
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        var stay = await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        Assert.Equal($"listed {_r2},{_r}; draft 200; history 200; access CareTeam; audited 0", await ReadsAsync(_d2)); // rule 18
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(_d2, $"/api/Admission/{stay}/cancel")).Status);

        var reads = await ReadsAsync(_d2);
        var before = await SnapshotAsync();
        var write = await WriteAsync(_d2, "PUT draft");

        Assert.Equal($"listed {_r2},{_r}; draft 200; history 200; access Emergency; audited 3", reads);
        Assert.Equal(EmptyForbidden, write);
        Assert.Equal(before, await SnapshotAsync());
    }

    // Break exception: Q-174 A adds nothing to the patient's view, so no line exists to break; the test fails if a later change shows emergency access to the patient.
    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.9")]
    public async Task Patient_ViewIsUnchangedByEmergencyAccess()
    {
        var listBefore = await GetAsync(_patient, "/api/MedicalRecord");
        var recordBefore = await GetAsync(_patient, $"/api/MedicalRecord/{_r}");
        Assert.Contains($"\"id\":{_r},", listBefore.Body, StringComparison.Ordinal); // control: the patient sees R

        await _data.GrantEmergencyAccessAsync(_d2, _p);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_d2, $"/api/MedicalRecord/{_r}")).Status);

        Assert.Equal(listBefore, await GetAsync(_patient, "/api/MedicalRecord"));
        Assert.Equal(recordBefore, await GetAsync(_patient, $"/api/MedicalRecord/{_r}"));
        Assert.Equal(EmptyForbidden, await GetAsync(_patient, $"/api/EmergencyAccess/patient/{_p}"));
    }
}
