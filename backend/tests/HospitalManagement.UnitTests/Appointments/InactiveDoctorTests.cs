using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.Common;
using static HospitalManagement.UnitTests.Appointments.AppointmentTestBed;

namespace HospitalManagement.UnitTests.Appointments;

/// <summary>
/// A doctor whose account is deactivated takes no new appointments (R-055, BUSINESS_FLOWS F-12.2): nothing is booked, moved,
/// given to them, reopened or confirmed; what exists can still be closed or given to another doctor.
/// </summary>
public sealed class InactiveDoctorTests : IDisposable
{
    private const string Refusal = "This doctor takes no new appointments. Choose another doctor.";
    private readonly AppointmentTestBed _bed = new();

    public void Dispose() => _bed.Dispose();

    /// <summary>The doctor's Scheduled visit, a Scheduled one with the other doctor, and the doctor's Cancelled one.</summary>
    private sealed record Visits(AppointmentDto Own, AppointmentDto OfOther, AppointmentDto Cancelled);

    private async Task<Visits> VisitsAsync()
    {
        _bed.Offer(_bed.DoctorId, _bed.Db.Services.Single().Id); // "change the service" needs one the doctor offers (R-139)
        var own = await _bed.BookAsync(At(2, 9));
        var ofOther = await _bed.BookAsync(At(3, 9), doctorId: _bed.OtherDoctorId);
        var cancelled = await _bed.BookAsync(At(4, 9));
        Assert.Equal(ResultStatus.Ok, (await _bed.Service.CancelAsync(cancelled.Id)).Status); // setup (rule 18)
        return new Visits(own, ofOther, cancelled);
    }

    private static AppointmentUpdateDto Change(AppointmentDto a, Action<AppointmentUpdateDto> change, AppointmentStatus? status = null)
    {
        var dto = UpdateOf(a, status ?? a.Status);
        change(dto);
        return dto;
    }

    private AppointmentCreateDto Booking(DateTime start, int? serviceId = null) =>
        new() { PatientId = _bed.PatientId, DoctorId = _bed.DoctorId, ServiceId = serviceId, ScheduledAt = start, DurationMinutes = 30 };

    private Task<ServiceResult<AppointmentDto>> ArrangeAsync(string action, Visits v) => action switch
    {
        "book" => _bed.Service.CreateAsync(Booking(At(5, 9))),
        "move the time" => _bed.Service.UpdateAsync(v.Own.Id, Change(v.Own, d => d.ScheduledAt = At(2, 14))),
        "change the service" => _bed.Service.UpdateAsync(v.Own.Id, Change(v.Own, d => d.ServiceId = _bed.Db.Services.Single().Id)),
        "change the duration" => _bed.Service.UpdateAsync(v.Own.Id, Change(v.Own, d => d.DurationMinutes = 45)),
        "give to the doctor" => _bed.Service.UpdateAsync(v.OfOther.Id, Change(v.OfOther, d => d.DoctorId = _bed.DoctorId)),
        "reopen" => _bed.Service.CorrectStatusAsync(v.Cancelled.Id,
            new AppointmentStatusCorrectionDto { Status = AppointmentStatus.Scheduled, Reason = "Synthetic reason" }),
        "confirm" => _bed.Service.UpdateAsync(v.Own.Id, UpdateOf(v.Own, AppointmentStatus.Confirmed)),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "unknown action")
    };

    private List<string> Stored() => _bed.Db.Appointments.AsNoTracking().OrderBy(a => a.Id).AsEnumerable()
        .Select(a => $"{a.Id} doctor {a.DoctorId} service {a.ServiceId} {a.ScheduledAt:O} {a.DurationMinutes} min {a.Status} v{a.Version}")
        .ToList();

    [Theory]
    [InlineData("book", Roles.Doctor)]
    [InlineData("move the time", Roles.Doctor)]
    [InlineData("change the service", Roles.Doctor)]
    [InlineData("change the duration", Roles.Doctor)]
    [InlineData("give to the doctor", Roles.Doctor)]
    [InlineData("reopen", Roles.Doctor)]
    [InlineData("confirm", Roles.Doctor)]
    [InlineData("book", Roles.Patient)] // the link decides, not the role of the last sign-in (Q-147 4)
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task Appointment_ForAnInactiveDoctor_IsConflictWithTheReason_AndChangesNothing(string action, string role)
    {
        var visits = await VisitsAsync();
        _bed.SetAccount(_bed.DoctorId, isActive: false, role);
        var before = Stored();
        _bed.Audit.Entries.Clear();
        _bed.Notifications.Sent.Clear();

        var result = await ArrangeAsync(action, visits);

        Assert.Equal((ResultStatus.Conflict, Refusal), (result.Status, result.Error));
        // Rule 5; positive control: Appointment_ForADoctorWithAnActiveAccount_IsAccepted runs the same actions.
        Assert.Equal(before, Stored());
        Assert.Empty(_bed.Audit.Entries);
        Assert.Empty(_bed.Notifications.Sent);
    }

    [Theory]
    [InlineData("book", 5, 9, 30, false, AppointmentStatus.Scheduled)]
    [InlineData("move the time", 2, 14, 30, false, AppointmentStatus.Scheduled)]
    [InlineData("change the service", 2, 9, 30, true, AppointmentStatus.Scheduled)]
    [InlineData("change the duration", 2, 9, 45, false, AppointmentStatus.Scheduled)]
    [InlineData("give to the doctor", 3, 9, 30, false, AppointmentStatus.Scheduled)]
    [InlineData("reopen", 4, 9, 30, false, AppointmentStatus.Scheduled)]
    [InlineData("confirm", 2, 9, 30, false, AppointmentStatus.Confirmed)]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task Appointment_ForADoctorWithAnActiveAccount_IsAccepted(string action, int day, int hour, int minutes,
        bool withService, AppointmentStatus status)
    {
        var visits = await VisitsAsync();
        _bed.SetAccount(_bed.DoctorId, isActive: true);

        var result = await ArrangeAsync(action, visits);

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        var stored = _bed.Db.Appointments.AsNoTracking().Single(a => a.Id == result.Value!.Id);
        Assert.Equal((_bed.DoctorId, At(day, hour), minutes, withService, status),
            (stored.DoctorId, stored.ScheduledAt, stored.DurationMinutes, stored.ServiceId.HasValue, stored.Status));
    }

    [Theory]
    [InlineData("archived patient", "The patient is archived.")]
    [InlineData("patient at the limit", "You already have 3 upcoming appointments. Cancel one before booking another.")]
    [InlineData("unknown service", Refusal)]
    [InlineData("busy slot", Refusal)]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task Book_InactiveDoctorAndAnotherReason_ReportsTheFirstInTheFixedOrder(string other, string expected)
    {
        await _bed.BookAsync(At(1, 9));
        await _bed.BookAsync(At(1, 10), doctorId: _bed.OtherDoctorId);
        await _bed.BookAsync(At(1, 11), doctorId: _bed.OtherDoctorId);
        _bed.SetAccount(_bed.DoctorId, isActive: false);
        if (other == "archived patient") _bed.Db.Patients.Single(p => p.Id == _bed.PatientId).ArchivedAt = Now.UtcDateTime;
        if (other == "patient at the limit") _bed.User.ActAs(Roles.Patient);
        await _bed.Db.SaveChangesAsync();
        _bed.Audit.Entries.Clear();
        _bed.Notifications.Sent.Clear();

        var result = await _bed.Service.CreateAsync(other switch
        {
            "unknown service" => Booking(At(2, 9), serviceId: 999),
            "busy slot" => Booking(At(1, 9)),
            _ => Booking(At(2, 9))
        });

        Assert.Equal((ResultStatus.Conflict, expected), (result.Status, result.Error));
        Assert.Equal(3, _bed.Db.Appointments.Count()); // rule 5: the three of the setup
        Assert.Empty(_bed.Audit.Entries);
        Assert.Empty(_bed.Notifications.Sent);
    }

    // The visit is on day 2 at 09:00; a started one is closed at 10:00 that day.
    [Theory]
    [InlineData("cancel", AppointmentStatus.Cancelled)]
    [InlineData("complete", AppointmentStatus.Completed)]
    [InlineData("no-show", AppointmentStatus.NoShow)]
    [InlineData("notes and reason", AppointmentStatus.Scheduled)]
    [InlineData("notes of a confirmed visit", AppointmentStatus.Confirmed)]
    [InlineData("take the confirmation back", AppointmentStatus.Scheduled)]
    [InlineData("correct a no-show", AppointmentStatus.Completed)]
    [InlineData("give away with Confirmed selected", AppointmentStatus.Scheduled)]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task Appointment_OfAnInactiveDoctor_CanStillBeClosedOrGivenAway(string action, AppointmentStatus expected)
    {
        var visit = await _bed.BookAsync(At(2, 9));
        var confirmed = action is "notes of a confirmed visit" or "take the confirmation back";
        if (confirmed) visit = (await _bed.Service.UpdateAsync(visit.Id, UpdateOf(visit, AppointmentStatus.Confirmed))).Value!;
        _bed.SetAccount(_bed.DoctorId, isActive: false);
        if (action is "complete" or "no-show" or "correct a no-show") _bed.AdvanceTo(At(2, 10));
        if (action == "complete") _bed.User.ActAs(Roles.Doctor);
        if (action == "correct a no-show") _bed.Db.Appointments.Single().Status = AppointmentStatus.NoShow;
        await _bed.Db.SaveChangesAsync();

        var result = await (action switch
        {
            "cancel" => _bed.Service.CancelAsync(visit.Id),
            "correct a no-show" => _bed.Service.CorrectStatusAsync(visit.Id,
                new AppointmentStatusCorrectionDto { Status = AppointmentStatus.Completed, Reason = "Synthetic reason" }),
            "give away with Confirmed selected" => _bed.Service.UpdateAsync(visit.Id,
                Change(visit, d => d.DoctorId = _bed.OtherDoctorId, AppointmentStatus.Confirmed)),
            "notes and reason" or "notes of a confirmed visit" => _bed.Service.UpdateAsync(visit.Id,
                Change(visit, d => (d.Notes, d.Reason) = ("Synthetic note", "Synthetic visit reason"))),
            _ => _bed.Service.UpdateAsync(visit.Id, UpdateOf(visit, expected))
        });

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        var stored = _bed.Db.Appointments.AsNoTracking().Single();
        var givenAway = action.StartsWith("give away", StringComparison.Ordinal);
        var note = action.StartsWith("notes", StringComparison.Ordinal);
        Assert.Equal((expected, givenAway ? _bed.OtherDoctorId : _bed.DoctorId, note ? "Synthetic note" : null, note ? "Synthetic visit reason" : null),
            (stored.Status, stored.DoctorId, stored.Notes, stored.Reason));
    }
}
