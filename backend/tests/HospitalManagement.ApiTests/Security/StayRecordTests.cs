using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Medical records written on a stay, through the API (BUSINESS_FLOWS F-22.5, F-22.7 … F-22.12; RISK_REGISTER Q-179, Q-186;
/// R-159, R-161): the input checks, what the patient sees, the access of a doctor who moved and the database's own rules. Who
/// may write, save and sign is in StayRecordServiceTests, the races in AdmissionRaceTests. The patient lies in department X
/// under the doctor responsible; the doctor and the nurse of the tests work there too.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class StayRecordTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private TestUser _responsible = null!, _doctor = null!, _nurse = null!, _patient = null!;
    private int _x, _responsibleId, _doctorId, _nurseId, _patientId, _stay;

    public StayRecordTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        _x = await _data.CreateDepartmentAsync();
        (_responsible, _responsibleId) = await _data.LinkedDoctorAsync(_x);
        (_doctor, _doctorId) = await _data.LinkedDoctorAsync(_x);
        (_nurse, _nurseId) = await _data.LinkedNurseAsync(_x);
        (_patient, _patientId) = await _data.LinkedPatientAsync();
        _stay = await _data.AdmitAsync(_responsible, _patientId, _x, _responsibleId);
    }

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(TestUser caller, string method, string path, object? body = null)
    {
        using var client = _factory.ClientFor(caller);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body != null) request.Content = JsonContent.Create(body, options: TestData.Json);
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static int[] Ids(string listBody) =>
        JsonDocument.Parse(listBody).RootElement.EnumerateArray().Select(a => a.GetProperty("id").GetInt32()).ToArray();

    /// <summary>A draft written on the stay; asserts 201, so a refused setup fails here with its reason (rule 18).</summary>
    private async Task<int> DraftAsync(TestUser caller, string? diagnosis = null)
    {
        var (status, body) = await SendAsync(caller, "POST", "/api/MedicalRecord",
            new { patientId = _patientId, admissionId = _stay, diagnosis, pulseBpm = 72 });
        Assert.True(status == HttpStatusCode.Created, $"the draft must be created, got {(int)status}: {body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.7")]
    public async Task CreateRecord_BothSourcesOrNone_Returns400NamingThem_AndCreatesNothing(bool both)
    {
        int? visit = both ? await _data.StartedAppointmentAsync(_patientId, _doctorId) : null;

        var (status, body) = await SendAsync(_doctor, "POST", "/api/MedicalRecord",
            new { patientId = _patientId, appointmentId = visit, admissionId = both ? _stay : (int?)null, notes = "Synthetic note" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        var problem = JsonDocument.Parse(body).RootElement;
        Assert.True(problem.TryGetProperty("errors", out var errors), $"the model validation did not refuse it: {problem}");
        Assert.Equal(new[] { ("AdmissionId", "A medical record needs exactly one source: an appointment or an admission"),
                ("AppointmentId", "A medical record needs exactly one source: an appointment or an admission") },
            errors.EnumerateObject().OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => (e.Name, e.Value[0].GetString()!)).ToArray());
        Assert.Equal(0, await _data.RecordCountInDbAsync(_patientId));
        await DraftAsync(_doctor); // the stay alone (rule 4)
        Assert.Equal(1, await _data.RecordCountInDbAsync(_patientId));
    }

    [Theory]
    [InlineData("doctor", "Only a doctor of the patient's current department can write a record on the admission")]
    [InlineData("doctor with an emergency access", "Only a doctor of the patient's current department can write a record on the admission")]
    [InlineData("nurse", "A nurse can write only records of stays in her department")]
    [Trait("Risk", "R-159")]
    [Trait("Risk", "R-151")]
    [Trait("Scenario", "F-22.7")]
    [Trait("Scenario", "F-22.10")]
    public async Task CreateRecord_ByStaffOfAnotherDepartment_Returns403WithReason_AndCreatesNothing(string who, string reason)
    {
        var other = await _data.CreateDepartmentAsync();
        var caller = who == "nurse" ? (await _data.LinkedNurseAsync(other)).User : (await _data.LinkedDoctorAsync(other)).User;
        if (who.Contains("emergency", StringComparison.Ordinal)) await _data.GrantEmergencyAccessAsync(caller, _patientId);

        var (status, body) = await SendAsync(caller, "POST", "/api/MedicalRecord", new { patientId = _patientId, admissionId = _stay, pulseBpm = 72 });

        Assert.Equal(HttpStatusCode.Forbidden, status);
        ErrorBody.AssertDetail(JsonDocument.Parse(body).RootElement, reason);
        Assert.Equal(0, await _data.RecordCountInDbAsync(_patientId));
        await DraftAsync(_nurse); // the same request in the stay's department (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-159")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectedTransfer_TheDoctorOfADraftFinishesIt_TheNurseWhoStartedItCannot()
    {
        var y = await _data.CreateDepartmentAsync();
        var (wrongDoctor, wrongDoctorId) = await _data.LinkedDoctorAsync(y);
        var (wrongNurse, _) = await _data.LinkedNurseAsync(y);
        await _data.TransferAsync(_doctor, _stay, y, wrongDoctorId);
        var draft = await DraftAsync(wrongNurse);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(wrongNurse, "GET", $"/api/MedicalRecord/{draft}")).Status); // rule 4
        await _data.CorrectTransferAsync(_stay, y);

        var byNurse = await SendAsync(wrongNurse, "PUT", $"/api/MedicalRecord/{draft}", new { revision = 1, pulseBpm = 80 });
        var diagnosed = await SendAsync(wrongDoctor, "PUT", $"/api/MedicalRecord/{draft}", new { revision = 1, diagnosis = "Synthetic diagnosis", pulseBpm = 80 });
        var signedByRight = await SendAsync(_responsible, "POST", $"/api/MedicalRecord/{draft}/sign", new { revision = 2 });
        var another = await SendAsync(wrongDoctor, "POST", "/api/MedicalRecord", new { patientId = _patientId, admissionId = _stay, pulseBpm = 72 });

        Assert.Equal((HttpStatusCode.Forbidden, ""), byNurse);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (diagnosed.Status, signedByRight.Status, another.Status));
        ErrorBody.AssertDetail(JsonDocument.Parse(signedByRight.Body).RootElement, "Only the doctor named on the record can sign it");
        ErrorBody.AssertDetail(JsonDocument.Parse(another.Body).RootElement, "Only a doctor of the patient's current department can write a record on the admission");
        Assert.Equal(1, await _data.RecordCountInDbAsync(_patientId)); // the refused record is not stored (rule 5)
        await _data.SignRecordAsync(wrongDoctor, draft); // asserts 200
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(wrongDoctor, "GET", $"/api/MedicalRecord/{draft}")).Status);
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.7")]
    public async Task LateTransfer_NewDepartmentStartsRecords_TheOldOneDoesNot()
    {
        var y = await _data.CreateDepartmentAsync();
        var (newDoctor, newDoctorId) = await _data.LinkedDoctorAsync(y);
        var patient = await _data.CreatePatientAsync();
        var stay = await _data.DischargedStayAsync(_responsible, patient, _x, _responsibleId);
        await _data.TransferAsync(_doctor, stay, y, newDoctorId, DateTime.UtcNow.AddHours(-2));
        var draft = new { patientId = patient, admissionId = stay, pulseBpm = 72 };

        var byOld = await SendAsync(_responsible, "POST", "/api/MedicalRecord", draft);
        var byNew = await SendAsync(newDoctor, "POST", "/api/MedicalRecord", draft);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Created), (byOld.Status, byNew.Status));
        ErrorBody.AssertDetail(JsonDocument.Parse(byOld.Body).RootElement, "Only a doctor of the patient's current department can write a record on the admission");
        Assert.Equal(1, await _data.RecordCountInDbAsync(patient));
        var id = JsonDocument.Parse(byNew.Body).RootElement.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(_responsible, "GET", $"/api/MedicalRecord/{id}")).Status); // X keeps reading
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectedTransfer_DeletingTheOnlyDraft_EndsTheDoctorsAccess()
    {
        var y = await _data.CreateDepartmentAsync();
        var (wrongDoctor, wrongDoctorId) = await _data.LinkedDoctorAsync(y);
        var right = await DraftAsync(_responsible);
        await _data.TransferAsync(_doctor, _stay, y, wrongDoctorId);
        var own = await DraftAsync(wrongDoctor);
        await _data.CorrectTransferAsync(_stay, y);
        Assert.Equal(new[] { right, own }, Ids((await SendAsync(wrongDoctor, "GET", "/api/MedicalRecord")).Body).Order().ToArray()); // rule 4

        var deleted = await SendAsync(wrongDoctor, "DELETE", $"/api/MedicalRecord/{own}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
        Assert.Equal((HttpStatusCode.OK, "[]"), await SendAsync(wrongDoctor, "GET", "/api/MedicalRecord"));
        Assert.Equal((HttpStatusCode.Forbidden, ""), await SendAsync(wrongDoctor, "GET", $"/api/MedicalRecord/{right}"));
    }

    [Fact]
    [Trait("Risk", "R-159")]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-22.9")]
    [Trait("Scenario", "F-22.10")]
    public async Task DraftFromBeforeATransfer_StaysWithItsDoctorAndDepartment_ANewOneGoesToTheNewDoctor()
    {
        var y = await _data.CreateDepartmentAsync();
        var (newDoctor, newDoctorId) = await _data.LinkedDoctorAsync(y);
        var (newNurse, _) = await _data.LinkedNurseAsync(y);
        var draft = await DraftAsync(_nurse); // of the responsible doctor of X
        await _data.TransferAsync(_doctor, _stay, y, newDoctorId);
        object Save(int revision, string? diagnosis = null) => new { revision, diagnosis, pulseBpm = 80 };

        var byNewNurse = await SendAsync(newNurse, "PUT", $"/api/MedicalRecord/{draft}", Save(1));
        var byOldNurse = await SendAsync(_nurse, "PUT", $"/api/MedicalRecord/{draft}", Save(1));
        var diagnosed = await SendAsync(_responsible, "PUT", $"/api/MedicalRecord/{draft}", Save(2, "Synthetic diagnosis"));
        var signedByNewDoctor = await SendAsync(newDoctor, "POST", $"/api/MedicalRecord/{draft}/sign", new { revision = 3 });
        var startedByOldNurse = await SendAsync(_nurse, "POST", "/api/MedicalRecord", new { patientId = _patientId, admissionId = _stay, pulseBpm = 72 });
        var recordsBefore = await _data.RecordCountInDbAsync(_patientId);
        var second = await DraftAsync(newNurse);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
            (byNewNurse.Status, byOldNurse.Status, diagnosed.Status, signedByNewDoctor.Status, startedByOldNurse.Status));
        ErrorBody.AssertDetail(JsonDocument.Parse(byNewNurse.Body).RootElement, "A nurse can write only records of stays in her department");
        ErrorBody.AssertDetail(JsonDocument.Parse(signedByNewDoctor.Body).RootElement, "Only the doctor named on the record can sign it");
        ErrorBody.AssertDetail(JsonDocument.Parse(startedByOldNurse.Body).RootElement, "A nurse can write only records of stays in her department");
        Assert.Equal(1, recordsBefore); // the refused nurse stored nothing (rule 5)
        // The old save and the diagnosis are the two after the first; the refused nurse and doctor left no revision.
        var stored = JsonDocument.Parse((await SendAsync(_responsible, "GET", $"/api/MedicalRecord/{draft}")).Body).RootElement;
        Assert.Equal((_responsibleId, "Draft", 3), (stored.GetProperty("doctorId").GetInt32(), stored.GetProperty("status").GetString(), stored.GetProperty("revision").GetInt32()));
        var secondStored = JsonDocument.Parse((await SendAsync(newDoctor, "GET", $"/api/MedicalRecord/{second}")).Body).RootElement;
        Assert.Equal(newDoctorId, secondStored.GetProperty("doctorId").GetInt32());
        await _data.SignRecordAsync(_responsible, draft); // asserts 200: the doctor of the record signs, after the transfer
    }

    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.9")]
    [Trait("Scenario", "F-22.12")]
    public async Task NursesDraft_IsHiddenFromThePatient_UntilTheResponsibleDoctorSigns_WithoutTheNurse()
    {
        var id = await DraftAsync(_nurse);

        var listedDraft = await SendAsync(_patient, "GET", "/api/MedicalRecord");
        var draft = await SendAsync(_patient, "GET", $"/api/MedicalRecord/{id}");
        // The nurse edits last, so her name is what the signed record must not carry.
        var diagnosed = await SendAsync(_responsible, "PUT", $"/api/MedicalRecord/{id}", new { revision = 1, diagnosis = "Synthetic diagnosis", pulseBpm = 72 });
        var measured = await SendAsync(_nurse, "PUT", $"/api/MedicalRecord/{id}", new { revision = 2, diagnosis = "Synthetic diagnosis", pulseBpm = 80 });
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (diagnosed.Status, measured.Status)); // rule 18
        await _data.SignRecordAsync(_responsible, id);

        Assert.Equal((HttpStatusCode.OK, "[]"), listedDraft);
        Assert.Equal((HttpStatusCode.Forbidden, ""), draft);
        Assert.Equal(new[] { id }, Ids((await SendAsync(_patient, "GET", "/api/MedicalRecord")).Body));
        var signed = JsonDocument.Parse((await SendAsync(_patient, "GET", $"/api/MedicalRecord/{id}")).Body).RootElement;
        Assert.Equal(("Signed", _responsibleId, _stay, JsonValueKind.Null, 80, JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null),
            (signed.GetProperty("status").GetString(), signed.GetProperty("signedByDoctorId").GetInt32(), signed.GetProperty("admissionId").GetInt32(),
                signed.GetProperty("appointmentId").ValueKind, signed.GetProperty("pulseBpm").GetInt32(),
                signed.GetProperty("lastEditedByNurseId").ValueKind, signed.GetProperty("lastEditedByName").ValueKind,
                signed.GetProperty("lastEditedByRole").ValueKind));
        // Control (rule 4): staff see who edited last.
        var forStaff = JsonDocument.Parse((await SendAsync(_doctor, "GET", $"/api/MedicalRecord/{id}")).Body).RootElement;
        Assert.Equal(_nurseId, forStaff.GetProperty("lastEditedByNurseId").GetInt32());
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.5")]
    [Trait("Scenario", "F-22.9")]
    public async Task DoctorWithADraftOnTheStay_WhoMoved_ReadsAndSigns_WithoutADraftThereIsNoAccess()
    {
        var colleagues = await DraftAsync(_responsible, "Synthetic diagnosis"); // what the access would show
        var deleted = await DraftAsync(_doctor);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(_doctor, "DELETE", $"/api/MedicalRecord/{deleted}")).Status);
        await MoveDoctorAsync(await _data.CreateDepartmentAsync());
        var withoutADraft = await SendAsync(_doctor, "GET", "/api/MedicalRecord");
        await MoveDoctorAsync(_x);
        var own = await DraftAsync(_doctor, "Synthetic diagnosis");
        await MoveDoctorAsync(await _data.CreateDepartmentAsync());

        var listed = await SendAsync(_doctor, "GET", "/api/MedicalRecord");
        var signedOwn = await SendAsync(_doctor, "POST", $"/api/MedicalRecord/{own}/sign", new { revision = 1 });
        var signedColleagues = await SendAsync(_doctor, "POST", $"/api/MedicalRecord/{colleagues}/sign", new { revision = 1 });

        Assert.Equal((HttpStatusCode.OK, "[]"), withoutADraft);
        Assert.Equal(new[] { own, colleagues }, Ids(listed.Body));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden), (signedOwn.Status, signedColleagues.Status));
        ErrorBody.AssertDetail(JsonDocument.Parse(signedColleagues.Body).RootElement, "Only the doctor named on the record can sign it");
        Assert.Equal(new[] { "MedicalRecord.Signed", "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", own));
        Assert.Equal(new[] { "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", colleagues));
    }

    private async Task MoveDoctorAsync(int departmentId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Doctors.Where(d => d.Id == _doctorId).ExecuteUpdateAsync(s => s.SetProperty(d => d.DepartmentId, departmentId)));
    }

    // ---------- The database's own rules ----------

    /// <summary>A draft of the doctor inserted past the service's checks, as two requests at the same moment would.</summary>
    private async Task<int> InsertDraftAsync(int? visit, int? stay, int? department)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "MedicalRecords" ("PatientId", "DoctorId", "AppointmentId", "AdmissionId", "StayDepartmentId", "Status", "CreatedAt")
            VALUES ({_patientId}, {_doctorId}, {visit}, {stay}, {department}, 'Draft', now())
            """);
    }

    [Theory]
    [InlineData("two sources", true, true, true, "CK_MedicalRecords_OneSource")]
    [InlineData("a stay without its department", false, true, false, "CK_MedicalRecords_StayDepartment")]
    [InlineData("a visit with a department", true, false, true, "CK_MedicalRecords_StayDepartment")]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.7")]
    public async Task SourceConstraints_ImpossibleRecordInsertedDirectly_IsRefused(string _, bool visit, bool stay, bool department, string constraint)
    {
        int? visitId = visit ? await _data.StartedAppointmentAsync(_patientId, _doctorId) : null;

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertDraftAsync(visitId, stay ? _stay : null, department ? _x : null));

        Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (refused.SqlState, refused.ConstraintName));
        Assert.Equal(0, await _data.RecordCountInDbAsync(_patientId));
        Assert.Equal(1, await InsertDraftAsync(null, _stay, _x)); // the same statement with one source (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.8")]
    public async Task LiveStayDraftIndex_SecondOpenDraftOfTheDoctorInsertedDirectly_IsRefused()
    {
        await DraftAsync(_responsible); // another doctor's draft does not count
        await DraftAsync(_doctor);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => InsertDraftAsync(null, _stay, _x));

        Assert.Equal((PostgresErrorCodes.UniqueViolation, "IX_MedicalRecords_AdmissionId_DoctorId_LiveDraft"), (refused.SqlState, refused.ConstraintName));
        Assert.Equal(2, await _data.RecordCountInDbAsync(_patientId));
    }

    [Theory]
    [InlineData("signed record")]
    [InlineData("deleted draft")]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.8")]
    public async Task LiveStayDraftIndex_SignedRecordOrDeletedDraft_DoesNotBlockANewDraft(string earlier)
    {
        var id = await DraftAsync(_doctor, "Synthetic diagnosis");
        var arranged = earlier == "signed record"
            ? await SendAsync(_doctor, "POST", $"/api/MedicalRecord/{id}/sign", new { revision = 1 })
            : await SendAsync(_doctor, "DELETE", $"/api/MedicalRecord/{id}");
        Assert.True(arranged.Status is HttpStatusCode.OK or HttpStatusCode.NoContent, $"{earlier}: {arranged}"); // rule 18

        Assert.Equal(1, await InsertDraftAsync(null, _stay, _x));
    }
}
