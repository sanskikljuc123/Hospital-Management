using HospitalManagement.UnitTests.Support;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Services.Common;
using static HospitalManagement.UnitTests.Appointments.AppointmentTestBed;

namespace HospitalManagement.UnitTests.Appointments;

/// <summary>
/// A patient booking for themselves gets the standard 30-minute visit and at most 3 upcoming visits (R-089,
/// BUSINESS_FLOWS F-03.13 and F-03.14). "Upcoming" means Scheduled or Confirmed with the start still ahead.
/// The seed visits are booked by the bed's nurse, tomorrow at 09:00, 10:00 and 11:00.
/// </summary>
public sealed class PatientBookingLimitTests : IDisposable
{
    private const string DurationRule = "A patient can book only 30-minute appointments";
    private const string LimitRule = "You already have 3 upcoming appointments. Cancel one before booking another.";
    private readonly AppointmentTestBed _bed = new();

    public void Dispose() => _bed.Dispose();

    /// <summary>What a refusal must leave as it was: the appointments, the audit trail and the notifications.</summary>
    private (int Appointments, int Audit, int Notifications) Writes() =>
        (_bed.Db.Appointments.Count(), _bed.Audit.Entries.Count, _bed.Notifications.Sent.Count);

    // ---------- Duration (F-03.13) ----------

    [Theory]
    [InlineData(29)]
    [InlineData(31)]
    [InlineData(5)]
    [InlineData(480)]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.13")]
    public async Task Book_PatientOtherDurationThan30_IsInvalid_AndWritesNothing(int minutes)
    {
        _bed.User.ActAs(Roles.Patient);

        var result = await _bed.Service.CreateAsync(Booking(At(1, 9), minutes));

        Assert.Equal((ResultStatus.Invalid, DurationRule), (result.Status, result.Error));
        // Rule 5; positive control: Book_PatientWithoutDuration_IsScheduledFor30Minutes writes all three.
        Assert.Empty(_bed.Db.Appointments);
        Assert.Empty(_bed.Audit.Entries);
        Assert.Empty(_bed.Notifications.Sent);
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.13")]
    public async Task Book_PatientWithoutDuration_IsScheduledFor30Minutes()
    {
        _bed.User.ActAs(Roles.Patient);

        var result = await _bed.Service.CreateAsync(new AppointmentCreateDto
        { PatientId = _bed.PatientId, DoctorId = _bed.DoctorId, ScheduledAt = At(1, 9) });

        Assert.Equal((ResultStatus.Ok, (string?)null, 30), (result.Status, result.Error, result.Value?.DurationMinutes));
        Assert.Equal(30, _bed.Db.Appointments.Single(x => x.Id == result.Value!.Id).DurationMinutes);
        Assert.Equal(new[] { AuditActions.AppointmentCreated }, _bed.Audit.Entries.Select(e => e.Action));
        Assert.Equal(new[] { ("Scheduled", result.Value!.Id, AppointmentStatus.Scheduled) }, _bed.Notifications.Sent);
    }

    // ---------- Upcoming limit (F-03.14) ----------

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWithTwoUpcoming_IsScheduled()
    {
        await StaffBookedAsync(2);
        _bed.User.ActAs(Roles.Patient);

        var result = await _bed.Service.CreateAsync(Booking(At(2, 9)));

        Assert.Equal((ResultStatus.Ok, (string?)null), (result.Status, result.Error));
        Assert.Equal(3, _bed.Db.Appointments.Count());
    }

    [Theory]
    [InlineData(AppointmentStatus.Scheduled)]
    [InlineData(AppointmentStatus.Confirmed)]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWithThreeUpcomingScheduledOrConfirmed_IsConflict_AndWritesNothing(AppointmentStatus third)
    {
        var booked = await StaffBookedAsync(3);
        // Saved by staff for both rows (Scheduled stays Scheduled), so each row seeds the same way.
        Assert.True((await _bed.Service.UpdateAsync(booked[2].Id, UpdateOf(booked[2], third))).Success, "seed status");
        Assert.Equal(third, _bed.Db.Appointments.Single(a => a.Id == booked[2].Id).Status); // precondition (rule 18)
        _bed.User.ActAs(Roles.Patient);
        var before = (_bed.Audit.Entries.Count, _bed.Notifications.Sent.Count);

        var result = await _bed.Service.CreateAsync(Booking(At(2, 9)));

        Assert.Equal((ResultStatus.Conflict, LimitRule), (result.Status, result.Error));
        Assert.Equal(3, _bed.Db.Appointments.Count());
        Assert.Equal(before, (_bed.Audit.Entries.Count, _bed.Notifications.Sent.Count));
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWithThreeUpcomingOneCancelled_IsScheduled()
    {
        var booked = await StaffBookedAsync(3);
        Assert.True((await _bed.Service.CancelAsync(booked[1].Id)).Success, "seed cancel");
        _bed.User.ActAs(Roles.Patient);

        var result = await _bed.Service.CreateAsync(Booking(At(2, 9)));

        Assert.Equal((ResultStatus.Ok, (string?)null), (result.Status, result.Error));
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWithThreeWhereOneStartsInAMinute_IsConflict()
    {
        await StaffBookedAsync(3);
        _bed.AdvanceTo(At(1, 8, 59));
        _bed.User.ActAs(Roles.Patient);

        var writes = Writes();
        var result = await _bed.Service.CreateAsync(Booking(At(2, 9)));

        Assert.Equal((ResultStatus.Conflict, LimitRule), (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
    }

    [Theory]
    [InlineData(0)] // starts exactly now: no longer upcoming (decision 3 A)
    [InlineData(1)]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWithThreeWhereOneStartsNowOrHasStarted_IsScheduled(int minutesAfterFirstStart)
    {
        await StaffBookedAsync(3);
        _bed.AdvanceTo(At(1, 9, minutesAfterFirstStart));
        _bed.User.ActAs(Roles.Patient);

        var result = await _bed.Service.CreateAsync(Booking(At(2, 9)));

        Assert.Equal((ResultStatus.Ok, (string?)null), (result.Status, result.Error));
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWhileAnotherPatientHasThreeUpcoming_IsScheduled()
    {
        var other = new Patient
        {
            FirstName = "Other", LastName = "Patient", DateOfBirth = TestDb.DateOfBirth, Phone = TestDb.Phone,
            Email = "other@hospital.test", ServiceId = _bed.Db.Services.Single().Id
        };
        _bed.Db.Patients.Add(other);
        _bed.Db.SaveChanges();
        await StaffBookedAsync(3, other.Id);
        _bed.User.ActAs(Roles.Patient);

        var result = await _bed.Service.CreateAsync(Booking(At(2, 9)));

        Assert.Equal((ResultStatus.Ok, (string?)null), (result.Status, result.Error));
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [InlineData("offline_access")] // a Keycloak role that is not a hospital role
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_NonPatientCaller_FourthOf45Minutes_IsScheduled(string role)
    {
        await StaffBookedAsync(3);
        _bed.User.ActAs(role);

        var result = await _bed.Service.CreateAsync(Booking(At(2, 9), 45));

        Assert.Equal((ResultStatus.Ok, (string?)null, 45), (result.Status, result.Error, result.Value?.DurationMinutes));
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWhoIsAlsoStaff_FourthOf45Minutes_IsScheduled(string staffRole)
    {
        await StaffBookedAsync(3);
        _bed.User.ActAs(Roles.Patient);
        _bed.User.RoleSet.Add(staffRole);

        var result = await _bed.Service.CreateAsync(Booking(At(2, 9), 45));

        Assert.Equal((ResultStatus.Ok, (string?)null, 45), (result.Status, result.Error, result.Value?.DurationMinutes));
    }

    // ---------- Order of the checks ----------

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-03.10")]
    public async Task Book_PatientWithoutTimeZoneAndNot30_IsRefusedForTheTimeZone()
    {
        _bed.User.ActAs(Roles.Patient);

        var writes = Writes();
        var result = await _bed.Service.CreateAsync(
            Booking(DateTime.SpecifyKind(At(1, 9), DateTimeKind.Unspecified), 45));

        Assert.Equal((ResultStatus.Invalid, "scheduledAt must include a time zone: end it with Z (UTC) or an offset such as +01:00"),
            (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Risk", "R-018")]
    [Trait("Scenario", "F-03.2")]
    public async Task Book_PatientInThePastAndNot30_IsRefusedAsPast()
    {
        _bed.User.ActAs(Roles.Patient);

        var writes = Writes();
        var result = await _bed.Service.CreateAsync(Booking(At(-1, 9), 45));

        Assert.Equal((ResultStatus.Invalid, "An appointment must be scheduled in the future"), (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.13")]
    public async Task Book_PatientArchivedAndNot30_IsRefusedForTheDuration()
    {
        ArchivePatient();
        _bed.User.ActAs(Roles.Patient);

        var writes = Writes();
        var result = await _bed.Service.CreateAsync(Booking(At(1, 9), 45));

        Assert.Equal((ResultStatus.Invalid, DurationRule), (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Risk", "R-084")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientArchivedWithThreeUpcoming_IsRefusedAsArchived()
    {
        await StaffBookedAsync(3);
        ArchivePatient();
        _bed.User.ActAs(Roles.Patient);

        var writes = Writes();
        var result = await _bed.Service.CreateAsync(Booking(At(2, 9)));

        Assert.Equal((ResultStatus.Conflict, PatientRules.Archived), (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.14")]
    public async Task Book_PatientWithThreeUpcomingOnABusySlot_IsRefusedForTheLimit()
    {
        await StaffBookedAsync(3); // the doctor is busy tomorrow at 09:00
        _bed.User.ActAs(Roles.Patient);

        var writes = Writes();
        var result = await _bed.Service.CreateAsync(Booking(At(1, 9)));

        Assert.Equal((ResultStatus.Conflict, LimitRule), (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
    }

    private AppointmentCreateDto Booking(DateTime start, int minutes = 30) =>
        new() { PatientId = _bed.PatientId, DoctorId = _bed.DoctorId, ScheduledAt = start, DurationMinutes = minutes };

    private void ArchivePatient()
    {
        _bed.Db.Patients.Single(p => p.Id == _bed.PatientId).ArchivedAt = Now.UtcDateTime.AddDays(-1);
        _bed.Db.SaveChanges();
    }

    /// <summary>Booked by the bed's nurse, so the limit cannot refuse the seed: tomorrow 09:00, 10:00, …</summary>
    private async Task<List<AppointmentDto>> StaffBookedAsync(int count, int? patientId = null)
    {
        Assert.True(_bed.User.IsInRole(Roles.Nurse), "the seed must be booked by staff");
        var booked = new List<AppointmentDto>();
        for (var i = 0; i < count; i++)
        {
            var r = await _bed.Service.CreateAsync(new AppointmentCreateDto
            { PatientId = patientId ?? _bed.PatientId, DoctorId = _bed.DoctorId, ScheduledAt = At(1, 9 + i), DurationMinutes = 30 });
            Assert.True(r.Success, r.Error); // rule 18
            booked.Add(r.Value!);
        }
        return booked;
    }
}
