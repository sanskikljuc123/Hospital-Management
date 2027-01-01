using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.Extensions.Time.Testing;
using Services.CareTeamService;
using Services.Common;
using Services.MedicalRecordService;

namespace HospitalManagement.UnitTests.MedicalRecords;

/// <summary>
/// Phase C of the medical-records plan: vital signs and the nurse's draft (BUSINESS_FLOWS F-19; RISK_REGISTER Q-158 …
/// Q-162; R-122, R-140 … R-144). The nurse works in department X (<see cref="_departmentX"/>); department Y is another one.
/// Expected texts are literals from the decisions, never the service's constants (assertion rule 2).
/// </summary>
public sealed class NurseDraftServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private const string FieldRule = "A nurse can change only vital signs and notes";
    private const string DepartmentRule = "A nurse can write only records of visits in her department";
    private const string VisitHasDraft = "This visit already has a draft medical record";
    private const string DeleteRule = "Only the nurse who started the draft or the record's doctor can delete it";

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new() { UserName = "nurse.one" };
    private readonly MedicalRecordService _service;
    private readonly int _patientId, _doctorId, _otherDoctorId, _nurseId, _otherNurseId, _departmentX, _departmentY;

    public NurseDraftServiceTests()
    {
        var service = _db.AddService();
        _patientId = _db.AddPatient(service.Id).Id;
        _doctorId = _db.AddDoctor("Visit").Id;
        _otherDoctorId = _db.AddDoctor("Colleague").Id;
        var x = new Department { Name = "Department X" };
        var y = new Department { Name = "Department Y" };
        _db.Departments.AddRange(x, y);
        _db.SaveChanges();
        (_departmentX, _departmentY) = (x.Id, y.Id);
        var nurse = new Nurse { FirstName = "Test", LastName = "Nurse", DepartmentId = x.Id };
        var otherNurse = new Nurse { FirstName = "Other", LastName = "Nurse", DepartmentId = x.Id };
        _db.Nurses.AddRange(nurse, otherNurse);
        _db.SaveChanges();
        (_nurseId, _otherNurseId) = (nurse.Id, otherNurse.Id);
        _caller.As(Roles.Nurse);
        _service = new MedicalRecordService(_db, _audit, _caller, new FakeTimeProvider(Now));
    }

    public void Dispose() => _db.Dispose();

    private RecordEditor Nurse => RecordEditor.Nurse(_nurseId, new[] { _departmentX });
    private RecordEditor OtherNurse => RecordEditor.Nurse(_otherNurseId, new[] { _departmentX });
    private RecordEditor Doctor => RecordEditor.Doctor(_doctorId);

    /// <summary>A visit with the visit's doctor that started an hour ago, in the given department (X by default).</summary>
    private int Visit(int? departmentId = -1, AppointmentStatus status = AppointmentStatus.Confirmed, double startsInHours = -1)
    {
        var appointment = new Appointment
        {
            PatientId = _patientId, DoctorId = _doctorId, DepartmentId = departmentId == -1 ? _departmentX : departmentId,
            ScheduledAt = Now.UtcDateTime.AddHours(startsInHours), Status = status
        };
        _db.Appointments.Add(appointment);
        _db.SaveChanges();
        return appointment.Id;
    }

    private static MedicalRecordCreateDto NewDraft(int patientId, int visit, string? notes = "Measured at arrival") => new()
    {
        PatientId = patientId, AppointmentId = visit, Notes = notes,
        SystolicMmHg = 120, DiastolicMmHg = 80, PulseBpm = 72, TemperatureC = 37.2m, SpO2Percent = 98, WeightKg = 70.5m
    };

    /// <summary>A draft the visit's doctor wrote with a diagnosis and a treatment, at revision 1.</summary>
    private async Task<int> DoctorsDraftAsync(int? visit = null)
    {
        var result = await _service.CreateAsync(new MedicalRecordCreateDto
        {
            PatientId = _patientId, AppointmentId = visit ?? Visit(), Diagnosis = "Doctor's diagnosis", Treatment = "Doctor's treatment"
        }, Doctor);
        Assert.True(result.Success, result.Error);
        return result.Value!.Id;
    }

    /// <summary>A save that repeats the doctor's texts and changes what is given.</summary>
    private static MedicalRecordUpdateDto Save(int revision, string? diagnosis = "Doctor's diagnosis",
        string? treatment = "Doctor's treatment", string? notes = null, int? pulse = null, decimal? temperature = null) => new()
        {
            Revision = revision, Diagnosis = diagnosis, Treatment = treatment, Notes = notes, PulseBpm = pulse, TemperatureC = temperature
        };

    /// <summary>The stored record, its revisions and the audit actions, to show that a refusal changed nothing.</summary>
    private (string?, string?, string?, int?, int, string) Stored(int id)
    {
        var record = _db.MedicalRecords.Single(m => m.Id == id);
        _db.Entry(record).Reload();
        return (record.Diagnosis, record.Treatment, record.Notes, record.PulseBpm,
            _db.MedicalRecordRevisions.Count(r => r.MedicalRecordId == id), string.Join(", ", _audit.Actions));
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.1")]
    public async Task Create_ByNurseOfTheVisitsDepartment_RecordDoctorIsTheAppointmentsDoctor_RevisionOneNamesTheNurse()
    {
        var result = await _service.CreateAsync(NewDraft(_patientId, Visit()), Nurse);

        Assert.True(result.Success, result.Error);
        var record = _db.MedicalRecords.Single();
        Assert.Equal((_doctorId, MedicalRecordStatus.Draft, 120, 80, 72, 37.2m, 98, 70.5m, "Measured at arrival"),
            (record.DoctorId, record.Status, record.SystolicMmHg, record.DiastolicMmHg, record.PulseBpm, record.TemperatureC,
                record.SpO2Percent, record.WeightKg, record.Notes));
        var revision = Assert.Single(_db.MedicalRecordRevisions);
        Assert.Equal((1, (int?)null, (int?)_nurseId, 72, 37.2m, "nurse.one"),
            (revision.Revision, revision.EditedByDoctorId, revision.EditedByNurseId, revision.PulseBpm, revision.TemperatureC,
                revision.EditedByUserName));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.MedicalRecordCreated, $"{{\"PatientId\":{_patientId},\"DoctorId\":{_doctorId},\"CreatedByNurseId\":{_nurseId}}}"),
            (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData("another department")]
    [InlineData("no department")]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-19.6")]
    public async Task Create_ByNurse_VisitOfAnotherDepartmentOrWithoutDepartment_IsForbiddenWithReason_AndStoresNothing(string visitKind)
    {
        var visit = Visit(visitKind == "another department" ? _departmentY : null);

        var result = await _service.CreateAsync(NewDraft(_patientId, visit), Nurse);

        Assert.Equal((ResultStatus.Forbidden, DepartmentRule), (result.Status, result.Error));
        Assert.Empty(_db.MedicalRecords);
        Assert.Empty(_audit.Entries);
        // Positive control (rule 4): the same nurse and request in her own department's visit is stored.
        Assert.True((await _service.CreateAsync(NewDraft(_patientId, Visit()), Nurse)).Success, "own department's visit");
        Assert.Single(_db.MedicalRecords);
    }

    [Fact]
    [Trait("Risk", "R-144")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-19.6")]
    public async Task Create_ByNurse_VisitOfHerAssignmentsDepartment_IsCreated()
    {
        // The care team gives the departments: her own and her active assignment's (Q-140 5).
        var assigned = RecordEditor.Nurse(_nurseId, new[] { _departmentX, _departmentY });

        var result = await _service.CreateAsync(NewDraft(_patientId, Visit(_departmentY)), assigned);

        Assert.True(result.Success, result.Error);
        Assert.Equal(_departmentY, _db.Appointments.Single(a => a.Id == _db.MedicalRecords.Single().AppointmentId).DepartmentId);
    }

    [Theory]
    [InlineData("not started", AppointmentStatus.Scheduled, 1)]
    [InlineData("cancelled", AppointmentStatus.Cancelled, -1)]
    [InlineData("missed", AppointmentStatus.NoShow, -1)]
    [Trait("Risk", "R-053")]
    [Trait("Scenario", "F-19.1")]
    public async Task Create_ByNurse_VisitNotStartedCancelledOrMissed_IsConflict(string _, AppointmentStatus status, double startsInHours)
    {
        var result = await _service.CreateAsync(NewDraft(_patientId, Visit(status: status, startsInHours: startsInHours)), Nurse);

        Assert.Equal((ResultStatus.Conflict,
                "A medical record can only be attached to an appointment that has started and was not cancelled or missed"),
            (result.Status, result.Error));
        Assert.Empty(_db.MedicalRecords);
    }

    [Theory]
    [InlineData("Nurse's diagnosis", null)]
    [InlineData(null, "Nurse's treatment")]
    [Trait("Risk", "R-140")]
    [Trait("Scenario", "F-19.4")]
    public async Task Create_ByNurse_WithADiagnosisOrTreatment_IsForbiddenWithReason_AndStoresNothing(string? diagnosis, string? treatment)
    {
        var draft = NewDraft(_patientId, Visit());
        (draft.Diagnosis, draft.Treatment) = (diagnosis, treatment);

        var result = await _service.CreateAsync(draft, Nurse);

        Assert.Equal((ResultStatus.Forbidden, FieldRule), (result.Status, result.Error));
        Assert.Empty(_db.MedicalRecords);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("doctor then nurse")]
    [InlineData("nurse then doctor")]
    [InlineData("doctor then doctor")]
    [Trait("Risk", "R-122")]
    [Trait("Scenario", "F-19.2")]
    public async Task Create_SecondLiveDraftForTheVisit_IsConflict_AndStoresNothing(string order)
    {
        var visit = Visit();
        var (first, second) = order switch
        {
            "doctor then nurse" => (Doctor, Nurse),
            "nurse then doctor" => (Nurse, Doctor),
            _ => (Doctor, Doctor)
        };
        Assert.True((await _service.CreateAsync(NewDraft(_patientId, visit), first)).Success, "the first draft");

        var result = await _service.CreateAsync(NewDraft(_patientId, visit, "Second"), second);

        Assert.Equal((ResultStatus.Conflict, VisitHasDraft), (result.Status, result.Error));
        Assert.Equal(new[] { "Measured at arrival" }, _db.MedicalRecords.Select(m => m.Notes).ToArray());
        Assert.Equal(new[] { AuditActions.MedicalRecordCreated }, _audit.Actions.ToArray());
    }

    [Theory]
    [InlineData("deleted draft")]
    [InlineData("signed record")]
    [InlineData("another visit's draft")]
    [Trait("Risk", "R-122")]
    [Trait("Scenario", "F-19.2")]
    public async Task Create_VisitWhoseDraftWasDeletedOrSigned_OrAnotherVisitsDraft_IsCreated(string earlier)
    {
        var visit = Visit();
        var earlierId = await DoctorsDraftAsync(earlier == "another visit's draft" ? Visit() : visit);
        var arranged = earlier switch
        {
            "deleted draft" => (await _service.DeleteDraftAsync(earlierId, Doctor)).Status,
            "signed record" => (await _service.SignAsync(earlierId, new MedicalRecordSignDto { Revision = 1 }, _doctorId)).Status,
            _ => ResultStatus.Ok
        };
        Assert.Equal(ResultStatus.Ok, arranged); // rule 18: the earlier record is in the state the row names

        var result = await _service.CreateAsync(NewDraft(_patientId, visit), Nurse);

        Assert.True(result.Success, result.Error);
        Assert.Equal(2, _db.MedicalRecords.Count());
    }

    [Theory]
    [InlineData("diagnosis changed", "Nurse's diagnosis", "Doctor's treatment")]
    [InlineData("diagnosis cleared", null, "Doctor's treatment")]
    [InlineData("treatment changed", "Doctor's diagnosis", "Nurse's treatment")]
    [InlineData("treatment cleared", "Doctor's diagnosis", null)]
    [Trait("Risk", "R-140")]
    [Trait("Risk", "R-141")]
    [Trait("Scenario", "F-19.4")]
    public async Task Update_ByNurse_DiagnosisOrTreatmentChanged_IsForbiddenWithReason_AndNothingChanges(
        string _, string? diagnosis, string? treatment)
    {
        var id = await DoctorsDraftAsync();
        var before = Stored(id);

        // The vital signs in the same request are not stored either.
        var result = await _service.UpdateAsync(id, Save(1, diagnosis, treatment, "Nurse's notes", pulse: 72), Nurse);

        Assert.Equal((ResultStatus.Forbidden, FieldRule), (result.Status, result.Error));
        Assert.Equal(("Doctor's diagnosis", "Doctor's treatment", (string?)null, (int?)null, 1, "MedicalRecord.Created"), before);
        Assert.Equal(before, Stored(id));
    }

    [Fact]
    [Trait("Risk", "R-140")]
    [Trait("Scenario", "F-19.4")]
    public async Task Update_ByNurse_DraftWithoutDiagnosis_SettingOne_IsForbidden()
    {
        var id = (await _service.CreateAsync(NewDraft(_patientId, Visit()), Nurse)).Value!.Id;

        var result = await _service.UpdateAsync(id, Save(1, "Nurse's diagnosis", null, "Measured at arrival"), Nurse);

        Assert.Equal((ResultStatus.Forbidden, FieldRule), (result.Status, result.Error));
        Assert.Null(_db.MedicalRecords.Single().Diagnosis);
    }

    [Fact]
    [Trait("Risk", "R-140")]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.3")]
    public async Task Update_ByNurse_SameDiagnosisAndTreatment_VitalsAndNotesSaved_RevisionNamesTheNurse()
    {
        var id = await DoctorsDraftAsync();

        var result = await _service.UpdateAsync(id, Save(1, notes: "Nurse's notes", pulse: 72, temperature: 37.2m), Nurse);

        Assert.True(result.Success, result.Error);
        Assert.Equal(("Doctor's diagnosis", "Doctor's treatment", "Nurse's notes", 72, 37.2m, 2, (int?)null, (int?)_nurseId),
            (result.Value!.Diagnosis, result.Value.Treatment, result.Value.Notes, result.Value.PulseBpm, result.Value.TemperatureC,
                result.Value.Revision, result.Value.LastEditedByDoctorId, result.Value.LastEditedByNurseId));
        var revision = _db.MedicalRecordRevisions.Single(r => r.Revision == 2);
        Assert.Equal(((int?)null, (int?)_nurseId, "Notes,PulseBpm,TemperatureC", "Doctor's diagnosis", 72),
            (revision.EditedByDoctorId, revision.EditedByNurseId, revision.ChangedFields, revision.Diagnosis, revision.PulseBpm));
    }

    public static TheoryData<string, MedicalRecordUpdateDto> EachField => new()
    {
        { "Notes", new() { Notes = "Changed notes" } },
        { "SystolicMmHg,DiastolicMmHg", new() { SystolicMmHg = 130, DiastolicMmHg = 85 } },
        { "PulseBpm", new() { PulseBpm = 61 } },
        { "TemperatureC", new() { TemperatureC = 38.4m } },
        { "SpO2Percent", new() { SpO2Percent = 95 } },
        { "WeightKg", new() { WeightKg = 82.3m } },
    };

    [Theory]
    [MemberData(nameof(EachField))]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.3")]
    public async Task Update_EachVitalOrNotesChanged_IsNamedInChangedFields(string expected, MedicalRecordUpdateDto change)
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, AppointmentId = Visit() }, Nurse)).Value!.Id;
        change.Revision = 1;

        var result = await _service.UpdateAsync(id, change, Nurse);

        Assert.True(result.Success, result.Error);
        Assert.Equal(expected, _db.MedicalRecordRevisions.Single(r => r.Revision == 2).ChangedFields);
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.3")]
    public async Task Update_VitalsSentUnchanged_AddsNoRevisionAndNoAudit()
    {
        var id = (await _service.CreateAsync(NewDraft(_patientId, Visit()), Nurse)).Value!.Id;
        var same = new MedicalRecordUpdateDto
        {
            Revision = 1, Notes = "Measured at arrival",
            SystolicMmHg = 120, DiastolicMmHg = 80, PulseBpm = 72, TemperatureC = 37.2m, SpO2Percent = 98, WeightKg = 70.5m
        };

        var result = await _service.UpdateAsync(id, same, Nurse);

        Assert.Equal((ResultStatus.Ok, 1), (result.Status, result.Value!.Revision));
        Assert.Single(_db.MedicalRecordRevisions);
        Assert.Equal(new[] { AuditActions.MedicalRecordCreated }, _audit.Actions.ToArray());
        // Positive control (rule 4): one changed vital sign in the same request is a new revision.
        same.WeightKg = 70.6m;
        Assert.Equal(2, (await _service.UpdateAsync(id, same, Nurse)).Value!.Revision);
    }

    [Fact]
    [Trait("Risk", "R-141")]
    [Trait("Scenario", "F-19.3")]
    public async Task Update_ByDoctor_ChangesVitals_IsSaved()
    {
        var id = (await _service.CreateAsync(NewDraft(_patientId, Visit()), Nurse)).Value!.Id;
        _caller.As(Roles.Doctor);

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto
        {
            Revision = 1, Diagnosis = "Doctor's diagnosis", Notes = "Measured at arrival",
            SystolicMmHg = 120, DiastolicMmHg = 80, PulseBpm = 64, TemperatureC = 37.2m, SpO2Percent = 98, WeightKg = 70.5m
        }, Doctor);

        Assert.True(result.Success, result.Error);
        Assert.Equal(("Doctor's diagnosis", 64, "Diagnosis,PulseBpm"),
            (_db.MedicalRecords.Single().Diagnosis, _db.MedicalRecords.Single().PulseBpm,
                _db.MedicalRecordRevisions.Single(r => r.Revision == 2).ChangedFields));
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.3")]
    public async Task LastEditor_NurseThenDoctorThenNurse_NamesOnlyTheLatest()
    {
        var id = await DoctorsDraftAsync();

        var saves = new[]
        {
            await _service.UpdateAsync(id, Save(1, pulse: 70), Nurse),
            await _service.UpdateAsync(id, Save(2, pulse: 71), RecordEditor.Doctor(_otherDoctorId)),
            await _service.UpdateAsync(id, Save(3, pulse: 72), Nurse),
        };

        Assert.Equal(new string?[] { null, null, null }, saves.Select(r => r.Error).ToArray());
        Assert.Equal(
            new (int?, int?, string?, string?)[]
            {
                (null, _nurseId, "Test Nurse", "Nurse"),
                (_otherDoctorId, null, "Test Colleague", "Doctor"),
                (null, _nurseId, "Test Nurse", "Nurse"),
            },
            saves.Select(r => r.Value!)
                .Select(r => (r.LastEditedByDoctorId, r.LastEditedByNurseId, r.LastEditedByName, r.LastEditedByRole)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-19.3")]
    public async Task Update_ByNurse_IsAudited_WithEditedByNurseIdAndFieldNamesOnly()
    {
        var id = await DoctorsDraftAsync();

        await _service.UpdateAsync(id, Save(1, notes: "Confidential note", pulse: 72, temperature: 37.2m), Nurse);

        var entry = _audit.Entries.Last();
        // The whole payload (an allowlist): ids and field names, never a vital sign or a text (rule 4).
        Assert.Equal((AuditActions.MedicalRecordUpdated,
                $"{{\"PatientId\":{_patientId},\"Revision\":2,\"ChangedFields\":[\"Notes\",\"PulseBpm\",\"TemperatureC\"],\"EditedByDoctorId\":null,\"EditedByNurseId\":{_nurseId}}}"),
            (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData("another department")]
    [InlineData("record without a visit")]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-19.6")]
    public async Task Update_ByNurse_VisitOfAnotherDepartmentOrRecordWithoutVisit_IsForbiddenWithReason(string kind)
    {
        var id = await DoctorsDraftAsync(Visit(_departmentY));
        if (kind == "record without a visit")
        {
            // A record written before Q-131 has no visit.
            var record = _db.MedicalRecords.Single(m => m.Id == id);
            record.AppointmentId = null;
            _db.SaveChanges();
        }
        var before = Stored(id);

        var result = await _service.UpdateAsync(id, Save(1, pulse: 72), Nurse);

        Assert.Equal((ResultStatus.Forbidden, DepartmentRule), (result.Status, result.Error));
        Assert.Equal(before, Stored(id));
        // Positive control (rule 4): the same save on a draft of her department's visit is stored.
        Assert.True((await _service.UpdateAsync(await DoctorsDraftAsync(), Save(1, pulse: 72), Nurse)).Success, "own department");
    }

    [Fact]
    [Trait("Risk", "R-056")]
    [Trait("Scenario", "F-16.3")]
    public async Task Update_ByNurse_StaleRevision_IsConflict_AndNothingChanges()
    {
        var id = await DoctorsDraftAsync();
        Assert.True((await _service.UpdateAsync(id, Save(1, pulse: 70), Doctor)).Success, "the doctor saved revision 2");
        var before = Stored(id);

        var result = await _service.UpdateAsync(id, Save(1, pulse: 99), Nurse);

        Assert.Equal((ResultStatus.Conflict, "Someone else saved this medical record in the meantime. Reload it and try again."),
            (result.Status, result.Error));
        Assert.Equal(before, Stored(id));
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.6")]
    public async Task Update_ByNurse_SignedRecord_IsConflict()
    {
        var id = await DoctorsDraftAsync();
        Assert.True((await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorId)).Success, "signed");
        var before = Stored(id);

        var result = await _service.UpdateAsync(id, Save(1, pulse: 72), Nurse);

        Assert.Equal((ResultStatus.Conflict, "A signed medical record cannot be changed; corrections are added as an addendum"),
            (result.Status, result.Error));
        Assert.Equal(before, Stored(id));
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.8")]
    public async Task History_NamesEditorAndRole_ForDoctorAndNurseRevisions()
    {
        var id = await DoctorsDraftAsync();
        await _service.UpdateAsync(id, Save(1, pulse: 72, temperature: 36.9m), Nurse);

        var history = await _service.GetHistoryAsync(id);

        Assert.Equal(
            new (int, int?, int?, string?, string?, int?, decimal?)[]
            {
                (1, _doctorId, null, "Test Visit", "Doctor", null, null),
                (2, null, _nurseId, "Test Nurse", "Nurse", 72, 36.9m),
            },
            history!.Select(r => (r.Revision, r.EditedByDoctorId, r.EditedByNurseId, r.EditedByName, r.EditedByRole, r.PulseBpm, r.TemperatureC))
                .ToArray());
    }

    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Scenario", "F-19.8")]
    public async Task PatientView_SignedRecordLastEditedByNurse_CarriesVitals_NoNurseName()
    {
        var id = await DoctorsDraftAsync();
        await _service.UpdateAsync(id, Save(1, pulse: 72, temperature: 37.2m), Nurse);
        Assert.True((await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 2 }, _doctorId)).Success, "signed");

        var byId = (await _service.GetByIdAsync(id, includeDrafts: false))!;
        var listed = Assert.Single(await _service.GetSignedOfPatientAsync(_patientId));
        // Positive control (rule 4): the staff view of the same record names the nurse.
        var staff = (await _service.GetByIdAsync(id))!;

        Assert.Equal(
            new (int?, decimal?, int?, string?, string?)[]
            {
                (72, 37.2m, null, null, null),
                (72, 37.2m, null, null, null),
                (72, 37.2m, _nurseId, "Test Nurse", "Nurse"),
            },
            new[] { byId, listed, staff }
                .Select(r => (r.PulseBpm, r.TemperatureC, r.LastEditedByNurseId, r.LastEditedByName, r.LastEditedByRole)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-19.7")]
    public async Task DeleteDraft_ByTheNurseWhoStartedIt_HidesIt_AndIsAudited()
    {
        var id = (await _service.CreateAsync(NewDraft(_patientId, Visit()), Nurse)).Value!.Id;

        var result = await _service.DeleteDraftAsync(id, Nurse);

        Assert.True(result.Success, result.Error);
        Assert.Equal(Now.UtcDateTime, _db.MedicalRecords.Single().DeletedAt);
        var entry = _audit.Entries.Last();
        Assert.Equal((AuditActions.MedicalRecordDraftDeleted,
                $"{{\"PatientId\":{_patientId},\"DeletedByDoctorId\":null,\"DeletedByNurseId\":{_nurseId}}}"),
            (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData("another nurse's draft")]
    [InlineData("the doctor's draft")]
    [InlineData("her draft, visit no longer in her departments")]
    [Trait("Risk", "R-105")]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-19.7")]
    public async Task DeleteDraft_ByANurseWhoDidNotStartIt_OrOutsideHerDepartments_IsForbiddenWithReason(string kind)
    {
        var id = kind == "the doctor's draft"
            ? await DoctorsDraftAsync()
            : (await _service.CreateAsync(NewDraft(_patientId, Visit()), kind == "another nurse's draft" ? OtherNurse : Nurse)).Value!.Id;
        var caller = kind.StartsWith("her draft", StringComparison.Ordinal) ? RecordEditor.Nurse(_nurseId, new[] { _departmentY }) : Nurse;

        var result = await _service.DeleteDraftAsync(id, caller);

        Assert.Equal((ResultStatus.Forbidden, DeleteRule), (result.Status, result.Error));
        Assert.Null(_db.MedicalRecords.Single().DeletedAt);
        Assert.DoesNotContain(AuditActions.MedicalRecordDraftDeleted, _audit.Actions);
        // Positive control (rule 4): the record's doctor deletes the same draft.
        Assert.True((await _service.DeleteDraftAsync(id, Doctor)).Success, "the record's doctor");
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-19.7")]
    public async Task DeleteDraft_ByANurseWhoOnlySavedTheDoctorsDraft_IsForbiddenWithReason()
    {
        var id = await DoctorsDraftAsync();
        Assert.True((await _service.UpdateAsync(id, Save(1, notes: "Nurse's note"), Nurse)).Success, "her save must be accepted"); // rule 18

        var result = await _service.DeleteDraftAsync(id, Nurse);

        Assert.Equal((ResultStatus.Forbidden, DeleteRule), (result.Status, result.Error));
        Assert.Null(_db.MedicalRecords.Single().DeletedAt);
        Assert.DoesNotContain(AuditActions.MedicalRecordDraftDeleted, _audit.Actions);
        // Positive control (rule 4): the record's doctor deletes the same draft.
        Assert.True((await _service.DeleteDraftAsync(id, Doctor)).Success, "the record's doctor");
    }

    [Fact]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-19.6")]
    public async Task Create_ByNurse_VisitOfAnotherPatient_IsInvalid_AndStoresNothing()
    {
        var otherPatientId = _db.AddPatient(_db.AddService("Other service").Id, "Other Patient").Id;

        var result = await _service.CreateAsync(NewDraft(otherPatientId, Visit()), Nurse);

        Assert.Equal((ResultStatus.Invalid, "Appointment with ID " + _db.Appointments.Single().Id + " not found for this patient"),
            (result.Status, result.Error));
        Assert.Empty(_db.MedicalRecords);
        // Positive control (rule 4): the same visit with its own patient is stored.
        Assert.True((await _service.CreateAsync(NewDraft(_patientId, _db.Appointments.Single().Id), Nurse)).Success, "own patient");
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-19.7")]
    public async Task DeleteDraft_ByANurseWhoStartedAnotherDraft_IsForbiddenWithReason()
    {
        // Her own draft of one visit does not let her delete the doctor's draft of another (Q-158).
        var hers = (await _service.CreateAsync(NewDraft(_patientId, Visit()), Nurse)).Value!.Id;
        var doctors = await DoctorsDraftAsync();

        var result = await _service.DeleteDraftAsync(doctors, Nurse);

        Assert.Equal((ResultStatus.Forbidden, DeleteRule), (result.Status, result.Error));
        Assert.Null(_db.MedicalRecords.Single(m => m.Id == doctors).DeletedAt);
        // Positive control (rule 4): her own draft she deletes.
        Assert.True((await _service.DeleteDraftAsync(hers, Nurse)).Success, "her own draft");
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-010")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-19.1")]
    public async Task CurrentEditor_OnlyAnotherAccountIsLinked_IsForbiddenWithReason(string role)
    {
        // The colleague's profile is linked to another account; the caller's account is linked to nothing.
        var other = _db.AddUser("sub-other", "other.user");
        _db.AddUser("sub-editor", "editor.user");
        _db.Doctors.Single(d => d.Id == _otherDoctorId).UserId = other.Id;
        _db.Nurses.Single(n => n.Id == _otherNurseId).UserId = other.Id;
        _db.SaveChanges();
        _caller.Subject = "sub-editor";
        _caller.As(role);

        var result = await _service.GetCurrentEditorAsync(new CareTeam(null, new[] { _departmentX }));

        Assert.Equal((ResultStatus.Forbidden, role == Roles.Doctor ? "This account is not linked to a doctor profile" : "This account is not linked to a nurse profile"),
            (result.Status, result.Error));
        // Positive control (rule 4): the colleague's own account gets the colleague's profile.
        _caller.Subject = "sub-other";
        var colleague = (await _service.GetCurrentEditorAsync(new CareTeam(null, new[] { _departmentX }))).Value;
        Assert.Equal(role == Roles.Doctor ? ((int?)_otherDoctorId, (int?)null) : (null, _otherNurseId), (colleague?.DoctorId, colleague?.NurseId));
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.3")]
    public async Task History_NurseVersion_NamesNoDoctor()
    {
        var id = await DoctorsDraftAsync();
        await _service.UpdateAsync(id, Save(1, pulse: 72), Nurse);

        var history = await _service.GetHistoryAsync(id);

        Assert.Equal(new (int?, string?)[] { (_doctorId, "Test Visit"), (null, null) },
            history!.Select(r => (r.EditedByDoctorId, r.EditedByDoctorName)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.3")]
    public async Task LastEditor_RecordNeverEdited_NamesNobody()
    {
        var id = await DoctorsDraftAsync();

        var record = await _service.GetByIdAsync(id);

        Assert.Equal(((int?)null, (int?)null, (string?)null, (string?)null),
            (record!.LastEditedByDoctorId, record.LastEditedByNurseId, record.LastEditedByName, record.LastEditedByRole));
        // Positive control (rule 4): after the nurse's save the same record names her.
        await _service.UpdateAsync(id, Save(1, pulse: 72), Nurse);
        Assert.Equal("Nurse", (await _service.GetByIdAsync(id))!.LastEditedByRole);
    }

    [Theory]
    [InlineData(Roles.Doctor, "doctor", null)]
    [InlineData(Roles.Nurse, "nurse", null)]
    [InlineData(Roles.Doctor, null, "This account is not linked to a doctor profile")]
    [InlineData(Roles.Nurse, null, "This account is not linked to a nurse profile")]
    [Trait("Risk", "R-010")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-19.1")]
    public async Task CurrentEditor_IsTheLinkedProfileOfTheCallersRole_OrForbiddenWithReason(string role, string? linked, string? refusal)
    {
        var user = _db.AddUser("sub-editor", "editor.user");
        if (linked == "doctor") _db.Doctors.Single(d => d.Id == _doctorId).UserId = user.Id;
        if (linked == "nurse") _db.Nurses.Single(n => n.Id == _nurseId).UserId = user.Id;
        _db.SaveChanges();
        _caller.Subject = "sub-editor";
        _caller.As(role);

        var result = await _service.GetCurrentEditorAsync(new CareTeam(null, new[] { _departmentX }));

        Assert.Equal((refusal, refusal == null ? ResultStatus.Ok : ResultStatus.Forbidden), (result.Error, result.Status));
        Assert.Equal(
            linked switch
            {
                "doctor" => ((int?)_doctorId, (int?)null, ""),
                "nurse" => (null, _nurseId, $"{_departmentX}"),
                _ => (null, null, "")
            },
            (result.Value?.DoctorId, result.Value?.NurseId, string.Join(",", result.Value?.DepartmentIds ?? Array.Empty<int>())));
    }
}
