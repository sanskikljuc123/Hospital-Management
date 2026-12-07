using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Services.Common;
using Services.MedicalRecordService;

namespace HospitalManagement.UnitTests.MedicalRecords;

/// <summary>Record author, revisions and audit (BUSINESS_FLOWS F-08, F-09; R-010, R-011, R-013).</summary>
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

    [Fact]
    [Trait("Risk", "R-010")]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-08.1")]
    public async Task Create_AuthorIsTheGivenDoctor_AndRevisionOneIsStored()
    {
        var result = await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA);

        Assert.True(result.Success, result.Error);
        Assert.Equal(_doctorA, result.Value!.DoctorId);
        Assert.Equal(1, result.Value.Revision);
        var revision = Assert.Single(_db.MedicalRecordRevisions);
        Assert.Equal((1, "Flu", _doctorA, "doctor.one", Now.UtcDateTime, ""),
            (revision.Revision, revision.Diagnosis, revision.EditedByDoctorId, revision.EditedByUserName, revision.EditedAt, revision.ChangedFields));
    }

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-042")]
    public async Task Create_IsAudited_WithoutClinicalContent()
    {
        await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Secret diagnosis" }, _doctorA);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(AuditActions.MedicalRecordCreated, entry.Action);
        Assert.Equal(_db.MedicalRecords.Single().Id.ToString(System.Globalization.CultureInfo.InvariantCulture), entry.EntityId);
        Assert.DoesNotContain("Secret diagnosis", entry.Details);
        Assert.DoesNotContain("Secret", entry.Details);
    }

    [Fact]
    [Trait("Scenario", "F-08.6")]
    [Trait("Risk", "R-076")]
    public async Task Create_UnknownPatient_IsInvalid_AndStoresNothing()
    {
        var result = await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = 999, Diagnosis = "Flu" }, _doctorA);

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

    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-09.1")]
    public async Task Update_ByAnotherDoctor_AddsRevisionWithEditorAndChangedFields()
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA)).Value!.Id;
        _clock.Advance(TimeSpan.FromHours(2));
        _caller.UserName = "doctor.two";

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Diagnosis = "Pneumonia", Notes = "X-ray" }, _doctorB);

        Assert.Equal((_doctorA, _doctorB, 2), (result.Value!.DoctorId, result.Value.LastEditedByDoctorId!.Value, result.Value.Revision));
        var latest = await _db.MedicalRecordRevisions.OrderBy(r => r.Revision).LastAsync();
        Assert.Equal((2, "Pneumonia", _doctorB, "doctor.two", "Diagnosis,Notes"),
            (latest.Revision, latest.Diagnosis, latest.EditedByDoctorId, latest.EditedByUserName, latest.ChangedFields));
        Assert.Equal(Now.UtcDateTime.AddHours(2), latest.EditedAt);
        // The first version is kept unchanged.
        Assert.Equal("Flu", (await _db.MedicalRecordRevisions.SingleAsync(r => r.Revision == 1)).Diagnosis);
    }

    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-09.2")]
    public async Task Update_WithoutChanges_AddsNoRevisionAndNoAuditEntry()
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA)).Value!.Id;
        _audit.Entries.Clear();

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Diagnosis = "Flu" }, _doctorB);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, await _db.MedicalRecordRevisions.CountAsync());
        Assert.Empty(_audit.Entries);
        Assert.Null(result.Value!.LastEditedByDoctorId);
    }

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-042")]
    public async Task Update_IsAudited_WithFieldNamesOnly()
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA)).Value!.Id;

        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Diagnosis = "Confidential", Treatment = "Rest" }, _doctorB);

        var entry = _audit.Entries.Last();
        Assert.Equal(AuditActions.MedicalRecordUpdated, entry.Action);
        Assert.Contains("Diagnosis", entry.Details);
        Assert.Contains("Treatment", entry.Details);
        Assert.DoesNotContain("Confidential", entry.Details);
        Assert.DoesNotContain("Rest", entry.Details);
    }

    [Fact]
    [Trait("Risk", "R-076")]
    public async Task Update_UnknownRecord_IsNotFound()
    {
        Assert.Equal(ResultStatus.NotFound,
            (await _service.UpdateAsync(999, new MedicalRecordUpdateDto { Diagnosis = "Flu" }, _doctorA)).Status);
        Assert.Empty(_db.MedicalRecords);
        Assert.Empty(_db.MedicalRecordRevisions);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-011")]
    [Trait("Scenario", "F-09.4")]
    public async Task History_ListsEveryVersionOldestFirst_AndIsNullForUnknownRecord()
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "v1" }, _doctorA)).Value!.Id;
        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Diagnosis = "v2" }, _doctorB);
        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Diagnosis = "v3" }, _doctorA);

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
    [Trait("Risk", "R-001")]
    public async Task List_FiltersByPatient_NewestFirst()
    {
        var first = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "first" }, _doctorA)).Value!.Id;
        _clock.Advance(TimeSpan.FromHours(1));
        var second = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "second" }, _doctorA)).Value!.Id;
        _clock.Advance(TimeSpan.FromHours(1));
        var other = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _otherPatientId, Diagnosis = "other" }, _doctorA)).Value!.Id;

        Assert.Equal(new[] { second, first }, (await _service.GetAllAsync(_patientId)).Select(r => r.Id).ToArray());
        Assert.Equal(new[] { other, second, first }, (await _service.GetAllAsync()).Select(r => r.Id).ToArray());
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

    [Fact]
    [Trait("Risk", "R-011")]
    public async Task Update_AuditCarriesTheNewRevisionNumberAndEditor()
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA)).Value!.Id;

        await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Diagnosis = "Cold" }, _doctorB);

        var details = _audit.Entries.Last().Details;
        Assert.Contains("\"Revision\":2", details);
        Assert.Contains($"\"EditedByDoctorId\":{_doctorB}", details);
    }

    [Fact]
    [Trait("Risk", "R-011")]
    public async Task LastEditor_IsEmptyBeforeTheFirstEdit_AndNamedAfter()
    {
        var created = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA)).Value!;
        Assert.Null(created.LastEditedByDoctorName);

        var edited = (await _service.UpdateAsync(created.Id, new MedicalRecordUpdateDto { Diagnosis = "Cold" }, _doctorB)).Value!;

        Assert.Equal("Test B", edited.LastEditedByDoctorName);
    }

    // ---------- Archived patients (RISK_REGISTER Q-095 J) ----------

    [Fact]
    [Trait("Risk", "R-085")]
    public async Task Create_ForAnArchivedPatient_IsConflict_AndStoresNothing()
    {
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Now.UtcDateTime.AddDays(-1);
        await _db.SaveChangesAsync();

        var refused = await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA);
        // Positive control: the same record for an active patient is stored (rule 4).
        var stored = await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _otherPatientId, Diagnosis = "Flu" }, _doctorA);

        Assert.Equal((ResultStatus.Conflict, "The patient is archived."), (refused.Status, refused.Error));
        Assert.Equal(new[] { _otherPatientId }, _db.MedicalRecords.Select(m => m.PatientId).ToArray());
        Assert.Equal(new[] { stored.Value!.Id }, _db.MedicalRecordRevisions.Select(r => r.MedicalRecordId).ToArray());
        Assert.Equal(new[] { AuditActions.MedicalRecordCreated }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-085")]
    public async Task Update_ARecordOfAnArchivedPatient_IsStillApplied()
    {
        var id = (await _service.CreateAsync(new MedicalRecordCreateDto { PatientId = _patientId, Diagnosis = "Flu" }, _doctorA)).Value!.Id;
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Now.UtcDateTime;
        await _db.SaveChangesAsync();

        var result = await _service.UpdateAsync(id, new MedicalRecordUpdateDto { Diagnosis = "Pneumonia" }, _doctorB);

        Assert.Equal((ResultStatus.Ok, "Pneumonia"), (result.Status, _db.MedicalRecords.AsNoTracking().Single().Diagnosis));
    }
}
