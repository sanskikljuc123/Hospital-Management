using HospitalManagement.UnitTests.Support;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Services.Common;
using static HospitalManagement.UnitTests.Appointments.AppointmentTestBed;

namespace HospitalManagement.UnitTests.Appointments;

/// <summary>
/// Exact boundaries, queries and side effects of the appointment rules. Added after mutation testing (phase 5)
/// showed that "&lt;=" could become "&lt;" at the start time, list filters could be removed and notifications
/// dropped without any test noticing.
/// </summary>
public sealed class AppointmentBoundaryTests : IDisposable
{
    private readonly AppointmentTestBed _bed = new();

    public void Dispose() => _bed.Dispose();

    // ---------- "Has it started?" at exactly the start time ----------

    [Fact]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-07.1")]
    public async Task Complete_AtExactlyTheStartTime_IsAllowed()
    {
        var a = await _bed.BookAsync(At(1, 9));
        _bed.AdvanceTo(At(1, 9));
        _bed.User.ActAs(Roles.Doctor);

        var result = await _bed.Service.UpdateAsync(a.Id, AppointmentTestBed.UpdateOf(a, AppointmentStatus.Completed));

        Assert.Equal(AppointmentStatus.Completed, result.Value!.Status);
    }

    [Fact]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-06.2")]
    public async Task Cancel_AtExactlyTheStartTime_IsConflict()
    {
        var a = await _bed.BookAsync(At(1, 9));
        _bed.AdvanceTo(At(1, 9));

        Assert.Equal(ResultStatus.Conflict, (await _bed.Service.CancelAsync(a.Id)).Status);
        Assert.Equal(ResultStatus.Conflict,
            (await _bed.Service.UpdateAsync(a.Id, AppointmentTestBed.UpdateOf(a, AppointmentStatus.Cancelled))).Status);
    }

    [Fact]
    [Trait("Risk", "R-022")]
    [Trait("Scenario", "F-11.3")]
    public async Task Correct_ReopenAtExactlyTheStartTime_IsConflict()
    {
        var a = await _bed.BookAsync(At(1, 9));
        await _bed.Service.CancelAsync(a.Id);
        _bed.AdvanceTo(At(1, 9));

        var result = await _bed.Service.CorrectStatusAsync(a.Id,
            new AppointmentStatusCorrectionDto { Status = AppointmentStatus.Scheduled, Reason = "Cancelled by mistake" });

        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    [Trait("Risk", "R-018")]
    [Trait("Scenario", "F-05.2")]
    public async Task Move_ToExactlyNow_IsInvalid()
    {
        var a = await _bed.BookAsync(At(1, 9));
        var move = AppointmentTestBed.UpdateOf(a, AppointmentStatus.Scheduled);
        move.ScheduledAt = Now.UtcDateTime;

        Assert.Equal(ResultStatus.Invalid, (await _bed.Service.UpdateAsync(a.Id, move)).Status);
    }

    // ---------- References ----------

    [Theory]
    [InlineData("doctor")]
    [InlineData("service")]
    [Trait("Scenario", "F-03.7")]
    [Trait("Risk", "R-076")]
    public async Task Book_UnknownDoctorOrService_IsInvalid(string unknown)
    {
        var result = await _bed.Service.CreateAsync(new AppointmentCreateDto
        {
            PatientId = _bed.PatientId,
            DoctorId = unknown == "doctor" ? 999 : _bed.DoctorId,
            ServiceId = unknown == "service" ? 999 : null,
            ScheduledAt = At(1, 9), DurationMinutes = 30
        });

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Empty(_bed.Db.Appointments);
    }

    // ---------- Time kinds ----------

    [Fact]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-03.10")]
    public async Task Book_TimeWithoutTimeZone_IsInvalid_AndNothingIsBooked()
    {
        var result = await _bed.Service.CreateAsync(new AppointmentCreateDto
        {
            PatientId = _bed.PatientId, DoctorId = _bed.DoctorId,
            ScheduledAt = DateTime.SpecifyKind(At(1, 9), DateTimeKind.Unspecified), DurationMinutes = 30
        });

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Empty(_bed.Db.Appointments);
        Assert.Empty(_bed.Audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-03.10")]
    public async Task Update_TimeWithoutTimeZone_IsInvalid_AndNothingChanges()
    {
        var a = await _bed.BookAsync(At(1, 9));
        var auditBefore = _bed.Audit.Entries.Count;
        var update = AppointmentTestBed.UpdateOf(a, AppointmentStatus.Confirmed);
        update.ScheduledAt = DateTime.SpecifyKind(a.ScheduledAt, DateTimeKind.Unspecified);

        var result = await _bed.Service.UpdateAsync(a.Id, update);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        var stored = (await _bed.Db.Appointments.FindAsync(a.Id))!;
        Assert.Equal(AppointmentStatus.Scheduled, stored.Status);
        Assert.Equal(At(1, 9), stored.ScheduledAt);
        Assert.Equal(auditBefore, _bed.Audit.Entries.Count);
    }

    [Fact]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-03.10")]
    public async Task Book_UtcTime_IsStoredUnchanged()
    {
        var a = await _bed.BookAsync(DateTime.SpecifyKind(At(1, 9), DateTimeKind.Utc));

        Assert.Equal(At(1, 9), a.ScheduledAt);
        // DateTime equality ignores Kind (assertion rule 17), so the kind is asserted on its own.
        Assert.Equal(DateTimeKind.Utc, a.ScheduledAt.Kind);
    }

    [Fact]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-03.10")]
    public async Task Book_LocalTime_IsConvertedToUtc()
    {
        OutsideUtc.Require(At(1, 9));
        var local = DateTime.SpecifyKind(At(1, 9), DateTimeKind.Utc).ToLocalTime();

        var a = await _bed.BookAsync(local);

        // The unit tests run with TZ=Europe/Sarajevo (R-051, test owner P2, 2026-12-21), where ToLocalTime() moves the hour,
        // so the value fails without the conversion; on a UTC host only its Kind does (assertion rule 17).
        Assert.Equal(At(1, 9), a.ScheduledAt);
        Assert.Equal(DateTimeKind.Utc, a.ScheduledAt.Kind);
        Assert.Equal(DateTimeKind.Utc, (await _bed.Db.Appointments.FindAsync(a.Id))!.ScheduledAt.Kind);
    }

    [Fact]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-03.10")]
    public async Task Update_LocalTime_IsConvertedToUtc()
    {
        OutsideUtc.Require(At(2, 9));
        var a = await _bed.BookAsync(At(1, 9));
        var update = AppointmentTestBed.UpdateOf(a, AppointmentStatus.Scheduled);
        update.ScheduledAt = DateTime.SpecifyKind(At(2, 9), DateTimeKind.Utc).ToLocalTime();

        var result = await _bed.Service.UpdateAsync(a.Id, update);

        // As Book_LocalTime_IsConvertedToUtc: the unit tests run with TZ=Europe/Sarajevo, where the local time has other
        // digits than UTC, so a time stored without ToUniversalTime() moves by the offset (assertion rule 17).
        Assert.Equal(ResultStatus.Ok, result.Status);
        var stored = (await _bed.Db.Appointments.FindAsync(a.Id))!;
        Assert.Equal((At(2, 9), DateTimeKind.Utc, At(2, 9, 30)), (stored.ScheduledAt, stored.ScheduledAt.Kind, stored.EndsAt));
    }

    // ---------- Lists ----------

    [Fact]
    [Trait("Risk", "R-002")]
    public async Task List_FiltersByPatientDoctorAndInclusiveTimeRange_OldestFirst()
    {
        var other = new Patient { FirstName = "Other", LastName = "Patient", DateOfBirth = TestDb.DateOfBirth, Phone = TestDb.Phone, Email = "other.patient@hospital.test", ServiceId = _bed.Db.Services.First().Id };
        _bed.Db.Patients.Add(other);
        await _bed.Db.SaveChangesAsync();
        var late = await _bed.BookAsync(At(2, 10));                               // patient, doctor A
        var early = await _bed.BookAsync(At(1, 9), doctorId: _bed.OtherDoctorId); // patient, doctor B
        var foreign = await _bed.Service.CreateAsync(new AppointmentCreateDto
        { PatientId = other.Id, DoctorId = _bed.DoctorId, ScheduledAt = At(3, 9), DurationMinutes = 30 });

        Assert.Equal(new[] { early.Id, late.Id }, Ids(await _bed.Service.GetAllAsync(patientId: _bed.PatientId)));
        Assert.Equal(new[] { late.Id, foreign.Value!.Id }, Ids(await _bed.Service.GetAllAsync(doctorId: _bed.DoctorId)));
        Assert.Equal(new[] { late.Id, foreign.Value.Id }, Ids(await _bed.Service.GetAllAsync(from: At(2, 10))));
        Assert.Equal(new[] { early.Id, late.Id }, Ids(await _bed.Service.GetAllAsync(to: At(2, 10))));
        Assert.Equal(new[] { early.Id, late.Id, foreign.Value.Id }, Ids(await _bed.Service.GetAllAsync()));
    }

    [Fact]
    [Trait("Risk", "R-050")]
    [Trait("Scenario", "F-07.4")]
    public async Task List_Open_KeepsOnlyScheduledAndConfirmed()
    {
        var statuses = new[]
        {
            AppointmentStatus.Scheduled, AppointmentStatus.Confirmed, AppointmentStatus.Completed,
            AppointmentStatus.Cancelled, AppointmentStatus.NoShow
        };
        for (var i = 0; i < statuses.Length; i++)
        {
            var booked = await _bed.BookAsync(At(i + 1, 9));
            _bed.Db.Appointments.Single(a => a.Id == booked.Id).Status = statuses[i];
        }
        await _bed.Db.SaveChangesAsync();

        // Positive control (rule 4): without the filter all five are listed, as before.
        Assert.Equal(statuses, (await _bed.Service.GetAllAsync()).Select(a => a.Status).ToArray());
        Assert.Equal(new[] { AppointmentStatus.Scheduled, AppointmentStatus.Confirmed },
            (await _bed.Service.GetAllAsync(open: true)).Select(a => a.Status).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task List_DoctorInactive_KeepsOnlyDoctorsWithADeactivatedAccount()
    {
        var noAccount = await _bed.BookAsync(At(1, 9));
        var ofOther = await _bed.BookAsync(At(2, 9), doctorId: _bed.OtherDoctorId);

        // Positive control (rule 4): without the filter both are listed.
        Assert.Equal(new[] { noAccount.Id, ofOther.Id }, Ids(await _bed.Service.GetAllAsync()));
        Assert.Empty(await _bed.Service.GetAllAsync(doctorInactive: true));
        _bed.SetAccount(_bed.OtherDoctorId, isActive: true);
        Assert.Empty(await _bed.Service.GetAllAsync(doctorInactive: true));
        _bed.SetAccount(_bed.OtherDoctorId, isActive: false, Roles.Patient);
        Assert.Equal(new[] { ofOther.Id }, Ids(await _bed.Service.GetAllAsync(doctorInactive: true)));
        _bed.SetAccount(_bed.OtherDoctorId, isActive: false);
        Assert.Equal(new[] { ofOther.Id }, Ids(await _bed.Service.GetAllAsync(doctorInactive: true)));
    }

    private static int[] Ids(IEnumerable<AppointmentDto> list) => list.Select(a => a.Id).ToArray();

    // ---------- Delete ----------

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Delete_RemovesAndAudits_UnknownIsNotFound()
    {
        var a = await _bed.BookAsync(At(1, 9));

        var result = await _bed.Service.DeleteAsync(a.Id);
        Assert.Equal((ResultStatus.Ok, true), (result.Status, result.Value));
        Assert.Empty(_bed.Db.Appointments);
        var again = await _bed.Service.DeleteAsync(a.Id);
        Assert.Equal(ResultStatus.NotFound, again.Status);
        Assert.Equal($"Appointment with ID {a.Id} not found", again.Error);
        // Exactly one deletion entry, for this appointment, also after the refused second delete (assertion rules 5, 10).
        var deleted = Assert.Single(_bed.Audit.Entries, e => e.Action == AuditActions.AppointmentDeleted);
        Assert.Equal((object?)a.Id, deleted.EntityId);
        Assert.Contains($"\"PatientId\":{_bed.PatientId}", System.Text.Json.JsonSerializer.Serialize(deleted.Details));
    }

    [Fact]
    [Trait("Risk", "R-058")]
    [Trait("Scenario", "F-16.9")]
    public async Task Delete_OnlyTheAppointmentARecordDocumentsIsKept()
    {
        var documented = await _bed.BookAsync(At(1, 9));
        var other = await _bed.BookAsync(At(2, 9));
        _bed.Db.MedicalRecords.Add(new MedicalRecord
        {
            PatientId = _bed.PatientId, DoctorId = _bed.DoctorId, AppointmentId = documented.Id, Notes = "Synthetic draft",
            CreatedAt = At(1, 10)
        });
        await _bed.Db.SaveChangesAsync();
        _bed.Audit.Entries.Clear();

        var refused = await _bed.Service.DeleteAsync(documented.Id);
        var deleted = await _bed.Service.DeleteAsync(other.Id);

        Assert.Equal((ResultStatus.Conflict, "This appointment has medical records and cannot be deleted; cancel it instead if it has not started"),
            (refused.Status, refused.Error!));
        Assert.Equal((ResultStatus.Ok, true), (deleted.Status, deleted.Value));
        Assert.Equal(new[] { documented.Id }, _bed.Db.Appointments.Select(a => a.Id).ToArray());
        var entry = Assert.Single(_bed.Audit.Entries);
        Assert.Equal<(string, object?)>((AuditActions.AppointmentDeleted, other.Id), (entry.Action, entry.EntityId));
    }

    [Theory]
    [InlineData(false, "A completed appointment cannot be deleted; it is part of the patient's history.")]
    [InlineData(true, "This appointment has medical records and cannot be deleted; cancel it instead if it has not started")]
    [Trait("Risk", "R-170")]
    [Trait("Scenario", "F-16.11")]
    public async Task Delete_Completed_Returns409WithTheReason_StaysAndAuditsNothing(bool withRecord, string reason)
    {
        var a = await _bed.BookAsync(At(1, 9));
        _bed.AdvanceTo(At(1, 9));
        _bed.User.ActAs(Roles.Doctor);
        Assert.True((await _bed.Service.UpdateAsync(a.Id, UpdateOf(a, AppointmentStatus.Completed))).Success, "setup: completed"); // rule 18
        if (withRecord)
            _bed.Db.MedicalRecords.Add(new MedicalRecord
            {
                PatientId = _bed.PatientId, DoctorId = _bed.DoctorId, AppointmentId = a.Id, Notes = "Synthetic draft",
                CreatedAt = At(1, 10)
            });
        await _bed.Db.SaveChangesAsync();
        _bed.Audit.Entries.Clear();
        _bed.User.ActAs(Roles.Admin);

        var result = await _bed.Service.DeleteAsync(a.Id);

        Assert.Equal((ResultStatus.Conflict, reason), (result.Status, result.Error!));
        Assert.Equal(new[] { (a.Id, AppointmentStatus.Completed) },
            _bed.Db.Appointments.AsEnumerable().Select(x => (x.Id, x.Status)).ToArray());
        Assert.Empty(_bed.Audit.Entries); // Delete_RemovesAndAudits_UnknownIsNotFound shows the entry a delete writes (rule 4)
    }

    // Scheduled is covered by Delete_RemovesAndAudits_UnknownIsNotFound.
    [Theory]
    [InlineData(AppointmentStatus.Confirmed)]
    [InlineData(AppointmentStatus.Cancelled)]
    [InlineData(AppointmentStatus.NoShow)]
    [Trait("Risk", "R-170")]
    [Trait("Scenario", "F-16.11")]
    public async Task Delete_NotCompletedWithoutARecord_IsStillDeleted(AppointmentStatus status)
    {
        var a = await _bed.BookAsync(At(1, 9));
        _bed.Db.Appointments.Single(x => x.Id == a.Id).Status = status;
        await _bed.Db.SaveChangesAsync();
        _bed.Audit.Entries.Clear();

        var result = await _bed.Service.DeleteAsync(a.Id);

        Assert.Equal((ResultStatus.Ok, (string?)null), (result.Status, result.Error));
        Assert.Empty(_bed.Db.Appointments);
        Assert.Equal(new[] { ("Appointment.Deleted", (object?)a.Id) }, _bed.Audit.Entries.Select(e => (e.Action, (object?)e.EntityId)).ToArray());
    }

    // ---------- Notifications (ARCHITECTURE D-8: recorded with the change) ----------

    [Fact]
    [Trait("Scenario", "F-03.1")]
    [Trait("Risk", "R-042")]
    public async Task EveryChange_AsksForTheMatchingPatientNotification()
    {
        var a = await _bed.BookAsync(At(1, 9));
        await _bed.Service.UpdateAsync(a.Id, AppointmentTestBed.UpdateOf(a, AppointmentStatus.Confirmed));
        await _bed.Service.CancelAsync(a.Id);
        await _bed.Service.CorrectStatusAsync(a.Id,
            new AppointmentStatusCorrectionDto { Status = AppointmentStatus.Scheduled, Reason = "Cancelled by mistake" });

        Assert.Equal(new[]
        {
            ("Scheduled", a.Id, AppointmentStatus.Scheduled),
            ("Updated", a.Id, AppointmentStatus.Confirmed),
            ("Updated", a.Id, AppointmentStatus.Cancelled),
            ("Updated", a.Id, AppointmentStatus.Scheduled),
        }, _bed.Notifications.Sent.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-042")]
    public async Task RejectedChange_SendsNoNotification()
    {
        await _bed.BookAsync(At(1, 9));
        _bed.Notifications.Sent.Clear();

        var result = await _bed.Service.CreateAsync(new AppointmentCreateDto
        { PatientId = _bed.PatientId, DoctorId = _bed.DoctorId, ScheduledAt = At(1, 9), DurationMinutes = 30 });

        Assert.Equal(ResultStatus.Conflict, result.Status); // the change really was refused (assertion rule 18)
        Assert.Empty(_bed.Notifications.Sent);
    }
}
