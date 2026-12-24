using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Services.Common;
using Services.DepartmentService;
using Services.DoctorService;
using Services.PatientService;
using Services.ServiceService;

namespace HospitalManagement.UnitTests.Catalog;

/// <summary>
/// The service contract of the catalogue modules (ARCHITECTURE D-16, §1): references validated, deletes that never
/// lose data, every change audited without personal data (BUSINESS_FLOWS F-02; R-013, R-016, R-019, R-042, R-057).
/// </summary>
public sealed class CatalogServiceTests : IDisposable
{
    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();

    public void Dispose() => _db.Dispose();

    // ---------- Patients (F-02) ----------

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-042")]
    [Trait("Scenario", "F-02.1")]
    public async Task Patient_CreateAndUpdate_AreAudited_WithoutPersonalData()
    {
        var serviceId = _db.AddService().Id;
        var patients = new PatientServiceImp(_db, new FakeCaller(), _audit, TestClock.Create());

        var created = await patients.CreateAsync(new PatientCreationDto
        {
            FirstName = "Ana", LastName = "Example", DateOfBirth = new DateOnly(1985, 5, 20), Phone = "+38761234567",
            Email = "ana@hospital.test", ServiceId = serviceId
        });
        await patients.UpdateAsync(created.Value!.Id, new PatientCreationDto
        {
            FirstName = "Anna", LastName = "Renamed", DateOfBirth = new DateOnly(1985, 5, 21), Phone = "+38761234568",
            Email = "ana@hospital.test", ServiceId = serviceId
        });

        Assert.Equal(new[] { AuditActions.PatientCreated, AuditActions.PatientUpdated }, _audit.Actions.ToArray());
        // Q-095 I: the names of the changed fields only; unchanged fields are not listed.
        Assert.Equal("""{"ChangedFields":["FirstName","LastName","DateOfBirth","Phone"]}""", _audit.Entries[1].Details);
        var all = string.Join(" ", _audit.Entries.Select(e => e.Details));
        Assert.DoesNotContain("Ana", all);
        Assert.DoesNotContain("Anna", all);
        Assert.DoesNotContain("Renamed", all);
        Assert.DoesNotContain("ana@hospital.test", all);
        Assert.DoesNotContain("1985", all);
        Assert.DoesNotContain("38761234", all);
    }

    [Fact]
    [Trait("Scenario", "F-02.2")]
    [Trait("Risk", "R-076")]
    public async Task Patient_UnknownService_IsInvalid_AndStoresNothing()
    {
        var result = await new PatientServiceImp(_db, new FakeCaller(), _audit, TestClock.Create())
            .CreateAsync(TestDb.PatientDto("Ana Example", "unknown.service@hospital.test", 999));

        Assert.Equal((ResultStatus.Invalid, "Service with ID 999 not found"), (result.Status, result.Error));
        Assert.Empty(_db.Patients);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-044")]
    public async Task Patient_UpdateArchiveOrRestoreUnknown_IsNotFound()
    {
        var patients = new PatientServiceImp(_db, new FakeCaller(), _audit, TestClock.Create());
        var serviceId = _db.AddService().Id;

        Assert.Equal((ResultStatus.NotFound, "Patient with ID 999 not found"),
            Status(await patients.UpdateAsync(999, TestDb.PatientDto("Ana Example", "missing.patient@hospital.test", serviceId))));
        Assert.Equal((ResultStatus.NotFound, "Patient with ID 999 not found"), Status(await patients.ArchiveAsync(999)));
        Assert.Equal((ResultStatus.NotFound, "Patient with ID 999 not found"), Status(await patients.RestoreAsync(999)));
        Assert.Empty(_db.Patients);
        Assert.Empty(_audit.Entries); // nothing was changed, so nothing is audited (rule 5)
    }

    private static (ResultStatus, string?) Status<T>(ServiceResult<T> result) => (result.Status, result.Error);

    [Fact]
    [Trait("Risk", "R-054")]
    public async Task Patient_Dto_CarriesTheServiceName()
    {
        var service = _db.AddService("Cardiology consultation");
        var id = _db.AddPatient(service.Id).Id;

        var patient = await new PatientServiceImp(_db, new FakeCaller(), _audit, TestClock.Create()).GetByIdAsync(id);

        Assert.Equal(("Cardiology consultation", service.Id), (patient!.ServiceName, patient.ServiceId));
    }

    // ---------- Doctors ----------

    // Break exception: only the doctor data changed, which now needs the required email and employee number (Q-147); the assertions are unchanged and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Doctor_Create_LinksServices_AndIsAudited()
    {
        var a = _db.AddService("A").Id;
        var b = _db.AddService("B").Id;

        var result = await new DoctorServiceImp(_db, _audit).CreateAsync(new DoctorCreationDto
        { FirstName = "Test", LastName = "Doctor", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001", ServiceIds = new[] { a, b, a } });

        Assert.Equal(new[] { a, b }, result.Value!.ServiceIds.OrderBy(i => i).ToArray());
        Assert.Equal(AuditActions.DoctorCreated, Assert.Single(_audit.Entries).Action);
    }

    // Break exception: only the doctor data changed, which now needs the required email and employee number (Q-147); the assertions are unchanged and their breaks still apply.
    [Theory]
    [InlineData("service")]
    [InlineData("department")]
    [Trait("Risk", "R-076")]
    public async Task Doctor_UnknownReference_IsInvalid_AndStoresNothing(string reference)
    {
        var dto = new DoctorCreationDto { FirstName = "Test", LastName = "Doctor", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001" };
        if (reference == "service") dto.ServiceIds = new[] { 999 };
        else dto.DepartmentId = 999;

        var result = await new DoctorServiceImp(_db, _audit).CreateAsync(dto);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.Empty(_db.Doctors);
        Assert.Empty(_db.DoctorServices);
        Assert.Empty(_audit.Entries);
    }

    // Break exception: only the doctor data changed, which now needs the required email and employee number (Q-147); the assertions are unchanged and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-077")]
    public async Task Doctor_Update_ReplacesServices()
    {
        var a = _db.AddService("A").Id;
        var b = _db.AddService("B").Id;
        var doctors = new DoctorServiceImp(_db, _audit);
        var id = (await doctors.CreateAsync(new DoctorCreationDto { FirstName = "T", LastName = "D", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001", ServiceIds = new[] { a } })).Value!.Id;

        var result = await doctors.UpdateAsync(id, new DoctorCreationDto { FirstName = "T", LastName = "D", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001", ServiceIds = new[] { b } });

        Assert.Equal(new[] { b }, result.Value!.ServiceIds);
        Assert.Equal(1, await _db.DoctorServices.CountAsync());
    }

    // ---------- Services (R-016, R-057) ----------

    [Fact]
    [Trait("Risk", "R-057")]
    public async Task Service_UsedByAPatient_CannotBeDeleted_AndThePatientStays()
    {
        var service = _db.AddService();
        _db.AddPatient(service.Id);
        // Untracked, as in a new request: otherwise the in-memory provider refuses the delete itself, and the test
        // would not see whether the service checks the patient (B-1108).
        _db.ChangeTracker.Clear();

        var result = await new ServiceServiceImp(_db, _audit).DeleteAsync(service.Id);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Single(_db.Patients);
        Assert.Single(_db.Services);
    }

    // Break exception: only the doctor data changed, which now needs the required email and employee number (Q-147); the assertions are unchanged and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-057")]
    public async Task Service_OfferedByADoctor_CannotBeDeleted()
    {
        var service = _db.AddService();
        await new DoctorServiceImp(_db, _audit).CreateAsync(new DoctorCreationDto
        { FirstName = "T", LastName = "D", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001", ServiceIds = new[] { service.Id } });

        Assert.Equal(ResultStatus.Conflict, (await new ServiceServiceImp(_db, _audit).DeleteAsync(service.Id)).Status);
        Assert.Single(_db.Services);
        Assert.Single(_db.DoctorServices);
        Assert.Equal(new[] { AuditActions.DoctorCreated }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Service_Unused_IsDeleted_AndAudited()
    {
        var service = _db.AddService();

        var result = await new ServiceServiceImp(_db, _audit).DeleteAsync(service.Id);

        Assert.True(result.Success, result.Error);
        Assert.Empty(_db.Services);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.ServiceDeleted, service.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            (entry.Action, entry.EntityId));
    }

    [Fact]
    [Trait("Risk", "R-016")]
    public async Task Service_Update_IgnoresTheBodyId()
    {
        var service = _db.AddService("Old");
        var services = new ServiceServiceImp(_db, _audit);

        var result = await services.UpdateAsync(service.Id, new ServiceDto { Id = 4242, Name = "New" });

        Assert.Equal((service.Id, "New"), (result.Value!.Id, result.Value.Name));
        Assert.Single(_db.Services);
    }

    // ---------- Departments ----------

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Department_DuplicateName_IsConflict_AndChangesAreAudited()
    {
        var departments = new DepartmentService(_db, _audit);

        var first = await departments.CreateAsync(new DepartmentDto { Name = "Cardiology" });
        var duplicate = await departments.CreateAsync(new DepartmentDto { Name = "Cardiology" });
        Assert.Equal(new[] { "Cardiology" }, await _db.Departments.Select(d => d.Name).ToArrayAsync());
        await departments.UpdateAsync(first.Value!.Id, new DepartmentDto { Name = "Cardiology & Vascular" });
        await departments.DeleteAsync(first.Value.Id);

        Assert.Equal(ResultStatus.Conflict, duplicate.Status);
        Assert.Equal(new[] { AuditActions.DepartmentCreated, AuditActions.DepartmentUpdated, AuditActions.DepartmentDeleted },
            _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.15")]
    public async Task DeleteDepartment_WithAnOpenStay_IsConflict_WithClosedStaysOrAnothersOpenStay_IsDeleted()
    {
        var departments = new DepartmentService(_db, _audit);
        var ward = (await departments.CreateAsync(new DepartmentDto { Name = "Ward" })).Value!.Id;
        var otherWard = (await departments.CreateAsync(new DepartmentDto { Name = "Other ward" })).Value!.Id;
        var stay = new Admission { DepartmentId = ward, Status = AdmissionStatus.Admitted };
        _db.Admissions.AddRange(stay, new Admission { DepartmentId = ward, Status = AdmissionStatus.Discharged },
            new Admission { DepartmentId = ward, Status = AdmissionStatus.Cancelled },
            new Admission { DepartmentId = otherWard, Status = AdmissionStatus.Admitted });
        _db.SaveChanges();
        var audited = _audit.Actions.Count();

        var refused = await departments.DeleteAsync(ward);
        Assert.Equal((ResultStatus.Conflict, "The department has an open admission and cannot be deleted"), (refused.Status, refused.Error));
        Assert.Equal(2, await _db.Departments.CountAsync());
        Assert.Equal(audited, _audit.Actions.Count());

        stay.Status = AdmissionStatus.Discharged;
        _db.SaveChanges();
        var deleted = await departments.DeleteAsync(ward);
        Assert.Equal((ResultStatus.Ok, true), (deleted.Status, deleted.Value));
        Assert.Equal(new[] { otherWard }, await _db.Departments.Select(d => d.Id).ToArrayAsync());
        // The closed stays keep the number of the deleted department (as Q-140 3).
        Assert.Equal(3, await _db.Admissions.AsNoTracking().CountAsync(a => a.DepartmentId == ward));
    }
}
