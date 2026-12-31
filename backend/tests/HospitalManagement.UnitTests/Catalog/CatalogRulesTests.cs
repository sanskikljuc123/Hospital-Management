using System.Globalization;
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
/// The catalogue rules the nightly mutation run of every service found untested (TEST_STRATEGY §11): reads and lists
/// in alphabetical order (Q-142 4, R-116), department names unique by exact text (Q-142 3, R-115), known references
/// accepted and unknown ones refused (R-076), deletes and updates that leave an audit entry (R-013).
/// </summary>
public sealed class CatalogRulesTests : IDisposable
{
    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();

    public void Dispose() => _db.Dispose();

    private DepartmentService Departments => new(_db, _audit);
    private DoctorServiceImp Doctors => new(_db, _audit);
    private ServiceServiceImp ServiceCatalog => new(_db, _audit);

    private int AddDepartment(string name, string? description = null)
    {
        var department = new Department { Name = name, Description = description };
        _db.Departments.Add(department);
        _db.SaveChanges();
        return department.Id;
    }

    // ---------- Departments ----------

    [Fact]
    [Trait("Risk", "R-116")]
    public async Task Department_List_IsInAlphabeticalOrder()
    {
        AddDepartment("Surgery");
        AddDepartment("Cardiology");
        AddDepartment("Neurology");

        Assert.Equal(new[] { "Cardiology", "Neurology", "Surgery" }, (await Departments.GetAllAsync()).Select(d => d.Name).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-054")]
    public async Task Department_GetById_ReturnsTheStoredFields_AndNothingForAnUnknownId()
    {
        AddDepartment("Cardiology", "Heart");
        var id = AddDepartment("Neurology", "Brain");

        var department = await Departments.GetByIdAsync(id);

        Assert.Equal((id, "Neurology", "Brain"), (department!.Id, department.Name, department.Description));
        Assert.Null(await Departments.GetByIdAsync(id + 100));
    }

    [Fact]
    [Trait("Risk", "R-115")]
    public async Task Department_Update_KeepingItsOwnName_IsSaved_AndAudited()
    {
        var id = AddDepartment("Cardiology", "Old");

        var result = await Departments.UpdateAsync(id, new DepartmentDto { Name = "Cardiology", Description = "New" });

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(result.Error);
        Assert.Equal((id, "Cardiology", "New"), (result.Value!.Id, result.Value.Name, result.Value.Description));
        var stored = await _db.Departments.AsNoTracking().SingleAsync(d => d.Id == id);
        Assert.Equal(("Cardiology", "New"), (stored.Name, stored.Description));
        Assert.Equal((AuditActions.DepartmentUpdated, id.ToString(CultureInfo.InvariantCulture)), (Assert.Single(_audit.Entries).Action, _audit.Entries[0].EntityId));
    }

    [Fact]
    [Trait("Risk", "R-115")]
    public async Task Department_RenamedToAFreeName_WhileAnotherDepartmentExists_IsSaved()
    {
        AddDepartment("Cardiology");
        var id = AddDepartment("Neurology");

        var result = await Departments.UpdateAsync(id, new DepartmentDto { Name = "Surgery" });

        Assert.Equal((ResultStatus.Ok, (string?)null), (result.Status, result.Error));
        Assert.Equal("Surgery", (await _db.Departments.AsNoTracking().SingleAsync(d => d.Id == id)).Name);
    }

    [Fact]
    [Trait("Risk", "R-115")]
    public async Task Department_RenamedToAnotherDepartmentsName_IsConflict_AndChangesNothing()
    {
        AddDepartment("Cardiology");
        var id = AddDepartment("Neurology", "Brain");

        var result = await Departments.UpdateAsync(id, new DepartmentDto { Name = "Cardiology", Description = "Changed" });

        Assert.Equal((ResultStatus.Conflict, "A department named 'Cardiology' already exists"), (result.Status, result.Error));
        var stored = await _db.Departments.AsNoTracking().SingleAsync(d => d.Id == id);
        Assert.Equal(("Neurology", "Brain"), (stored.Name, stored.Description));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-096")]
    public async Task Department_Delete_RemovesIt_AndIsAudited_AndAnUnknownIdChangesNothing()
    {
        var keep = AddDepartment("Cardiology");
        var id = AddDepartment("Neurology");

        var unknown = await Departments.DeleteAsync(id + 100);
        Assert.Equal((ResultStatus.NotFound, $"Department with ID {id + 100} not found"), (unknown.Status, unknown.Error));
        Assert.Empty(_audit.Entries);
        Assert.True((await Departments.DeleteAsync(id)).Success, "a known department is deleted");

        Assert.Equal(new[] { keep }, await _db.Departments.Select(d => d.Id).ToArrayAsync());
        Assert.Equal((AuditActions.DepartmentDeleted, id.ToString(CultureInfo.InvariantCulture)), (Assert.Single(_audit.Entries).Action, _audit.Entries[0].EntityId));
    }

    // ---------- Doctors ----------

    [Fact]
    [Trait("Risk", "R-116")]
    public async Task Doctor_List_IsByLastNameThenFirstName()
    {
        foreach (var (first, last) in new[] { ("Zora", "Babic"), ("Ana", "Cesar"), ("Ana", "Babic") })
            _db.Doctors.Add(new Doctor { FirstName = first, LastName = last });
        await _db.SaveChangesAsync();

        Assert.Equal(new[] { "Ana Babic", "Zora Babic", "Ana Cesar" },
            (await Doctors.GetAllAsync()).Select(d => d.FirstName + " " + d.LastName).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-076")]
    [Trait("Scenario", "F-15.1")]
    public async Task Doctor_CreatedWithAKnownDepartment_StoresIt()
    {
        AddDepartment("Cardiology");
        var department = AddDepartment("Neurology");

        var result = await Doctors.CreateAsync(new DoctorCreationDto { FirstName = "Test", LastName = "Doctor", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001", DepartmentId = department });

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(result.Error);
        Assert.Equal(department, result.Value!.DepartmentId);
        Assert.Equal(department, (await _db.Doctors.AsNoTracking().SingleAsync()).DepartmentId);
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Doctor_Update_IsAudited_WithItsDepartmentAndServices()
    {
        var department = AddDepartment("Cardiology");
        var a = _db.AddService("A").Id;
        var b = _db.AddService("B").Id;
        var id = (await Doctors.CreateAsync(new DoctorCreationDto { FirstName = "Test", LastName = "Doctor", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001", ServiceIds = new[] { a } })).Value!.Id;

        var result = await Doctors.UpdateAsync(id, new DoctorCreationDto
        { FirstName = "Test", LastName = "Doctor", Email = "test.doctor@hospital.test", EmployeeNumber = "TEST-D0001", DepartmentId = department, ServiceIds = new[] { a, b, b } });

        Assert.Equal(new[] { a, b }, result.Value!.ServiceIds.OrderBy(i => i).ToArray());
        Assert.Equal(new[] { a, b }, await _db.DoctorServices.Where(ds => ds.DoctorId == id).Select(ds => ds.ServiceId).OrderBy(i => i).ToArrayAsync());
        var entry = _audit.Entries[^1];
        Assert.Equal((AuditActions.DoctorUpdated, id.ToString(CultureInfo.InvariantCulture), "{\"DepartmentId\":" + department + ",\"ServiceIds\":[" + a + "," + b + "],\"ChangedFields\":[]}"),
            (entry.Action, entry.EntityId, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Doctor_Delete_RemovesThem_AndIsAudited_AndAnUnknownIdChangesNothing()
    {
        var keep = _db.AddDoctor("Keep").Id;
        var id = _db.AddDoctor("Gone").Id;

        Assert.False(await Doctors.DeleteAsync(id + 100), "an unknown id is not deleted (404)");
        Assert.Empty(_audit.Entries);
        Assert.True(await Doctors.DeleteAsync(id), "a known doctor is deleted");

        Assert.Equal(new[] { keep }, await _db.Doctors.Select(d => d.Id).ToArrayAsync());
        Assert.Equal((AuditActions.DoctorDeleted, id.ToString(CultureInfo.InvariantCulture)), (Assert.Single(_audit.Entries).Action, _audit.Entries[0].EntityId));
    }

    // ---------- Services ----------

    [Fact]
    [Trait("Risk", "R-116")]
    public async Task Service_List_IsInAlphabeticalOrder()
    {
        _db.AddService("Surgery consultation");
        _db.AddService("Cardiology consultation");

        Assert.Equal(new[] { "Cardiology consultation", "Surgery consultation" },
            (await ServiceCatalog.GetAllAsync()).Select(s => s.Name).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-016")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-15.5")]
    public async Task Service_Create_StoresTheDocumentedFields_AndIsAudited()
    {
        AddDepartment("Cardiology");
        var department = AddDepartment("Neurology");

        var result = await ServiceCatalog.CreateAsync(new ServiceDto { Id = 999, Name = "EEG", Description = "Brain scan", DepartmentId = department });

        var stored = await _db.Services.AsNoTracking().SingleAsync();
        Assert.Equal(("EEG", "Brain scan", (int?)department), (stored.Name, stored.Description, stored.DepartmentId));
        Assert.Equal((ResultStatus.Ok, stored.Id, "EEG", "Brain scan", (int?)department),
            (result.Status, result.Value!.Id, result.Value.Name, result.Value.Description, result.Value.DepartmentId));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.ServiceCreated, stored.Id.ToString(CultureInfo.InvariantCulture), "{\"Name\":\"EEG\",\"DepartmentId\":" + department + "}"),
            (entry.Action, entry.EntityId, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-076")]
    public async Task Service_UnknownDepartment_IsInvalid_OnCreateAndUpdate_AndChangesNothing()
    {
        var id = _db.AddService("EEG").Id;

        var created = await ServiceCatalog.CreateAsync(new ServiceDto { Name = "ECG", DepartmentId = 999 });
        var updated = await ServiceCatalog.UpdateAsync(id, new ServiceDto { Name = "Renamed", DepartmentId = 999 });

        Assert.Equal((ResultStatus.Invalid, "Department with ID 999 not found"), (created.Status, created.Error));
        Assert.Equal((ResultStatus.Invalid, "Department with ID 999 not found"), (updated.Status, updated.Error));
        Assert.Equal(new[] { "EEG" }, await _db.Services.Select(s => s.Name).ToArrayAsync());
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Service_Update_WithAKnownDepartment_IsSaved_AndAudited()
    {
        var department = AddDepartment("Neurology");
        var id = _db.AddService("EEG").Id;

        var result = await ServiceCatalog.UpdateAsync(id, new ServiceDto { Name = "EEG long", Description = "Sleep", DepartmentId = department });

        Assert.Equal((ResultStatus.Ok, "EEG long", (int?)department), (result.Status, result.Value!.Name, result.Value.DepartmentId));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.ServiceUpdated, id.ToString(CultureInfo.InvariantCulture), "{\"Name\":\"EEG long\",\"DepartmentId\":" + department + "}"),
            (entry.Action, entry.EntityId, entry.Details));
    }

    // ---------- Patients ----------

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task Patient_UpdateOfTheServiceOnly_AuditsOnlyServiceId()
    {
        var first = _db.AddService("First").Id;
        var second = _db.AddService("Second").Id;
        var patient = _db.AddPatient(first, "Ana Example", "ana.only.service@hospital.test");

        await new PatientServiceImp(_db, new FakeCaller(), _audit, TestClock.Create())
            .UpdateAsync(patient.Id, TestDb.PatientDto("Ana Example", "ana.only.service@hospital.test", second));

        Assert.Equal((AuditActions.PatientUpdated, """{"ChangedFields":["ServiceId"]}"""),
            (Assert.Single(_audit.Entries).Action, _audit.Entries[0].Details));
    }
}
