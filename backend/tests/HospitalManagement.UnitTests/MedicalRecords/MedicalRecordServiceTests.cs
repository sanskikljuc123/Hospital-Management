using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Services.CareTeamService;
using Services.Common;
using Services.MedicalRecordService;

namespace HospitalManagement.UnitTests.MedicalRecords;

/// <summary>
/// Record author, revisions and audit (BUSINESS_FLOWS F-08, F-09; R-010, R-011, R-013); drafts, signing and deleting a
/// draft (F-16; R-056, R-100, R-101, R-105).
/// </summary>
public sealed class MedicalRecordServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new() { UserName = "doctor.one" };
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly MedicalRecordService _service;
    private readonly int _patientId, _doctorA, _doctorB, _otherPatientId;

    public MedicalRecordServiceTests()
    {
        var service = _db.AddService();
        _patientId = _db.AddPatient(service.Id).Id;
        _otherPatientId = _db.AddPatient(service.Id, "Other Patient").Id;
        _doctorA = _db.AddDoctor("A").Id;
        _doctorB = _db.AddDoctor("B").Id;
        _caller.As(Roles.Doctor);
        _service = new MedicalRecordService(_db, _audit, _caller, _clock);
    }

    public void Dispose() => _db.Dispose();

    /// <summary>Doctor A's care team: the patients of A's own appointments (Q-140), here both test patients' visits.</summary>
    private CareTeam TeamOfDoctorA => new(_doctorA, Array.Empty<int>());

    /// <summary>A visit of the patient with the doctor that started an hour ago, so a record may be written (F-08.4).</summary>
    private int StartedVisit(int? patientId = null, int? doctorId = null)
    {
        var appointment = new Appointment
        {
            PatientId = patientId ?? _patientId, DoctorId = doctorId ?? _doctorA,
            ScheduledAt = Now.UtcDateTime.AddHours(-1), Status = AppointmentStatus.Confirmed
        };
        _db.Appointments.Add(appointment);
        _db.SaveChanges();
        return appointment.Id;
    }

    /// <summary>The create request for a started visit of the patient with the doctor (Q-131: a visit is required).</summary>
    private MedicalRecordCreateDto NewRecord(string? diagnosis, int? patientId = null, int? doctorId = null) => new()
    {
        PatientId = patientId ?? _patientId, AppointmentId = StartedVisit(patientId, doctorId), Diagnosis = diagnosis
    };

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-010")]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-08.1")]
    public async Task Create_AuthorIsTheGivenDoctor_AndRevisionOneIsStored()
    {
        var result = await _service.CreateAsync(NewRecord("Flu"), _doctorA);

        Assert.True(result.Success, result.Error);
        Assert.Equal(_doctorA, result.Value!.DoctorId);
        Assert.Equal(1, result.Value.Revision);
        var revision = Assert.Single(_db.MedicalRecordRevisions);
        Assert.Equal((1, "Flu", _doctorA, "doctor.one", Now.UtcDateTime, ""),
            (revision.Revision, revision.Diagnosis, revision.EditedByDoctorId, revision.EditedByUserName, revision.EditedAt, revision.ChangedFields));
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-042")]
    public async Task Create_IsAudited_WithoutClinicalContent()
    {
        await _service.CreateAsync(NewRecord("Secret diagnosis"), _doctorA);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(AuditActions.MedicalRecordCreated, entry.Action);
        Assert.Equal(_db.MedicalRecords.Single().Id.ToString(System.Globalization.CultureInfo.InvariantCulture), entry.EntityId);
        Assert.DoesNotContain("Secret diagnosis", entry.Details);
        Assert.DoesNotContain("Secret", entry.Details);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Scenario", "F-08.6")]
    [Trait("Risk", "R-076")]
    public async Task Create_UnknownPatient_IsInvalid_AndStoresNothing()
    {
        var result = await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = 999, AppointmentId = StartedVisit(), Diagnosis = "Flu" }, _doctorA);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Empty(_db.MedicalRecords);
        Assert.Empty(_db.MedicalRecordRevisions);
    }

    [Theory]
    [InlineData("other doctor")]
    [InlineData("other patient")]
    [Trait("Risk", "R-010")]
    [Trait("Scenario", "F-08.3")]
    public async Task Create_ForAnAppointmentOfAnotherDoctorOrPatient_IsInvalid(string mismatch)
    {
        var appointment = new Appointment
        {
            PatientId = mismatch == "other patient" ? _otherPatientId : _patientId,
            DoctorId = mismatch == "other doctor" ? _doctorB : _doctorA,
            ScheduledAt = Now.UtcDateTime.AddDays(-1)
        };
        _db.Appointments.Add(appointment);
        await _db.SaveChangesAsync();

        var result = await _service.CreateAsync(
            new MedicalRecordCreateDto { PatientId = _patientId, AppointmentId = appointment.Id, Diagnosis = "Flu" }, _doctorA);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Empty(_db.MedicalRecords);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-09.1")]
    public async Task Update_ByAnotherDoctor_AddsRevisionWithEditorAndChangedFields()
    {
        var id = (await _service.CreateAsync(NewRecord("Flu"), _doctorA)).Value!.Id;
        _clock.Advance(TimeSpan.FromHours(2));
        _caller.UserName = "doctor.two";

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Pneumonia", Notes = "X-ray" }, _doctorB);

        Assert.Equal((_doctorA, _doctorB, 2), (result.Value!.DoctorId, result.Value.LastEditedByDoctorId!.Value, result.Value.Revision));
        var latest = await _db.MedicalRecordRevisions.OrderBy(r => r.Revision).LastAsync();
        Assert.Equal((2, "Pneumonia", _doctorB, "doctor.two", "Diagnosis,Notes"),
            (latest.Revision, latest.Diagnosis, latest.EditedByDoctorId, latest.EditedByUserName, latest.ChangedFields));
        Assert.Equal(Now.UtcDateTime.AddHours(2), latest.EditedAt);
        // The first version is kept unchanged.
        Assert.Equal("Flu", (await _db.MedicalRecordRevisions.SingleAsync(r => r.Revision == 1)).Diagnosis);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-09.2")]
    public async Task Update_WithoutChanges_AddsNoRevisionAndNoAuditEntry()
    {
        var id = (await _service.CreateAsync(NewRecord("Flu"), _doctorA)).Value!.Id;
        _audit.Entries.Clear();

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Flu" }, _doctorB);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, await _db.MedicalRecordRevisions.CountAsync());
        Assert.Empty(_audit.Entries);
        Assert.Null(result.Value!.LastEditedByDoctorId);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-042")]
    public async Task Update_IsAudited_WithFieldNamesOnly()
    {
        var id = (await _service.CreateAsync(NewRecord("Flu"), _doctorA)).Value!.Id;

        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Confidential", Treatment = "Rest" }, _doctorB);

        var entry = _audit.Entries.Last();
        Assert.Equal(AuditActions.MedicalRecordUpdated, entry.Action);
        Assert.Contains("Diagnosis", entry.Details);
        Assert.Contains("Treatment", entry.Details);
        Assert.DoesNotContain("Confidential", entry.Details);
        Assert.DoesNotContain("Rest", entry.Details);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-076")]
    public async Task Update_UnknownRecord_IsNotFound()
    {
        Assert.Equal(ResultStatus.NotFound,
            (await _service.UpdateAsync(999, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Flu" }, _doctorA)).Status);
        Assert.Empty(_db.MedicalRecords);
        Assert.Empty(_db.MedicalRecordRevisions);
        Assert.Empty(_audit.Entries);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-09.4")]
    public async Task History_ListsEveryVersionOldestFirst_AndIsNullForUnknownRecord()
    {
        var id = (await _service.CreateAsync(NewRecord("v1"), _doctorA)).Value!.Id;
        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "v2" }, _doctorB);
        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 2, Diagnosis = "v3" }, _doctorA);

        var history = await _service.GetHistoryAsync(id);

        Assert.NotNull(history);
        Assert.Equal(new[] { "v1", "v2", "v3" }, history.Select(r => r.Diagnosis).ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, history.Select(r => r.Revision).ToArray());
        Assert.Equal(new[] { "Diagnosis" }, history[2].ChangedFields);
        Assert.Empty(history[0].ChangedFields); // revision 1 changed nothing
        Assert.Null(await _service.GetHistoryAsync(999));
    }

    // ---------- R-053: only a visit that can have taken place (designed by qe-test-designer) ----------

    private async Task<int> AddAppointmentAsync(AppointmentStatus status, int minutesFromNow, int? doctorId = null,
        int? patientId = null)
    {
        var appointment = new Appointment
        {
            PatientId = patientId ?? _patientId, DoctorId = doctorId ?? _doctorA,
            ScheduledAt = Now.UtcDateTime.AddMinutes(minutesFromNow), Status = status
        };
        _db.Appointments.Add(appointment);
        await _db.SaveChangesAsync();
        return appointment.Id;
    }

    private Task<ServiceResult<MedicalRecordDto>> CreateForAsync(int appointmentId) => _service.CreateAsync(
        new MedicalRecordCreateDto { PatientId = _patientId, AppointmentId = appointmentId, Diagnosis = "Flu" }, _doctorA);

    [Theory]
    [InlineData(AppointmentStatus.Scheduled, 0)] // exactly at the start
    [InlineData(AppointmentStatus.Scheduled, -60)]
    [InlineData(AppointmentStatus.Confirmed, -60)]
    [InlineData(AppointmentStatus.Completed, -60)]
    [Trait("Risk", "R-053")]
    [Trait("Scenario", "F-08.4")]
    public async Task Create_ForOwnAppointmentThatHasStarted_WithAllowedStatus_IsCreated(AppointmentStatus status, int minutesFromNow)
    {
        var appointmentId = await AddAppointmentAsync(status, minutesFromNow);

        var result = await CreateForAsync(appointmentId);

        Assert.True(result.Success, result.Error);
        Assert.Equal(appointmentId, result.Value!.AppointmentId);
        Assert.Single(_db.MedicalRecordRevisions);
        Assert.Equal(new[] { AuditActions.MedicalRecordCreated }, _audit.Actions.ToArray());
    }

    [Theory]
    [InlineData(AppointmentStatus.Scheduled, 1)]
    [InlineData(AppointmentStatus.Confirmed, 1440)]
    [InlineData(AppointmentStatus.Completed, 1440)]
    [InlineData(AppointmentStatus.Cancelled, -60)]
    [InlineData(AppointmentStatus.NoShow, -60)]
    [Trait("Risk", "R-053")]
    [Trait("Scenario", "F-08.4")]
    public async Task Create_ForOwnAppointmentNotStartedOrNotHeld_IsConflict_AndWritesNothing(AppointmentStatus status, int minutesFromNow)
    {
        var result = await CreateForAsync(await AddAppointmentAsync(status, minutesFromNow));

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Empty(_db.MedicalRecords);
        Assert.Empty(_db.MedicalRecordRevisions);
        Assert.Empty(_audit.Entries);
    }

    // Ownership is checked before state, so a caller cannot learn the state of someone else's appointment.
    [Theory]
    [InlineData("other doctor")]
    [InlineData("other patient")]
    [Trait("Risk", "R-053")]
    [Trait("Risk", "R-010")]
    [Trait("Scenario", "F-08.3")]
    public async Task Create_ForSomeoneElsesAppointmentThatHasNotStarted_IsInvalid_NotConflict(string owner)
    {
        var appointmentId = owner == "other doctor"
            ? await AddAppointmentAsync(AppointmentStatus.Cancelled, 1440, doctorId: _doctorB)
            : await AddAppointmentAsync(AppointmentStatus.Cancelled, 1440, patientId: _otherPatientId);

        var result = await CreateForAsync(appointmentId);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Empty(_db.MedicalRecords);
    }

    // ---------- Added after mutation testing (phase 5) ----------

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.3")]
    public async Task ListForEmergencyAccess_OnePatientsRecords_DraftsIncluded_NewestFirst()
    {
        var first = (await _service.CreateAsync(NewRecord("first"), _doctorA)).Value!.Id;
        Assert.True((await _service.SignAsync(first, new MedicalRecordSignDto { Revision = 1 }, _doctorA)).Success, "the first record must be signed");
        _clock.Advance(TimeSpan.FromHours(1));
        var draft = (await _service.CreateAsync(NewRecord("second"), _doctorA)).Value!.Id;
        _clock.Advance(TimeSpan.FromHours(1));
        await _service.CreateAsync(NewRecord("other", _otherPatientId), _doctorA);

        var listed = await _service.GetOfPatientForStaffAsync(_patientId);

        Assert.Equal(new[] { (draft, MedicalRecordStatus.Draft), (first, MedicalRecordStatus.Signed) },
            listed.Select(r => (r.Id, r.Status)).ToArray());
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-001")]
    public async Task List_FiltersByPatient_NewestFirst()
    {
        var first = (await _service.CreateAsync(NewRecord("first"), _doctorA)).Value!.Id;
        _clock.Advance(TimeSpan.FromHours(1));
        var second = (await _service.CreateAsync(NewRecord("second"), _doctorA)).Value!.Id;
        _clock.Advance(TimeSpan.FromHours(1));
        var other = (await _service.CreateAsync(NewRecord("other", _otherPatientId), _doctorA)).Value!.Id;

        Assert.Equal(new[] { second, first }, (await _service.GetForCareTeamAsync(TeamOfDoctorA, _patientId)).Select(r => r.Id).ToArray());
        Assert.Equal(new[] { other, second, first }, (await _service.GetForCareTeamAsync(TeamOfDoctorA)).Select(r => r.Id).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-010")]
    [Trait("Scenario", "F-08.3")]
    public async Task Create_ForAnAppointmentIdThatDoesNotExist_IsInvalid_EvenIfThePairHasOtherAppointments()
    {
        var existing = new Appointment { PatientId = _patientId, DoctorId = _doctorA, ScheduledAt = Now.UtcDateTime.AddDays(-1) };
        _db.Appointments.Add(existing);
        await _db.SaveChangesAsync();

        var result = await _service.CreateAsync(
            new MedicalRecordCreateDto { PatientId = _patientId, AppointmentId = existing.Id + 1000, Diagnosis = "Flu" }, _doctorA);
        var valid = await _service.CreateAsync(
            new MedicalRecordCreateDto { PatientId = _patientId, AppointmentId = existing.Id, Diagnosis = "Flu" }, _doctorA);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.True(valid.Success, valid.Error);
        Assert.Equal(existing.Id, valid.Value!.AppointmentId);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-011")]
    public async Task Update_AuditCarriesTheNewRevisionNumberAndEditor()
    {
        var id = (await _service.CreateAsync(NewRecord("Flu"), _doctorA)).Value!.Id;

        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Cold" }, _doctorB);

        // The whole payload (an allowlist, rule 4): a nurse editor is null for a doctor's edit (Q-162).
        Assert.Equal(
            $"{{\"PatientId\":{_patientId},\"Revision\":2,\"ChangedFields\":[\"Diagnosis\"],\"EditedByDoctorId\":{_doctorB},\"EditedByNurseId\":null}}",
            _audit.Entries.Last().Details);
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-011")]
    public async Task LastEditor_IsEmptyBeforeTheFirstEdit_AndNamedAfter()
    {
        var created = (await _service.CreateAsync(NewRecord("Flu"), _doctorA)).Value!;
        Assert.Null(created.LastEditedByDoctorName);

        var edited = (await _service.UpdateAsync(created.Id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Cold" }, _doctorB)).Value!;

        Assert.Equal("Test B", edited.LastEditedByDoctorName);
    }

    // ---------- Archived patients (RISK_REGISTER Q-095 J) ----------

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-085")]
    public async Task Create_ForAnArchivedPatient_IsConflict_AndStoresNothing()
    {
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Now.UtcDateTime.AddDays(-1);
        await _db.SaveChangesAsync();

        var refused = await _service.CreateAsync(NewRecord("Flu"), _doctorA);
        // Positive control: the same record for an active patient is stored (rule 4).
        var stored = await _service.CreateAsync(NewRecord("Flu", _otherPatientId), _doctorA);

        Assert.Equal((ResultStatus.Conflict, "The patient is archived."), (refused.Status, refused.Error));
        Assert.Equal(new[] { _otherPatientId }, _db.MedicalRecords.Select(m => m.PatientId).ToArray());
        Assert.Equal(new[] { stored.Value!.Id }, _db.MedicalRecordRevisions.Select(r => r.MedicalRecordId).ToArray());
        Assert.Equal(new[] { "MedicalRecord.Created" }, _audit.Actions.ToArray());
    }

    // Break exception: only the set-up changed for drafts (an appointment for every new record, the revision on every save, Q-131); the assertions are as before and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-085")]
    public async Task Update_ARecordOfAnArchivedPatient_IsStillApplied()
    {
        var id = (await _service.CreateAsync(NewRecord("Flu"), _doctorA)).Value!.Id;
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Now.UtcDateTime;
        await _db.SaveChangesAsync();

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Pneumonia" }, _doctorB);

        Assert.Equal((ResultStatus.Ok, "Pneumonia"), (result.Status, _db.MedicalRecords.AsNoTracking().Single().Diagnosis));
    }

    // ---------- Drafts and signing (RISK_REGISTER Q-131 … Q-136; designed by qe-test-designer) ----------

    private async Task<int> DraftAsync(string? diagnosis = "Flu")
    {
        var created = await _service.CreateAsync(NewRecord(diagnosis), _doctorA);
        Assert.True(created.Success, created.Error); // rule 18: the draft exists
        return created.Value!.Id;
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.1")]
    public async Task Create_WithoutDiagnosis_IsDraftWithRevisionOne()
    {
        var result = await _service.CreateAsync(NewRecord(null), _doctorA);

        Assert.True(result.Success, result.Error);
        Assert.Equal<(MedicalRecordStatus, string?, int, int?, DateTime?, string?)>((MedicalRecordStatus.Draft, null, 1, null, null, null),
            (result.Value!.Status, result.Value.Diagnosis, result.Value.Revision, result.Value.SignedByDoctorId, result.Value.SignedAt,
                result.Value.SignedByDoctorName));
        Assert.Equal(new[] { MedicalRecordStatus.Draft }, _db.MedicalRecords.Select(m => m.Status).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.4")]
    public async Task Sign_DraftByAppointmentDoctor_IsSigned_SignerAndClockTime()
    {
        var id = await DraftAsync();
        _clock.Advance(TimeSpan.FromMinutes(30));

        var result = await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA);

        Assert.True(result.Success, result.Error);
        var stored = _db.MedicalRecords.AsNoTracking().Single();
        Assert.Equal<(MedicalRecordStatus, int?, DateTime?)>((MedicalRecordStatus.Signed, _doctorA, new DateTime(2027, 3, 1, 10, 30, 0, DateTimeKind.Utc)),
            (stored.Status, stored.SignedByDoctorId, stored.SignedAt));
        Assert.Equal(DateTimeKind.Utc, stored.SignedAt!.Value.Kind); // rule 17
        Assert.Equal(("Test A", MedicalRecordStatus.Signed), (result.Value!.SignedByDoctorName!, result.Value.Status));
        // Signing adds no revision: the signed content is revision 1.
        Assert.Equal(1, await _db.MedicalRecordRevisions.CountAsync());
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Risk", "R-042")]
    public async Task Sign_IsAudited_WithoutClinicalContent()
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto
        {
            PatientId = _patientId, AppointmentId = StartedVisit(), Diagnosis = "Secret diagnosis", Treatment = "Hidden", Notes = "Private"
        }, _doctorA)).Value!.Id;
        _audit.Entries.Clear();

        await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("MedicalRecord.Signed", id.ToString(System.Globalization.CultureInfo.InvariantCulture)), (entry.Action, entry.EntityId));
        Assert.Contains($"\"SignedByDoctorId\":{_doctorA}", entry.Details);
        Assert.DoesNotContain("Secret", entry.Details);
        Assert.DoesNotContain("Hidden", entry.Details);
        Assert.DoesNotContain("Private", entry.Details);
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.5")]
    public async Task Sign_ByAnotherDoctor_IsForbidden_AndStaysDraft()
    {
        var id = await DraftAsync();
        _audit.Entries.Clear();

        var refused = await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorB);

        Assert.Equal((ResultStatus.Forbidden, "Only the doctor of the record's appointment can sign it"), (refused.Status, refused.Error));
        var stored = _db.MedicalRecords.AsNoTracking().Single();
        Assert.Equal<(MedicalRecordStatus, int?)>((MedicalRecordStatus.Draft, null), (stored.Status, stored.SignedByDoctorId));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.5")]
    public async Task Sign_AlreadySigned_IsConflict_SignerAndTimeUnchanged()
    {
        var id = await DraftAsync();
        Assert.True((await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA)).Success, "the first signature must be accepted");
        _clock.Advance(TimeSpan.FromHours(1));
        _audit.Entries.Clear();

        var again = await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA);

        Assert.Equal((ResultStatus.Conflict, "This medical record is already signed"), (again.Status, again.Error));
        Assert.Equal<DateTime?>(new DateTime(2027, 3, 1, 10, 0, 0, DateTimeKind.Utc), _db.MedicalRecords.AsNoTracking().Single().SignedAt);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [Trait("Risk", "R-056")]
    [Trait("Scenario", "F-16.5")]
    public async Task Sign_ARevisionOtherThanTheCurrent_IsConflict_AndStaysDraft(int revision)
    {
        var id = await DraftAsync();
        Assert.True((await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Cold" }, _doctorB)).Success,
            "the edit that makes revision 2 must be accepted");
        _audit.Entries.Clear();

        var stale = await _service.SignAsync(id, new MedicalRecordSignDto { Revision = revision }, _doctorA);
        // Positive control (rule 4): the current revision is accepted.
        var current = await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 2 }, _doctorA);

        Assert.Equal((ResultStatus.Conflict, "Someone else saved this medical record in the meantime. Reload it and try again."),
            (stale.Status, stale.Error));
        Assert.Equal(ResultStatus.Ok, current.Status);
        Assert.Equal(new[] { "MedicalRecord.Signed" }, _audit.Actions.ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.5")]
    public async Task Sign_WithoutDiagnosis_IsInvalid_AndStaysDraft(string? diagnosis)
    {
        var id = await DraftAsync(diagnosis);
        _audit.Entries.Clear();

        var refused = await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA);

        Assert.Equal((ResultStatus.Invalid, "A diagnosis is required to sign the medical record"), (refused.Status, refused.Error));
        Assert.Equal(MedicalRecordStatus.Draft, _db.MedicalRecords.AsNoTracking().Single().Status);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Scenario", "F-16.6")]
    public async Task Update_SignedRecord_IsConflict_AndAddsNoRevisionOrAudit()
    {
        var id = await DraftAsync();
        Assert.True((await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA)).Success, "signing must be accepted");
        _audit.Entries.Clear();

        var refused = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Changed" }, _doctorA);

        Assert.Equal((ResultStatus.Conflict, "A signed medical record cannot be changed; corrections are added as an addendum"),
            (refused.Status, refused.Error));
        Assert.Equal("Flu", _db.MedicalRecords.AsNoTracking().Single().Diagnosis);
        Assert.Equal(1, await _db.MedicalRecordRevisions.CountAsync());
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [Trait("Risk", "R-056")]
    [Trait("Scenario", "F-16.3")]
    public async Task Update_Draft_OnlyTheCurrentRevisionIsAccepted(int sent)
    {
        var id = await DraftAsync();
        Assert.True((await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Cold" }, _doctorB)).Success,
            "the edit that makes revision 2 must be accepted");
        _audit.Entries.Clear();

        var stale = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = sent, Diagnosis = "Overwrite" }, _doctorA);

        Assert.Equal((ResultStatus.Conflict, "Someone else saved this medical record in the meantime. Reload it and try again."),
            (stale.Status, stale.Error));
        Assert.Equal("Cold", _db.MedicalRecords.AsNoTracking().Single().Diagnosis);
        Assert.Equal(2, await _db.MedicalRecordRevisions.CountAsync());
        Assert.Empty(_audit.Entries);
        // Positive control (rule 4): revision 2, the current one, is accepted.
        var current = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 2, Diagnosis = "Overwrite" }, _doctorA);
        Assert.Equal((ResultStatus.Ok, 3), (current.Status, current.Value!.Revision));
    }

    [Fact]
    [Trait("Risk", "R-056")]
    [Trait("Scenario", "F-16.3")]
    public async Task Update_DraftWithDiagnosisCleared_IsSaved()
    {
        var id = await DraftAsync();

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = null, Notes = "Waiting for tests" }, _doctorA);

        Assert.Equal(ResultStatus.Ok, result.Status);
        var stored = _db.MedicalRecords.AsNoTracking().Single();
        Assert.Equal<(string?, string)>((null, "Waiting for tests"), (stored.Diagnosis, stored.Notes!));
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.7")]
    public async Task DeleteDraft_ByAuthor_HidesIt_KeepsHistory_AndIsAudited()
    {
        var id = await DraftAsync("Secret diagnosis");
        // Positive control (rule 4): before the delete the draft is found by id and in the list.
        Assert.Equal(id, (await _service.GetByIdAsync(id))!.Id);
        _clock.Advance(TimeSpan.FromMinutes(5));
        _audit.Entries.Clear();

        var result = await _service.DeleteDraftAsync(id, _doctorA);

        Assert.Equal((ResultStatus.Ok, true), (result.Status, result.Value));
        Assert.Equal<DateTime?>(new DateTime(2027, 3, 1, 10, 5, 0, DateTimeKind.Utc), _db.MedicalRecords.AsNoTracking().Single().DeletedAt);
        Assert.Null(await _service.GetByIdAsync(id));
        Assert.Empty(await _service.GetForCareTeamAsync(TeamOfDoctorA));
        Assert.Equal(new[] { "Secret diagnosis" }, (await _service.GetHistoryAsync(id))!.Select(r => r.Diagnosis).ToArray());
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal("MedicalRecord.DraftDeleted", entry.Action);
        Assert.Contains($"\"DeletedByDoctorId\":{_doctorA}", entry.Details);
        Assert.DoesNotContain("Secret", entry.Details);
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.8")]
    public async Task DeleteDraft_ByAnotherDoctor_IsForbidden_AndNothingChanges()
    {
        var id = await DraftAsync();
        _audit.Entries.Clear();

        var refused = await _service.DeleteDraftAsync(id, _doctorB);

        Assert.Equal((ResultStatus.Forbidden, "Only the doctor who wrote the draft can delete it"), (refused.Status, refused.Error));
        Assert.Null(_db.MedicalRecords.AsNoTracking().Single().DeletedAt);
        Assert.Equal(id, (await _service.GetByIdAsync(id))!.Id);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-100")]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.8")]
    public async Task DeleteDraft_SignedRecord_IsConflict_AndNotDeleted()
    {
        var id = await DraftAsync();
        Assert.True((await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA)).Success, "signing must be accepted");
        _audit.Entries.Clear();

        var refused = await _service.DeleteDraftAsync(id, _doctorA);

        Assert.Equal((ResultStatus.Conflict, "A signed medical record cannot be deleted"), (refused.Status, refused.Error));
        Assert.Null(_db.MedicalRecords.AsNoTracking().Single().DeletedAt);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.8")]
    public async Task DeletedDraft_CannotBeEditedSignedOrDeletedAgain()
    {
        var id = await DraftAsync();
        Assert.Equal(ResultStatus.Ok, (await _service.DeleteDraftAsync(id, _doctorA)).Status);
        _audit.Entries.Clear();

        var edit = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Revision = 1, Diagnosis = "Cold" }, _doctorA);
        var sign = await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA);
        var delete = await _service.DeleteDraftAsync(id, _doctorA);

        var notFound = $"Medical record with ID {id} not found";
        Assert.Equal(new[] { (ResultStatus.NotFound, notFound), (ResultStatus.NotFound, notFound), (ResultStatus.NotFound, notFound) },
            new[] { (edit.Status, edit.Error!), (sign.Status, sign.Error!), (delete.Status, delete.Error!) });
        var stored = _db.MedicalRecords.AsNoTracking().Single();
        Assert.Equal(("Flu", MedicalRecordStatus.Draft), (stored.Diagnosis!, stored.Status));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Scenario", "F-16.2")]
    public async Task WithoutDrafts_ListAndGetById_ReturnOnlySignedRecords()
    {
        var signed = await DraftAsync();
        Assert.True((await _service.SignAsync(signed, new MedicalRecordSignDto { Revision = 1 }, _doctorA)).Success, "signing must be accepted");
        var draft = await DraftAsync();

        Assert.Equal(new[] { signed }, (await _service.GetSignedOfPatientAsync(_patientId)).Select(r => r.Id).ToArray());
        Assert.Null(await _service.GetByIdAsync(draft, includeDrafts: false));
        Assert.Equal(signed, (await _service.GetByIdAsync(signed, includeDrafts: false))!.Id);
        // Positive control (rule 4): with drafts, both are listed, newest first.
        Assert.Equal(new[] { signed, draft }, (await _service.GetForCareTeamAsync(TeamOfDoctorA, _patientId)).Select(r => r.Id).Order().ToArray());
    }

    [Fact]
    [Trait("Risk", "R-101")]
    [Trait("Scenario", "F-10.2")]
    public async Task PatientList_ShowsTheSignedRecords_NewestFirst()
    {
        var older = await DraftAsync("Older");
        _clock.Advance(TimeSpan.FromHours(1));
        var newer = await DraftAsync("Newer");
        var signedOlder = await _service.SignAsync(older, new MedicalRecordSignDto { Revision = 1 }, _doctorA);
        var signedNewer = await _service.SignAsync(newer, new MedicalRecordSignDto { Revision = 1 }, _doctorA);
        Assert.Equal((ResultStatus.Ok, ResultStatus.Ok), (signedOlder.Status, signedNewer.Status)); // rule 18

        Assert.Equal(new[] { newer, older }, (await _service.GetSignedOfPatientAsync(_patientId)).Select(r => r.Id).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-053")]
    [Trait("Scenario", "F-16.1")]
    public async Task Create_WithoutAppointment_IsInvalid_AndStoresNothing()
    {
        var refused = await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA);

        Assert.Equal((ResultStatus.Invalid, "A medical record needs exactly one source: an appointment or an admission"), (refused.Status, refused.Error));
        Assert.Empty(_db.MedicalRecords);
        Assert.Empty(_audit.Entries);
    }

    // ---------- Care team (phase B, Q-139, Q-140) ----------

    [Fact]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-17.4")]
    [Trait("Scenario", "F-17.6")]
    public async Task CareTeamList_HoldsOnlyTheTeamsPatients_DraftsIncluded_DeletedLeftOut()
    {
        var signed = await DraftAsync("Signed one");
        Assert.True((await _service.SignAsync(signed, new MedicalRecordSignDto { Revision = 1 }, _doctorA)).Success, "signing must be accepted");
        _clock.Advance(TimeSpan.FromHours(1));
        var deleted = await DraftAsync("Deleted one");
        Assert.Equal(ResultStatus.Ok, (await _service.DeleteDraftAsync(deleted, _doctorA)).Status);
        _clock.Advance(TimeSpan.FromHours(1));
        var draft = await DraftAsync("Draft one");
        _clock.Advance(TimeSpan.FromHours(1));
        // The other patient was seen only by doctor B, so doctor A's team does not hold them.
        var outside = (await _service.CreateAsync(NewRecord("Outside one", _otherPatientId, _doctorB), _doctorB)).Value!.Id;

        Assert.Equal(new[] { draft, signed }, (await _service.GetForCareTeamAsync(TeamOfDoctorA)).Select(r => r.Id).ToArray());
        // A filter only narrows the team's list: another patient's records stay out.
        Assert.Empty(await _service.GetForCareTeamAsync(TeamOfDoctorA, _otherPatientId));
        Assert.Equal(new[] { draft, signed }, (await _service.GetForCareTeamAsync(TeamOfDoctorA, _patientId)).Select(r => r.Id).ToArray());
        // Positive control (rule 4): doctor B's team holds exactly the other patient's record.
        Assert.Equal(new[] { outside }, (await _service.GetForCareTeamAsync(new CareTeam(_doctorB, Array.Empty<int>()))).Select(r => r.Id).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.5")]
    public async Task CareTeamList_HoldsAPatientOfTheTeamsStay_UntilTheStayIsCancelled()
    {
        // Both patients were seen only by doctor A; the first is then admitted to a department of the asked team.
        const int ward = 77;
        var record = await DraftAsync("Of the admitted patient");
        await _service.CreateAsync(NewRecord("Of the other patient", _otherPatientId), _doctorA);
        var stay = new Admission
        {
            PatientId = _patientId, DepartmentId = ward, ResponsibleDoctorId = _doctorB, AdmittedByDoctorId = _doctorB,
            AdmittedAt = Now.UtcDateTime, CreatedAt = Now.UtcDateTime
        };
        _db.Admissions.Add(stay);
        _db.SaveChanges();
        var team = new CareTeam(null, new[] { ward });

        var whileAdmitted = (await _service.GetForCareTeamAsync(team)).Select(r => r.Id).ToArray();
        stay.Status = AdmissionStatus.Cancelled;
        _db.SaveChanges();
        var afterCancel = (await _service.GetForCareTeamAsync(team)).Select(r => r.Id).ToArray();

        Assert.Equal(new[] { record }, whileAdmitted);
        Assert.Equal(Array.Empty<int>(), afterCancel);
    }

    [Theory]
    [InlineData("signed", true, true)]
    [InlineData("signed", false, true)]
    [InlineData("draft", true, true)]
    [InlineData("draft", false, false)]
    [InlineData("deleted draft", true, true)]
    [InlineData("deleted draft", false, false)]
    [InlineData("unknown id", true, false)]
    [Trait("Risk", "R-111")]
    [Trait("Risk", "R-101")]
    [Trait("Risk", "R-105")]
    [Trait("Scenario", "F-16.2")]
    [Trait("Scenario", "F-17.12")]
    public async Task PatientOfARecord_StaffSeeDraftsAndDeletedDrafts_PatientsOnlySignedRecords(string kind, bool staffView, bool found)
    {
        var id = await DraftAsync();
        var setup = kind switch
        {
            "signed" => (await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _doctorA)).Status,
            "deleted draft" => (await _service.DeleteDraftAsync(id, _doctorA)).Status,
            _ => ResultStatus.Ok
        };
        Assert.Equal(ResultStatus.Ok, setup); // rule 18: signing or deleting was accepted
        if (kind == "unknown id") id = 999;

        Assert.Equal(found ? (int?)_patientId : null, await _service.GetPatientIdAsync(id, staffView));
    }
}
