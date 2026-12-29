using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace HospitalManagement.UnitTests.Appointments;

/// <summary>The API sends an appointment's notes to staff only (RISK_REGISTER Q-214).</summary>
public class AppointmentNotesTests
{
    private const string Note = "Synthetic staff note";

    [Theory]
    [InlineData("Patient", null)]
    [InlineData("Admin", Note)]
    [InlineData("Doctor", Note)]
    [InlineData("Nurse", Note)]
    [InlineData("Patient,Nurse", Note)]
    [Trait("Risk", "R-169")]
    [Trait("Scenario", "F-10.8")]
    public async Task GetAppointment_ByRole_ReturnsNotesToStaffOnly(string roles, string? expected)
    {
        using var bed = new AppointmentTestBed();
        var booked = await bed.BookAsync(AppointmentTestBed.At(7, 9));
        var update = AppointmentTestBed.UpdateOf(booked, AppointmentStatus.Scheduled);
        update.Notes = Note;
        var saved = await bed.Service.UpdateAsync(booked.Id, update);
        Assert.True(saved.Success, saved.Error);
        // Positive control (rule 4): the note is stored, whoever reads it.
        Assert.Equal(Note, (await bed.Db.Appointments.AsNoTracking().SingleAsync()).Notes);
        bed.User.RoleSet.Clear();
        bed.User.RoleSet.UnionWith(roles.Split(','));

        var listed = Assert.Single(await bed.Service.GetAllAsync());
        var byId = await bed.Service.GetByIdAsync(booked.Id);

        Assert.Equal((booked.Id, expected), (listed.Id, listed.Notes));
        Assert.Equal((booked.Id, expected), (byId!.Id, byId.Notes));
    }
}
