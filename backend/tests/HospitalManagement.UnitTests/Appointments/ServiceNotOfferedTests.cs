using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Services.Common;
using static HospitalManagement.UnitTests.Appointments.AppointmentTestBed;

namespace HospitalManagement.UnitTests.Appointments;

/// <summary>
/// Nobody books, or changes a visit to, a service the chosen doctor does not offer (R-139). A visit keeps the doctor and
/// service it already has when the doctor stops offering it.
/// </summary>
public sealed class ServiceNotOfferedTests : IDisposable
{
    private const string Refusal = "This doctor does not offer this service. Choose another service or another doctor.";
    private const string Inactive = "This doctor takes no new appointments. Choose another doctor.";

    private readonly AppointmentTestBed _bed = new();
    private readonly int _dropped; // the other doctor offers it; the doctor did until StopOffering
    private readonly int _offered; // only the doctor offers it

    public ServiceNotOfferedTests()
    {
        _dropped = _bed.Db.Services.Single().Id;
        _offered = _bed.Db.AddService("Offered service").Id;
        _bed.Offer(_bed.DoctorId, _dropped);
        _bed.Offer(_bed.DoctorId, _offered);
        _bed.Offer(_bed.OtherDoctorId, _dropped);
    }

    public void Dispose() => _bed.Dispose();

    /// <summary>
    /// The doctor's visit with the service they then stop offering, and one with a service they still offer. The first is
    /// also "another appointment with exactly this doctor and service", which must not let a new one through.
    /// </summary>
    private async Task<(AppointmentDto Kept, AppointmentDto Own)> VisitsAsync()
    {
        var kept = await _bed.BookAsync(At(2, 9), serviceId: _dropped);
        var own = await _bed.BookAsync(At(3, 9), serviceId: _offered);
        _bed.StopOffering(_bed.DoctorId, _dropped);
        return (kept, own);
    }

    private AppointmentCreateDto Booking(int doctorId, int? serviceId, DateTime start) =>
        new() { PatientId = _bed.PatientId, DoctorId = doctorId, ServiceId = serviceId, ScheduledAt = start, DurationMinutes = 30 };

    private List<string> Stored() => _bed.Db.Appointments.AsNoTracking().OrderBy(a => a.Id).AsEnumerable()
        .Select(a => $"{a.Id} doctor {a.DoctorId} service {a.ServiceId} {a.ScheduledAt:O} {a.DurationMinutes} min {a.Status} v{a.Version}")
        .ToList();

    private List<string> StoredBeforeTheAct()
    {
        _bed.Audit.Entries.Clear();
        _bed.Notifications.Sent.Clear();
        return Stored();
    }

    private void AssertNothingHappened(List<string> before)
    {
        Assert.Equal(before, Stored());
        Assert.Empty(_bed.Audit.Entries);
        Assert.Empty(_bed.Notifications.Sent);
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [InlineData(Roles.Patient)]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-03.17")]
    public async Task Book_ServiceTheDoctorDoesNotOffer_IsConflictWithTheReason_AndCreatesNothing(string role)
    {
        await VisitsAsync(); // positive control: the same doctor and service were booked while offered
        _bed.User.ActAs(role);
        var before = StoredBeforeTheAct();

        var result = await _bed.Service.CreateAsync(Booking(_bed.DoctorId, _dropped, At(5, 9)));

        Assert.Equal((ResultStatus.Conflict, Refusal), (result.Status, result.Error));
        AssertNothingHappened(before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-03.17")]
    public async Task Book_WithoutAService_IsScheduled(bool doctorOffersServices)
    {
        var doctorId = doctorOffersServices ? _bed.DoctorId : _bed.Db.AddDoctor("Without services").Id;

        var result = await _bed.Service.CreateAsync(Booking(doctorId, serviceId: null, At(5, 9)));

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        var stored = Assert.Single(_bed.Db.Appointments.AsNoTracking());
        Assert.Equal((doctorId, (int?)null, AppointmentStatus.Scheduled), (stored.DoctorId, stored.ServiceId, stored.Status));
    }

    [Theory]
    [InlineData("change the service")]
    [InlineData("give to the doctor")]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-05.8")]
    public async Task Change_ToAServiceTheDoctorDoesNotOffer_IsConflictWithTheReason_AndChangesNothing(string action)
    {
        var (_, own) = await VisitsAsync();
        var ofOther = await _bed.BookAsync(At(4, 9), doctorId: _bed.OtherDoctorId, serviceId: _dropped);
        var (visit, update) = action switch
        {
            "change the service" => (own, UpdateOf(own, own.Status)),
            "give to the doctor" => (ofOther, UpdateOf(ofOther, ofOther.Status)),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "unknown action")
        };
        (update.DoctorId, update.ServiceId) = (_bed.DoctorId, _dropped); // each action changes exactly one of the two
        var before = StoredBeforeTheAct();

        var result = await _bed.Service.UpdateAsync(visit.Id, update);

        // Positive control: InactiveDoctorTests.Appointment_ForADoctorWithAnActiveAccount_IsAccepted makes both changes.
        Assert.Equal((ResultStatus.Conflict, Refusal), (result.Status, result.Error));
        AssertNothingHappened(before);
    }

    // Every row asks for a service the doctor does not offer; the visit of the setup is on day 2 at 09:00.
    [Theory]
    [InlineData(false, null, 5, ResultStatus.Conflict, Inactive)]
    [InlineData(true, 999, 5, ResultStatus.Invalid, "Service with ID 999 not found")]
    [InlineData(true, null, 2, ResultStatus.Conflict, Refusal)] // the slot is taken too
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-03.17")]
    public async Task Book_NotOfferedAndAnotherReason_ReportsTheFirstInTheFixedOrder(bool active, int? unknownService, int day,
        ResultStatus status, string expected)
    {
        await VisitsAsync();
        _bed.SetAccount(_bed.DoctorId, isActive: active);
        var before = StoredBeforeTheAct();

        var result = await _bed.Service.CreateAsync(Booking(_bed.DoctorId, unknownService ?? _dropped, At(day, 9)));

        Assert.Equal((status, expected), (result.Status, result.Error));
        AssertNothingHappened(before);
    }

    // The visit is on day 2 at 09:00: day 1 is before it, day 2 at 10:00 after its start.
    [Theory]
    [InlineData(AppointmentStatus.Scheduled, 1)] // only the notes
    [InlineData(AppointmentStatus.Confirmed, 1)]
    [InlineData(AppointmentStatus.Cancelled, 1)]
    [InlineData(AppointmentStatus.Completed, 2)]
    [InlineData(AppointmentStatus.NoShow, 2)]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-05.9")]
    public async Task KeptVisit_ServiceNoLongerOffered_CanStillBeWorkedWith(AppointmentStatus status, int day)
    {
        var (kept, _) = await VisitsAsync();
        _bed.User.ActAs(Roles.Doctor); // the only role that may set Completed
        _bed.AdvanceTo(At(day, 10));
        var update = UpdateOf(kept, status);
        update.Notes = "Synthetic note";

        var result = await _bed.Service.UpdateAsync(kept.Id, update);

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        var stored = _bed.Db.Appointments.AsNoTracking().Single(a => a.Id == kept.Id);
        Assert.Equal((status, "Synthetic note", _bed.DoctorId, (int?)_dropped),
            (stored.Status, stored.Notes, stored.DoctorId, stored.ServiceId));
    }

    [Theory]
    [InlineData(14, 30)]
    [InlineData(9, 45)]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-05.9")]
    public async Task Move_KeptServiceNoLongerOffered_IsStored(int hour, int minutes)
    {
        var (kept, _) = await VisitsAsync();
        var update = UpdateOf(kept, kept.Status);
        (update.ScheduledAt, update.DurationMinutes) = (At(2, hour), minutes);

        var result = await _bed.Service.UpdateAsync(kept.Id, update);

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        var stored = _bed.Db.Appointments.AsNoTracking().Single(a => a.Id == kept.Id);
        Assert.Equal((At(2, hour), minutes, _bed.DoctorId, (int?)_dropped),
            (stored.ScheduledAt, stored.DurationMinutes, stored.DoctorId, stored.ServiceId));
    }

    [Fact]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-05.9")]
    public async Task Reopen_KeptServiceNoLongerOffered_IsScheduledAgain()
    {
        var (kept, _) = await VisitsAsync();
        Assert.Equal(ResultStatus.Ok, (await _bed.Service.CancelAsync(kept.Id)).Status); // setup (rule 18)

        var result = await _bed.Service.CorrectStatusAsync(kept.Id,
            new AppointmentStatusCorrectionDto { Status = AppointmentStatus.Scheduled, Reason = "Synthetic reason" });

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        var stored = _bed.Db.Appointments.AsNoTracking().Single(a => a.Id == kept.Id);
        Assert.Equal((AppointmentStatus.Scheduled, _bed.DoctorId, (int?)_dropped), (stored.Status, stored.DoctorId, stored.ServiceId));
    }
}
