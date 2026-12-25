using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Services.Common;
using static HospitalManagement.UnitTests.Appointments.AppointmentTestBed;

namespace HospitalManagement.UnitTests.Appointments;

/// <summary>
/// Every appointment carries a version; a save names the version it was based on, and a save on any other
/// version is refused, so a colleague's change is never overwritten without being seen (R-088, F-04.5).
/// Each stored change raises the version by one; a refused change keeps it.
/// </summary>
public sealed class AppointmentVersionTests : IDisposable
{
    private const string Stale = "Someone else changed this appointment in the meantime. Reload it and try again.";
    private readonly AppointmentTestBed _bed = new();

    public void Dispose() => _bed.Dispose();

    private int StoredVersion(int id) => _bed.Db.Appointments.Single(x => x.Id == id).Version;

    /// <summary>What a refusal must leave as it was besides the appointment: the audit trail and the notifications.</summary>
    private (int Audit, int Notifications) Writes() => (_bed.Audit.Entries.Count, _bed.Notifications.Sent.Count);

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task Book_NewAppointment_HasVersion1()
    {
        var a = await _bed.BookAsync(At(1, 9));

        Assert.Equal((1, 1), (a.Version, StoredVersion(a.Id)));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task Update_CurrentVersion_IsSaved_AndRaisesTheVersionByOne()
    {
        var a = await _bed.BookAsync(At(1, 9));

        var result = await _bed.Service.UpdateAsync(a.Id, UpdateOf(a, AppointmentStatus.Confirmed));

        Assert.Equal((ResultStatus.Ok, AppointmentStatus.Confirmed), (result.Status, result.Value?.Status));
        Assert.Equal((2, 2), (result.Value!.Version, StoredVersion(a.Id)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task Update_StaleVersion_IsConflict_AndChangesNothing(int sent)
    {
        var a = await _bed.BookAsync(At(1, 9));
        var confirmed = (await _bed.Service.UpdateAsync(a.Id, UpdateOf(a, AppointmentStatus.Confirmed))).Value!;
        Assert.Equal(2, confirmed.Version); // precondition: a colleague's save raised it (rule 18)
        var before = (_bed.Audit.Entries.Count, _bed.Notifications.Sent.Count);
        var update = UpdateOf(confirmed, AppointmentStatus.Scheduled);
        update.Notes = "Overwrite";
        update.Version = sent;

        var result = await _bed.Service.UpdateAsync(a.Id, update);

        Assert.Equal((ResultStatus.Conflict, Stale), (result.Status, result.Error));
        var stored = _bed.Db.Appointments.Single(x => x.Id == a.Id);
        Assert.Equal((AppointmentStatus.Confirmed, (string?)null, 2), (stored.Status, stored.Notes, stored.Version));
        Assert.Equal(before, (_bed.Audit.Entries.Count, _bed.Notifications.Sent.Count));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-07.2")]
    public async Task Update_RefusedByAnotherRule_KeepsTheVersion()
    {
        var a = await _bed.BookAsync(At(1, 9));
        _bed.AdvanceTo(At(1, 9, 5));

        var writes = Writes();
        var refused = await _bed.Service.UpdateAsync(a.Id, UpdateOf(a, AppointmentStatus.Completed));

        Assert.Equal((ResultStatus.Forbidden, "Only a doctor can mark an appointment as Completed"), (refused.Status, refused.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
        Assert.Equal(1, StoredVersion(a.Id));
        // Positive control (rule 4): the same version 1 is still current, so a doctor's save goes through.
        _bed.User.ActAs(Roles.Doctor);
        var saved = await _bed.Service.UpdateAsync(a.Id, UpdateOf(a, AppointmentStatus.Completed));
        Assert.Equal((ResultStatus.Ok, 2), (saved.Status, saved.Value?.Version));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Risk", "R-014")]
    [Trait("Scenario", "F-04.5")]
    public async Task Update_NotesOfCompletedVisitWithCurrentVersion_IsSaved_AndRaisesIt()
    {
        var completed = await CompletedAsync();
        var update = UpdateOf(completed, AppointmentStatus.Completed);
        update.Notes = "Synthetic follow-up note";

        var result = await _bed.Service.UpdateAsync(completed.Id, update);

        Assert.Equal((ResultStatus.Ok, 3, 3), (result.Status, result.Value?.Version, StoredVersion(completed.Id)));
        Assert.Equal("Synthetic follow-up note", _bed.Db.Appointments.Single(x => x.Id == completed.Id).Notes);
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task Update_NotesOfCompletedVisitWithStaleVersion_IsConflict_AndKeepsTheNotes()
    {
        var completed = await CompletedAsync();
        var update = UpdateOf(completed, AppointmentStatus.Completed);
        update.Notes = "Synthetic follow-up note";
        update.Version = 1;

        var writes = Writes();
        var result = await _bed.Service.UpdateAsync(completed.Id, update);

        Assert.Equal((ResultStatus.Conflict, Stale), (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
        var stored = _bed.Db.Appointments.Single(x => x.Id == completed.Id);
        Assert.Equal(((string?)null, 2), (stored.Notes, stored.Version));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task Update_UnknownId_IsNotFound_WhateverTheVersion()
    {
        var update = new AppointmentUpdateDto
        { Version = 7, DoctorId = _bed.DoctorId, ScheduledAt = At(1, 9), DurationMinutes = 30, Status = AppointmentStatus.Confirmed };

        var result = await _bed.Service.UpdateAsync(999, update);

        Assert.Equal((ResultStatus.NotFound, "Appointment with ID 999 not found"), (result.Status, result.Error));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-06.1")]
    public async Task Cancel_BeforeStart_RaisesTheVersionByOne()
    {
        var a = await _bed.BookAsync(At(1, 9));

        var result = await _bed.Service.CancelAsync(a.Id);

        Assert.Equal((ResultStatus.Ok, 2, 2), (result.Status, result.Value?.Version, StoredVersion(a.Id)));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-06.2")]
    public async Task Cancel_AfterStart_IsRefused_AndKeepsTheVersion()
    {
        var a = await _bed.BookAsync(At(1, 9));
        _bed.AdvanceTo(At(1, 9, 5));

        var writes = Writes();
        var result = await _bed.Service.CancelAsync(a.Id);

        Assert.Equal((ResultStatus.Conflict, "An appointment that has started cannot be cancelled; set it to Completed or NoShow"),
            (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
        Assert.Equal(1, StoredVersion(a.Id));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-11.2")]
    public async Task CorrectStatus_ReopenCancelled_RaisesTheVersionByOne()
    {
        var a = await _bed.BookAsync(At(1, 9));
        Assert.Equal(2, (await _bed.Service.CancelAsync(a.Id)).Value!.Version); // precondition (rule 18)
        _bed.User.ActAs(Roles.Admin);

        var result = await _bed.Service.CorrectStatusAsync(a.Id,
            new AppointmentStatusCorrectionDto { Status = AppointmentStatus.Scheduled, Reason = "Cancelled by mistake" });

        Assert.Equal((ResultStatus.Ok, 3, 3), (result.Status, result.Value?.Version, StoredVersion(a.Id)));
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-11.3")]
    public async Task CorrectStatus_ReopenAfterStart_IsRefused_AndKeepsTheVersion()
    {
        var a = await _bed.BookAsync(At(1, 9));
        Assert.Equal(2, (await _bed.Service.CancelAsync(a.Id)).Value!.Version); // precondition (rule 18)
        _bed.AdvanceTo(At(1, 9, 5));
        _bed.User.ActAs(Roles.Admin);

        var writes = Writes();
        var result = await _bed.Service.CorrectStatusAsync(a.Id,
            new AppointmentStatusCorrectionDto { Status = AppointmentStatus.Scheduled, Reason = "Cancelled by mistake" });

        Assert.Equal((ResultStatus.Conflict, "A cancelled appointment that has already started cannot be reopened"),
            (result.Status, result.Error));
        Assert.Equal(writes, Writes()); // rule 5: the refusal wrote nothing
        Assert.Equal(2, StoredVersion(a.Id));
    }

    /// <summary>Booked, started and completed by a doctor: version 2, no notes.</summary>
    private async Task<AppointmentDto> CompletedAsync()
    {
        var a = await _bed.BookAsync(At(1, 9));
        _bed.AdvanceTo(At(1, 9, 5));
        _bed.User.ActAs(Roles.Doctor);
        var result = await _bed.Service.UpdateAsync(a.Id, UpdateOf(a, AppointmentStatus.Completed));
        Assert.True(result.Success, result.Error); // rule 18
        Assert.Equal(2, result.Value!.Version);
        return result.Value;
    }
}
