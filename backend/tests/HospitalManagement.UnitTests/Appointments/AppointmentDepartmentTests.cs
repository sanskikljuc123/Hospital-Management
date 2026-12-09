using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using static HospitalManagement.UnitTests.Appointments.AppointmentTestBed;

namespace HospitalManagement.UnitTests.Appointments;

/// <summary>
/// An appointment keeps the department its doctor had when it was booked or given to that doctor; it puts the patient
/// in that department's care team (Q-140 3, R-110; BUSINESS_FLOWS F-17.14).
/// </summary>
public sealed class AppointmentDepartmentTests : IDisposable
{
    private readonly AppointmentTestBed _bed = new();
    private readonly int _cardiology, _surgery;

    public AppointmentDepartmentTests()
    {
        var cardiology = new Department { Name = "Cardiology" };
        var surgery = new Department { Name = "Surgery" };
        _bed.Db.Departments.AddRange(cardiology, surgery);
        _bed.Db.SaveChanges();
        (_cardiology, _surgery) = (cardiology.Id, surgery.Id);
    }

    public void Dispose() => _bed.Dispose();

    private void MoveDoctor(int doctorId, int? departmentId)
    {
        _bed.Db.Doctors.Single(d => d.Id == doctorId).DepartmentId = departmentId;
        _bed.Db.SaveChanges();
    }

    private int? StoredDepartment(int appointmentId) =>
        _bed.Db.Appointments.AsNoTracking().Single(a => a.Id == appointmentId).DepartmentId;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-17.14")]
    public async Task Booking_StoresTheDoctorsDepartment(bool doctorHasDepartment)
    {
        MoveDoctor(_bed.DoctorId, doctorHasDepartment ? _cardiology : null);

        var booked = await _bed.BookAsync(At(1, 9));

        Assert.Equal(doctorHasDepartment ? (int?)_cardiology : null, StoredDepartment(booked.Id));
    }

    [Fact]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-17.14")]
    public async Task Update_KeepsTheBookedDepartment_AfterTheDoctorMoved()
    {
        MoveDoctor(_bed.DoctorId, _cardiology);
        var booked = await _bed.BookAsync(At(1, 9));
        MoveDoctor(_bed.DoctorId, _surgery);

        var result = await _bed.Service.UpdateAsync(booked.Id, UpdateOf(booked, AppointmentStatus.Confirmed));

        Assert.True(result.Success, result.Error);
        Assert.Equal(_cardiology, StoredDepartment(booked.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-108")]
    [Trait("Risk", "R-110")]
    [Trait("Scenario", "F-17.14")]
    public async Task Update_ToAnotherDoctor_TakesThatDoctorsDepartment(bool otherDoctorHasDepartment)
    {
        MoveDoctor(_bed.DoctorId, _cardiology);
        MoveDoctor(_bed.OtherDoctorId, otherDoctorHasDepartment ? _surgery : null);
        var booked = await _bed.BookAsync(At(1, 9));
        var update = UpdateOf(booked, AppointmentStatus.Scheduled);
        update.DoctorId = _bed.OtherDoctorId;

        var result = await _bed.Service.UpdateAsync(booked.Id, update);

        Assert.True(result.Success, result.Error);
        Assert.Equal(otherDoctorHasDepartment ? (int?)_surgery : null, StoredDepartment(booked.Id));
    }
}
