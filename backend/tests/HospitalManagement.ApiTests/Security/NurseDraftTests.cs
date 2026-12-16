using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Phase C of the medical-records plan over HTTP: vital signs and the nurse's draft (BUSINESS_FLOWS F-19; RISK_REGISTER
/// Q-158 … Q-162; R-122, R-140 … R-144). Each test has its own departments: doctor D and nurse NX work in X, nurse NY in
/// Y. Patient P has a started visit with D in X and one with doctor DY in Y, so both nurses are in P's care team (Q-140),
/// and the department rule, not the team, decides what each may write. Expected texts are literals from the decisions.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class NurseDraftTests : IAsyncLifetime
{
    private const string FieldRule = "A nurse can change only vital signs and notes";
    private const string DepartmentRule = "A nurse can write only records of visits in her department";

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    private TestUser _doctor = null!, _doctorY = null!, _nx = null!, _ny = null!, _patient = null!;
    private int _departmentX, _departmentY, _doctorId, _nxId, _nyId, _patientId, _visitX, _visitY;

    public NurseDraftTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        _departmentX = await _data.CreateDepartmentAsync();
        _departmentY = await _data.CreateDepartmentAsync();
        (_doctor, _doctorId) = await _data.LinkedDoctorAsync(_departmentX);
        int doctorYId;
        (_doctorY, doctorYId) = await _data.LinkedDoctorAsync(_departmentY);
        (_nx, _nxId) = await _data.LinkedNurseAsync(_departmentX);
        (_ny, _nyId) = await _data.LinkedNurseAsync(_departmentY);
        (_patient, _patientId) = await _data.LinkedPatientAsync();
        _visitX = await _data.StartedAppointmentAsync(_patientId, _doctorId);
        _visitY = await _data.StartedAppointmentAsync(_patientId, doctorYId);
    }

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private static object Vitals(int? systolic = 120, int? diastolic = 80, int? pulse = 72, decimal? temperature = 37.2m,
        int? spO2 = 98, decimal? weight = 70.5m) =>
        new { systolicMmHg = systolic, diastolicMmHg = diastolic, pulseBpm = pulse, temperatureC = temperature, spO2Percent = spO2, weightKg = weight };

    private async Task<HttpResponseMessage> PostAsync(TestUser caller, object body)
    {
        using var client = _factory.ClientFor(caller);
        return await client.PostAsJsonAsync("/api/MedicalRecord", body, TestData.Json);
    }

    private async Task<HttpResponseMessage> PutAsync(TestUser caller, int id, object body)
    {
        using var client = _factory.ClientFor(caller);
        return await client.PutAsJsonAsync($"/api/MedicalRecord/{id}", body, TestData.Json);
    }

    private async Task<JsonElement> ReadAsync(TestUser caller, string path)
    {
        using var client = _factory.ClientFor(caller);
        return await client.GetFromJsonAsync<JsonElement>(path, TestData.Json);
    }

    /// <summary>The doctor's draft on the X visit, with a diagnosis and a treatment, at revision 1.</summary>
    private async Task<int> DoctorsDraftAsync(int? visit = null)
    {
        using var response = await PostAsync(_doctor, new
        {
            patientId = _patientId, appointmentId = visit ?? _visitX, diagnosis = "Doctor's diagnosis", treatment = "Doctor's treatment"
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
    }

    /// <summary>What the team sees of a record, its history and its audit trail, to show that a refusal changed nothing.</summary>
    private async Task<string> StateAsync(int id) =>
        (await ReadAsync(_doctor, $"/api/MedicalRecord/{id}")).GetRawText() + "|"
        + (await ReadAsync(_doctor, $"/api/MedicalRecord/{id}/history")).GetRawText() + "|"
        + string.Join(",", await _data.AuditActionsAsync("MedicalRecord", id));

    private async Task<int[]> DraftsOfVisitInDbAsync(int visit)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.MedicalRecords.Where(m => m.AppointmentId == visit && m.DeletedAt == null)
            .Select(m => m.Id).ToArrayAsync();
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-19.1")]
    public async Task CreateRecord_TeamNurseOfTheVisitsDepartment_Returns201_DoctorIsTheAppointmentsDoctor_AuditWithoutValues()
    {
        using var response = await PostAsync(_nx, new
        {
            patientId = _patientId, appointmentId = _visitX, notes = "Measured at arrival",
            systolicMmHg = 120, diastolicMmHg = 80, pulseBpm = 72, temperatureC = 37.2m, spO2Percent = 98, weightKg = 70.5m
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        // Read back by the visit's doctor, another identity (rule 2).
        var stored = await ReadAsync(_doctor, $"/api/MedicalRecord/{id}");
        Assert.Equal((_doctorId, "Draft", 120, 80, 72, 37.2m, 98, 70.5m, JsonValueKind.Null),
            (stored.GetProperty("doctorId").GetInt32(), stored.GetProperty("status").GetString(),
                stored.GetProperty("systolicMmHg").GetInt32(), stored.GetProperty("diastolicMmHg").GetInt32(),
                stored.GetProperty("pulseBpm").GetInt32(), stored.GetProperty("temperatureC").GetDecimal(),
                stored.GetProperty("spO2Percent").GetInt32(), stored.GetProperty("weightKg").GetDecimal(),
                stored.GetProperty("diagnosis").ValueKind));
        var revision = Assert.Single((await ReadAsync(_doctor, $"/api/MedicalRecord/{id}/history")).EnumerateArray());
        Assert.Equal(("Nurse", _nxId, JsonValueKind.Null),
            (revision.GetProperty("editedByRole").GetString(), revision.GetProperty("editedByNurseId").GetInt32(),
                revision.GetProperty("editedByDoctorId").ValueKind));
        var entry = Assert.Single(await _data.AuditEntriesAsync("MedicalRecord", id));
        Assert.Equal("MedicalRecord.Created", entry.GetProperty("action").GetString());
        // Ids only (an allowlist of the payload's members): no vital sign, no text.
        using var details = JsonDocument.Parse(entry.GetProperty("details").GetString()!);
        Assert.Equal(new[] { "PatientId", "DoctorId", "CreatedByNurseId" },
            details.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(_nxId, details.RootElement.GetProperty("CreatedByNurseId").GetInt32());
    }

    [Theory]
    [InlineData("Nurse's diagnosis TEST-C1", "Doctor's treatment")]
    [InlineData(null, "Doctor's treatment")]
    [InlineData("Doctor's diagnosis", "Nurse's treatment TEST-C1")]
    [Trait("Risk", "R-140")]
    [Trait("Risk", "R-141")]
    [Trait("Scenario", "F-19.4")]
    public async Task UpdateRecord_TeamNurseChangesDiagnosisOrTreatment_Returns403WithReason_AndStoresNothing(string? diagnosis, string treatment)
    {
        var id = await DoctorsDraftAsync();
        var before = await StateAsync(id);
        // Positive control (rule 21 c): she is in the team and reads the draft, so a refusal below is not the team's.
        Assert.Equal("Doctor's diagnosis", (await ReadAsync(_nx, $"/api/MedicalRecord/{id}")).GetProperty("diagnosis").GetString());

        using var response = await PutAsync(_nx, id, new { revision = 1, diagnosis, treatment, notes = (string?)null, pulseBpm = 72 });

        // The field rule's own reason: the role and team refusals are empty, the department rule has another text.
        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, FieldRule);
        Assert.Equal(before, await StateAsync(id));
    }

    [Fact]
    [Trait("Risk", "R-140")]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.3")]
    public async Task UpdateRecord_TeamNurseSavesVitalsAndNotes_Returns200_AndHistoryNamesHer()
    {
        var id = await DoctorsDraftAsync();

        using var response = await PutAsync(_nx, id, new
        {
            revision = 1, diagnosis = "Doctor's diagnosis", treatment = "Doctor's treatment", notes = "Nurse's notes",
            pulseBpm = 72, temperatureC = 37.2m
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await ReadAsync(_doctor, $"/api/MedicalRecord/{id}");
        Assert.Equal(("Doctor's diagnosis", "Nurse's notes", 72, 2, "Nurse", _nxId),
            (stored.GetProperty("diagnosis").GetString(), stored.GetProperty("notes").GetString(), stored.GetProperty("pulseBpm").GetInt32(),
                stored.GetProperty("revision").GetInt32(), stored.GetProperty("lastEditedByRole").GetString(),
                stored.GetProperty("lastEditedByNurseId").GetInt32()));
        var history = (await ReadAsync(_doctor, $"/api/MedicalRecord/{id}/history")).EnumerateArray().ToArray();
        Assert.Equal(new[] { "Doctor", "Nurse" }, history.Select(r => r.GetProperty("editedByRole").GetString()).ToArray());
        Assert.Equal(new[] { "Notes", "PulseBpm", "TemperatureC" },
            history[1].GetProperty("changedFields").EnumerateArray().Select(f => f.GetString()).ToArray());
    }

    public static TheoryData<string, int?, int?, int?, decimal?, int?, decimal?> AtTheLimits => new()
    {
        { "lowest", 50, 20, 20, 30.0m, 50, 0.2m },
        { "highest", 300, 200, 300, 45.0m, 100, 500.0m },
        { "diastolic one below the systolic", 121, 120, null, null, null, null },
    };

    [Theory]
    [MemberData(nameof(AtTheLimits))]
    [Trait("Risk", "R-143")]
    [Trait("Risk", "R-119")]
    [Trait("Scenario", "F-19.5")]
    public async Task CreateRecord_VitalAtEachLimit_IsStored(string _, int? systolic, int? diastolic, int? pulse, decimal? temperature,
        int? spO2, decimal? weight)
    {
        using var response = await PostAsync(_nx, new
        {
            patientId = _patientId, appointmentId = _visitX,
            systolicMmHg = systolic, diastolicMmHg = diastolic, pulseBpm = pulse, temperatureC = temperature, spO2Percent = spO2, weightKg = weight
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = await ReadAsync(_doctor, $"/api/MedicalRecord/{(await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32()}");
        Assert.Equal((systolic, diastolic, pulse, temperature, spO2, weight),
            (Int(stored, "systolicMmHg"), Int(stored, "diastolicMmHg"), Int(stored, "pulseBpm"), Dec(stored, "temperatureC"),
                Int(stored, "spO2Percent"), Dec(stored, "weightKg")));
    }

    private static int? Int(JsonElement e, string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : e.GetProperty(name).GetInt32();
    private static decimal? Dec(JsonElement e, string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : e.GetProperty(name).GetDecimal();

    [Theory]
    [InlineData("systolicMmHg", 49, "SystolicMmHg")]
    [InlineData("systolicMmHg", 301, "SystolicMmHg")]
    [InlineData("diastolicMmHg", 19, "DiastolicMmHg")]
    [InlineData("diastolicMmHg", 201, "DiastolicMmHg")]
    [InlineData("pulseBpm", 19, "PulseBpm")]
    [InlineData("pulseBpm", 301, "PulseBpm")]
    [InlineData("temperatureC", 29.9, "TemperatureC")]
    [InlineData("temperatureC", 45.1, "TemperatureC")]
    [InlineData("temperatureC", 98.6, "TemperatureC")] // a temperature in °F (R-143)
    [InlineData("spO2Percent", 49, "SpO2Percent")]
    [InlineData("spO2Percent", 101, "SpO2Percent")]
    [InlineData("weightKg", 0.1, "WeightKg")]
    [InlineData("weightKg", 500.1, "WeightKg")]
    [InlineData("temperatureC", 36.55, "TemperatureC")] // a second decimal is refused, never rounded by numeric(4,1)
    [InlineData("weightKg", 70.25, "WeightKg")]
    [Trait("Risk", "R-143")]
    [Trait("Risk", "R-119")]
    [Trait("Scenario", "F-19.5")]
    public async Task CreateOrUpdate_VitalOutsideItsLimitOrWithTwoDecimals_Returns400NamingTheField_AndStoresNothing(string field,
        double value, string expectedKey)
    {
        var id = await DoctorsDraftAsync();
        var before = await StateAsync(id);
        // The other blood pressure value is sent too, so only the value under test can be wrong.
        var body = new Dictionary<string, object?>
        {
            ["patientId"] = _patientId, ["appointmentId"] = _visitY, ["revision"] = 1,
            ["diagnosis"] = "Doctor's diagnosis", ["treatment"] = "Doctor's treatment",
            ["systolicMmHg"] = field == "diastolicMmHg" ? 250 : null, ["diastolicMmHg"] = field == "systolicMmHg" ? 30 : null,
            [field] = (decimal)value
        };

        using var created = await PostAsync(_ny, body);
        using var saved = await PutAsync(_doctor, id, body);

        // A stored save has no "errors", so the assertion below shows its status instead of a missing key.
        async Task<string> RefusalAsync(HttpResponseMessage response) =>
            $"{response.StatusCode}: " + ((await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).TryGetProperty("errors", out var errors)
                ? string.Join(",", errors.EnumerateObject().Select(e => e.Name))
                : "");
        Assert.Equal(new[] { $"BadRequest: {expectedKey}", $"BadRequest: {expectedKey}" },
            new[] { await RefusalAsync(created), await RefusalAsync(saved) });
        Assert.Equal(before, await StateAsync(id));
        Assert.Empty(await DraftsOfVisitInDbAsync(_visitY));
    }

    [Theory]
    [InlineData(120, null, "DiastolicMmHg", "Blood pressure needs both the systolic and the diastolic value")]
    [InlineData(null, 80, "SystolicMmHg", "Blood pressure needs both the systolic and the diastolic value")]
    [InlineData(120, 120, "DiastolicMmHg", "The diastolic value must be below the systolic value")]
    [InlineData(120, 130, "DiastolicMmHg", "The diastolic value must be below the systolic value")]
    [Trait("Risk", "R-143")]
    [Trait("Scenario", "F-19.5")]
    public async Task CreateRecord_BloodPressureHalfMissingOrDiastolicNotBelowSystolic_Returns400(int? systolic, int? diastolic,
        string expectedKey, string expectedMessage)
    {
        using var response = await PostAsync(_nx, new { patientId = _patientId, appointmentId = _visitX, systolicMmHg = systolic, diastolicMmHg = diastolic });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("errors");
        Assert.Equal(new[] { expectedKey }, errors.EnumerateObject().Select(e => e.Name).ToArray());
        Assert.Equal(new[] { expectedMessage }, errors.GetProperty(expectedKey).EnumerateArray().Select(m => m.GetString()).ToArray());
        Assert.Empty(await DraftsOfVisitInDbAsync(_visitX));
    }

    [Fact]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-19.6")]
    public async Task WriteRecord_TeamNurseOfAnotherDepartment_Returns403WithReason_AndChangesNothing()
    {
        var id = await DoctorsDraftAsync();
        var before = await StateAsync(id);
        // NY is in P's team through the Y visit and reads the X draft (rule 21 c).
        Assert.Equal("Doctor's diagnosis", (await ReadAsync(_ny, $"/api/MedicalRecord/{id}")).GetProperty("diagnosis").GetString());

        using var saved = await PutAsync(_ny, id, new { revision = 1, diagnosis = "Doctor's diagnosis", treatment = "Doctor's treatment", pulseBpm = 72 });
        using var created = await PostAsync(_ny, new { patientId = _patientId, appointmentId = _visitX, pulseBpm = 72 });

        await ErrorBody.AssertRefusedAsync(saved, HttpStatusCode.Forbidden, DepartmentRule);
        await ErrorBody.AssertRefusedAsync(created, HttpStatusCode.Forbidden, DepartmentRule);
        Assert.Equal(before, await StateAsync(id));
        Assert.Equal(new[] { id }, await DraftsOfVisitInDbAsync(_visitX));
        // Positive control (rule 4): her own department's visit takes her draft.
        using var own = await PostAsync(_ny, new { patientId = _patientId, appointmentId = _visitY, pulseBpm = 72 });
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
    }

    [Fact]
    [Trait("Risk", "R-144")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-19.6")]
    public async Task Assignment_LetsTheNurseWriteTheAssignedDepartmentsDraft_AndEndingItEarlyStopsIt()
    {
        var id = await DoctorsDraftAsync();
        using var admin = _data.Admin;
        using var assigned = await admin.PostAsJsonAsync($"/api/Nurse/{_nyId}/assignment",
            new { departmentId = _departmentX, endsAt = DateTimeOffset.UtcNow.AddHours(2) }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);

        using var whileAssigned = await PutAsync(_ny, id, new { revision = 1, diagnosis = "Doctor's diagnosis", treatment = "Doctor's treatment", pulseBpm = 72 });
        using var ended = await admin.DeleteAsync($"/api/Nurse/{_nyId}/assignment");
        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        using var afterEnd = await PutAsync(_ny, id, new { revision = 2, diagnosis = "Doctor's diagnosis", treatment = "Doctor's treatment", pulseBpm = 73 });

        Assert.Equal(HttpStatusCode.OK, whileAssigned.StatusCode);
        // Still in the team through the Y visit, so the department rule answers, not the team.
        await ErrorBody.AssertRefusedAsync(afterEnd, HttpStatusCode.Forbidden, DepartmentRule);
        Assert.Equal(72, (await ReadAsync(_doctor, $"/api/MedicalRecord/{id}")).GetProperty("pulseBpm").GetInt32());
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-010")]
    [Trait("Scenario", "F-19.1")]
    public async Task CreateRecord_UnlinkedNurse_Returns403WithReason_AndCreatesNothing()
    {
        var unlinked = TestUser.Nurse();

        using var response = await PostAsync(unlinked, new { patientId = _patientId, appointmentId = _visitX, pulseBpm = 72 });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden, "This account is not linked to a nurse profile");
        Assert.Empty(await DraftsOfVisitInDbAsync(_visitX));
    }

    // Break exception: the service check (B-0502) and the database index (B-0505, B-0507) each refuse the second draft with this answer on their own, so no single find/replace break turns this end-to-end test green.
    [Fact]
    [Trait("Risk", "R-122")]
    [Trait("Scenario", "F-19.2")]
    public async Task CreateRecord_SecondDraftForTheVisit_Returns409WithReason_AndOneDraftStays()
    {
        var first = await DoctorsDraftAsync();

        using var response = await PostAsync(_nx, new { patientId = _patientId, appointmentId = _visitX, pulseBpm = 72 });

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "This visit already has a draft medical record");
        Assert.Equal(new[] { first }, await DraftsOfVisitInDbAsync(_visitX));
    }

    /// <summary>Inserts a draft of the X visit past the service's check, as two requests at the same moment would.</summary>
    private async Task<int> InsertDraftDirectlyAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "MedicalRecords" ("PatientId", "DoctorId", "AppointmentId", "Status", "CreatedAt")
            VALUES ({_patientId}, {_doctorId}, {_visitX}, 'Draft', now())
            """);
    }

    [Fact]
    [Trait("Risk", "R-122")]
    [Trait("Scenario", "F-19.2")]
    public async Task LiveDraftIndex_SecondLiveDraftInsertedDirectly_IsRefusedByTheDatabase()
    {
        var id = await DoctorsDraftAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(InsertDraftDirectlyAsync);

        Assert.Equal(("23505", "IX_MedicalRecords_AppointmentId_LiveDraft"), (refused.SqlState, refused.ConstraintName));
        Assert.Equal(new[] { id }, await DraftsOfVisitInDbAsync(_visitX));
    }

    [Theory]
    [InlineData("signed record")]
    [InlineData("deleted draft")]
    [Trait("Risk", "R-122")]
    [Trait("Scenario", "F-19.2")]
    public async Task LiveDraftIndex_SignedRecordOrDeletedDraftOfTheVisit_DoesNotBlockANewDraft(string earlier)
    {
        var id = await DoctorsDraftAsync();
        using var doctor = _factory.ClientFor(_doctor);
        using var arranged = earlier == "signed record"
            ? await doctor.PostAsJsonAsync($"/api/MedicalRecord/{id}/sign", new { revision = 1 }, TestData.Json)
            : await doctor.DeleteAsync($"/api/MedicalRecord/{id}");
        Assert.True(arranged.IsSuccessStatusCode, $"{earlier}: {arranged.StatusCode}"); // rule 18

        Assert.Equal(1, await InsertDraftDirectlyAsync());
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.10")]
    public async Task Revision_WithBothEditorsOrNeither_IsRefusedByTheDatabase()
    {
        var id = await DoctorsDraftAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();

        var both = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO "MedicalRecordRevisions" ("MedicalRecordId", "Revision", "ChangedFields", "EditedByDoctorId", "EditedByNurseId", "EditedAt")
            VALUES ({id}, 2, '', {_doctorId}, {_nxId}, now())
            """));
        var neither = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
            INSERT INTO "MedicalRecordRevisions" ("MedicalRecordId", "Revision", "ChangedFields", "EditedAt")
            VALUES ({id}, 2, '', now())
            """));

        Assert.Equal(new[] { ("23514", "CK_MedicalRecordRevisions_OneEditor"), ("23514", "CK_MedicalRecordRevisions_OneEditor") },
            new[] { both, neither }.Select(e => (e.SqlState, e.ConstraintName ?? "")).ToArray());
        // Positive control (rule 4): one editor is accepted.
        Assert.Equal(1, await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "MedicalRecordRevisions" ("MedicalRecordId", "Revision", "ChangedFields", "EditedByNurseId", "EditedAt")
            VALUES ({id}, 2, '', {_nxId}, now())
            """));
    }

    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Scenario", "F-19.8")]
    public async Task Patient_ReadsOwnSignedRecord_SeesVitals_NurseNotNamed()
    {
        var id = await DoctorsDraftAsync();
        using (var saved = await PutAsync(_nx, id, new { revision = 1, diagnosis = "Doctor's diagnosis", treatment = "Doctor's treatment", pulseBpm = 72, temperatureC = 37.2m }))
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await _data.SignRecordAsync(_doctor, id);

        var byId = await ReadAsync(_patient, $"/api/MedicalRecord/{id}");
        var listed = Assert.Single((await ReadAsync(_patient, "/api/MedicalRecord")).EnumerateArray());

        static (int, decimal, JsonValueKind, JsonValueKind, JsonValueKind) Seen(JsonElement r) =>
            (r.GetProperty("pulseBpm").GetInt32(), r.GetProperty("temperatureC").GetDecimal(), r.GetProperty("lastEditedByNurseId").ValueKind,
                r.GetProperty("lastEditedByName").ValueKind, r.GetProperty("lastEditedByRole").ValueKind);
        var nothingOfTheNurse = (72, 37.2m, JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null);
        Assert.Equal(new[] { nothingOfTheNurse, nothingOfTheNurse }, new[] { Seen(byId), Seen(listed) });
        // Positive control (rule 4): staff read the nurse's name on the same record.
        Assert.Equal("Nurse", (await ReadAsync(_doctor, $"/api/MedicalRecord/{id}")).GetProperty("lastEditedByRole").GetString());
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-19.7")]
    public async Task DeleteRecord_NurseWhoStartedTheDraft_Returns204_AnotherNurseGets403WithReason()
    {
        using var created = await PostAsync(_nx, new { patientId = _patientId, appointmentId = _visitX, pulseBpm = 72 });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var (otherNurse, _) = await _data.LinkedNurseAsync(_departmentX);

        using var client = _factory.ClientFor(otherNurse);
        using var refused = await client.DeleteAsync($"/api/MedicalRecord/{id}");
        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Forbidden,
            "Only the nurse who started the draft or the record's doctor can delete it");
        Assert.Equal(new[] { id }, await DraftsOfVisitInDbAsync(_visitX));

        using var nurse = _factory.ClientFor(_nx);
        using var deleted = await nurse.DeleteAsync($"/api/MedicalRecord/{id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await DraftsOfVisitInDbAsync(_visitX));
        Assert.Equal(new[] { "MedicalRecord.DraftDeleted", "MedicalRecord.Created" }, await _data.AuditActionsAsync("MedicalRecord", id));
    }
}
