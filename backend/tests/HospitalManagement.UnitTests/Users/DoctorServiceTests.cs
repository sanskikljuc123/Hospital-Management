using Data;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Services.Common;
using Services.DoctorService;

namespace HospitalManagement.UnitTests.Users;

/// <summary>
/// A doctor's HR data (Q-147; BUSINESS_FLOWS F-18.1 … F-18.3): the official email and the employee number, unique among
/// doctors and nurses together; the email of a linked doctor is kept; the audit names the changed fields, never their
/// values (R-130, R-133, R-135).
/// </summary>
public sealed class DoctorServiceTests : IDisposable
{
    private const string BennettEmail = "bennett.unit@hospital.test";
    private const string CarterEmail = "carter.unit@hospital.test";
    private const string EmailTaken = "An employee with this email already exists.";
    private const string NumberTaken = "An employee with this employee number already exists.";
    private const string LinkedEmail = "The email of a doctor who is linked to an account cannot be changed. Remove the link first.";

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly DoctorServiceImp _service;
    private readonly int _doctorId, _nurseId;

    public DoctorServiceTests()
    {
        _doctorId = _db.AddDoctor("Bennett", email: BennettEmail, employeeNumber: "TEST-D0001").Id;
        var nurse = new Nurse { FirstName = "Emily", LastName = "Carter", Email = CarterEmail, EmployeeNumber = "TEST-N0001" };
        _db.Nurses.Add(nurse);
        _db.SaveChanges();
        _nurseId = nurse.Id;
        _service = new DoctorServiceImp(_db, _audit);
    }

    public void Dispose() => _db.Dispose();

    private static DoctorCreationDto Save(string email, string number, string lastName = "Bennett") =>
        new() { FirstName = "Test", LastName = lastName, Email = email, EmployeeNumber = number };

    private List<(string?, string?)> StoredDoctorContacts() =>
        _db.Doctors.AsNoTracking().OrderBy(d => d.Id).Select(d => new { d.Email, d.EmployeeNumber }).AsEnumerable()
            .Select(d => (d.Email, d.EmployeeNumber)).ToList();

    private List<(string?, string?)> StoredNurseContacts() =>
        _db.Nurses.AsNoTracking().OrderBy(n => n.Id).Select(n => new { n.Email, n.EmployeeNumber }).AsEnumerable()
            .Select(n => (n.Email, n.EmployeeNumber)).ToList();

    [Theory]
    [InlineData("no account", true)]
    [InlineData("active", true)]
    [InlineData("deactivated", false)]
    [InlineData("deactivated, another role", false)]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.4")]
    public async Task Doctors_AcceptsAppointments_IsFalseOnlyForADeactivatedAccount(string account, bool expected)
    {
        if (account != "no account")
        {
            var user = LinkBennett(BennettEmail);
            user.IsActive = account == "active";
            user.Role = account.EndsWith("another role", StringComparison.Ordinal) ? Domain.Constants.Roles.Patient : Domain.Constants.Roles.Doctor;
            await _db.SaveChangesAsync();
        }

        Assert.Equal(expected, Assert.Single(await _service.GetAllAsync()).AcceptsAppointments);
        Assert.Equal(expected, (await _service.GetByIdAsync(_doctorId))!.AcceptsAppointments);
    }

    private User LinkBennett(string? accountEmail, string? profileEmail = BennettEmail)
    {
        var account = _db.AddUser("sub-bennett", "bennett.account", email: accountEmail);
        var doctor = _db.Doctors.Single(d => d.Id == _doctorId);
        doctor.UserId = account.Id;
        doctor.Email = profileEmail;
        _db.SaveChanges();
        return account;
    }

    [Theory]
    [InlineData(" TEST-D0101 ", "TEST-D0101")]
    [InlineData("test-d0101", "test-d0101")]
    [Trait("Risk", "R-133")]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.1")]
    public async Task Create_StoresTheEmailTrimmedInLowerCase_AndTheNumberTrimmedAsTyped(string number, string storedNumber)
    {
        var result = await _service.CreateAsync(Save("  Ana.Unit@Hospital.TEST ", number, "Unit"));

        Assert.True(result.Success, result.Error);
        Assert.Equal<(string?, string?)>(("ana.unit@hospital.test", storedNumber), (result.Value!.Email, result.Value.EmployeeNumber));
        Assert.Equal<(string?, string?)>(("ana.unit@hospital.test", storedNumber), StoredDoctorContacts()[1]);
    }

    [Theory]
    [InlineData("another doctor's email", BennettEmail, "TEST-D0109", EmailTaken)]
    [InlineData("another doctor's email in other case and spaces", " Bennett.Unit@Hospital.Test ", "TEST-D0109", EmailTaken)]
    [InlineData("a nurse's email", CarterEmail, "TEST-D0109", EmailTaken)]
    [InlineData("a nurse's email in other case and spaces", " CARTER.unit@hospital.test ", "TEST-D0109", EmailTaken)]
    [InlineData("another doctor's number", "other.unit@hospital.test", "TEST-D0001", NumberTaken)]
    [InlineData("another doctor's number with spaces", "other.unit@hospital.test", " TEST-D0001 ", NumberTaken)]
    [InlineData("a nurse's number", "other.unit@hospital.test", "TEST-N0001", NumberTaken)]
    [Trait("Risk", "R-133")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.2")]
    public async Task Create_EmailOrNumberOfAnotherDoctorOrANurse_IsConflictWithTheFixedText_AndStoresNothing(string what, string email,
        string number, string detail)
    {
        _ = what;
        var result = await _service.CreateAsync(Save(email, number, "Second"));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, detail), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (BennettEmail, "TEST-D0001") }, StoredDoctorContacts());
        Assert.Equal(new (string?, string?)[] { (CarterEmail, "TEST-N0001") }, StoredNurseContacts());
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("another doctor's email", "holloway.unit@hospital.test", "TEST-D0001", EmailTaken)]
    [InlineData("a nurse's email", CarterEmail, "TEST-D0001", EmailTaken)]
    [InlineData("another doctor's number", BennettEmail, "TEST-D0002", NumberTaken)]
    [InlineData("a nurse's number", BennettEmail, "TEST-N0001", NumberTaken)]
    [Trait("Risk", "R-133")]
    [Trait("Scenario", "F-18.2")]
    public async Task Update_EmailOrNumberOfAnotherDoctorOrANurse_IsConflict_AndChangesNothing(string what, string email,
        string number, string detail)
    {
        _ = what;
        _db.AddDoctor("Holloway", email: "holloway.unit@hospital.test", employeeNumber: "TEST-D0002");

        var result = await _service.UpdateAsync(_doctorId, Save(email, number));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, detail), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (BennettEmail, "TEST-D0001"), ("holloway.unit@hospital.test", "TEST-D0002") },
            StoredDoctorContacts());
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("email")]
    [InlineData("employee number")]
    [Trait("Risk", "R-133")]
    [Trait("Scenario", "F-18.2")]
    public async Task Update_DoctorWithTheNursesRowId_HerEmailOrNumberIsStillADuplicate(string field)
    {
        // A doctor and a nurse may share an id: leaving out the doctor's own row must not leave out the nurse's.
        Assert.Equal(_doctorId, _nurseId); // rule 18: the case this test is about
        var dto = field == "email" ? Save(CarterEmail, "TEST-D0001") : Save(BennettEmail, "TEST-N0001");

        var result = await _service.UpdateAsync(_doctorId, dto);

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, field == "email" ? EmailTaken : NumberTaken),
            (result.Status, result.Error));
    }

    [Fact]
    [Trait("Risk", "R-133")]
    [Trait("Scenario", "F-18.2")]
    public async Task Update_OwnEmailAndNumberSentAgain_IsNotADuplicate_AndSaves()
    {
        var result = await _service.UpdateAsync(_doctorId, Save(BennettEmail, "TEST-D0001", "Bennett-Moved"));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal("Bennett-Moved", _db.Doctors.AsNoTracking().Single().LastName);
    }

    [Fact]
    [Trait("Risk", "R-133")]
    [Trait("Scenario", "F-18.2")]
    public async Task Create_EmailOfAPatient_Saves()
    {
        // A doctor may be a patient of the hospital too (Q-147 5): patient emails are not part of the HR register.
        _db.AddPatient(_db.AddService().Id, email: "ana.unit@hospital.test");

        var result = await _service.CreateAsync(Save("ana.unit@hospital.test", "TEST-D0101", "Unit"));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal<(string?, string?)>(("ana.unit@hospital.test", "TEST-D0101"), StoredDoctorContacts()[1]);
    }

    [Theory]
    [InlineData("another address", BennettEmail, BennettEmail)]
    [InlineData("linked without an email, given another address", BennettEmail, null)]
    [InlineData("linked without an email, account without one", null, null)]
    [Trait("Risk", "R-130")]
    [Trait("Risk", "R-135")]
    [Trait("Scenario", "F-18.3")]
    public async Task Update_EmailOfLinkedDoctor_IsConflictWithTheFixedText_AndChangesNothing(string what, string? accountEmail,
        string? profileEmail)
    {
        _ = what;
        LinkBennett(accountEmail, profileEmail);

        var result = await _service.UpdateAsync(_doctorId, Save("new.unit@hospital.test", "TEST-D0001"));

        // Positive control (rule 4): Update_LinkedDoctorWithoutEmail_GivenItsAccountsEmail_Saves.
        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, LinkedEmail), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (profileEmail, "TEST-D0001") }, StoredDoctorContacts());
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(BennettEmail)]
    [InlineData(" Bennett.Unit@Hospital.Test ")]
    [Trait("Risk", "R-135")]
    [Trait("Scenario", "F-18.3")]
    public async Task Update_LinkedDoctorWithoutEmail_GivenItsAccountsEmail_Saves(string typed)
    {
        // Linked before the field existed and not filled by the migration (Q-147 2).
        LinkBennett(BennettEmail, profileEmail: null);

        var result = await _service.UpdateAsync(_doctorId, Save(typed, "TEST-D0001"));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (BennettEmail, "TEST-D0001") }, StoredDoctorContacts());
        Assert.Equal("{\"DepartmentId\":null,\"ServiceIds\":[],\"ChangedFields\":[\"Email\"]}", Assert.Single(_audit.Entries).Details);
    }

    [Fact]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.3")]
    public async Task Update_LinkedDoctor_SameEmailInOtherCaseAndNumberChanged_Saves()
    {
        LinkBennett(BennettEmail);

        var result = await _service.UpdateAsync(_doctorId, Save(" BENNETT.unit@hospital.test ", "TEST-D0777"));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (BennettEmail, "TEST-D0777") }, StoredDoctorContacts());
    }

    [Theory]
    [InlineData("first name", "[\"FirstName\"]")]
    [InlineData("last name", "[\"LastName\"]")]
    [InlineData("address", "[\"Address\"]")]
    [InlineData("birthday", "[\"Birthday\"]")]
    [InlineData("email", "[\"Email\"]")]
    [InlineData("employee number", "[\"EmployeeNumber\"]")]
    [InlineData("only case and spaces", "[]")]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.3")]
    public async Task Update_AuditsWhichFieldsChanged_NeverTheirValues(string change, string fields)
    {
        var dto = change switch
        {
            "first name" => new DoctorCreationDto { FirstName = "Tess", LastName = "Bennett", Email = BennettEmail, EmployeeNumber = "TEST-D0001" },
            "last name" => Save(BennettEmail, "TEST-D0001", "Bennett-Moved"),
            "address" => new DoctorCreationDto
            {
                FirstName = "Test", LastName = "Bennett", Address = "1 Test Street", Email = BennettEmail, EmployeeNumber = "TEST-D0001"
            },
            "birthday" => new DoctorCreationDto
            {
                FirstName = "Test", LastName = "Bennett", Birthday = new DateTime(1980, 5, 20, 0, 0, 0, DateTimeKind.Utc),
                Email = BennettEmail, EmployeeNumber = "TEST-D0001"
            },
            "email" => Save("new.unit@hospital.test", "TEST-D0001"),
            "employee number" => Save(BennettEmail, "TEST-D0007"),
            _ => Save(" BENNETT.unit@hospital.test ", " TEST-D0001 ")
        };

        var result = await _service.UpdateAsync(_doctorId, dto);

        Assert.True(result.Success, result.Error);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Doctor.Updated", $"{{\"DepartmentId\":null,\"ServiceIds\":[],\"ChangedFields\":{fields}}}"),
            (entry.Action, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.3")]
    public async Task Update_ServicesNotLoadedBefore_AreReplaced_NotAddedTo()
    {
        // The row is read with a lock (FindDoctorForUpdateAsync) and arrives without its services, as in a new request.
        var oldService = _db.AddService("Old service");
        var newService = _db.AddService("New service");
        _db.DoctorServices.Add(new Domain.Entities.DoctorService { DoctorId = _doctorId, ServiceId = oldService.Id });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var dto = Save(BennettEmail, "TEST-D0001");
        dto.ServiceIds = new[] { newService.Id };

        var result = await _service.UpdateAsync(_doctorId, dto);

        Assert.True(result.Success, result.Error);
        Assert.Equal(new[] { newService.Id },
            _db.DoctorServices.AsNoTracking().Where(ds => ds.DoctorId == _doctorId).Select(ds => ds.ServiceId).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.1")]
    public async Task Create_AuditEntryHoldsNoEmailOrNumber()
    {
        var result = await _service.CreateAsync(Save("ana.unit@hospital.test", "TEST-D0101", "Unit"));

        Assert.True(result.Success, result.Error);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Doctor.Created", "{\"DepartmentId\":null,\"ServiceIds\":[]}"), (entry.Action, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-136")]
    [Trait("Scenario", "F-18.8")]
    public async Task List_ShowsEmailNumberAndTheLinkedAccountsUserName_OrNullUntilTheFirstSignIn()
    {
        LinkBennett(BennettEmail);
        _db.AddDoctor("Holloway", email: "holloway.unit@hospital.test", employeeNumber: "TEST-D0002");

        var listed = await _service.GetAllAsync();

        Assert.Equal(new (string?, string?, string?, string?)[]
            {
                ("Bennett", BennettEmail, "TEST-D0001", "bennett.account"),
                ("Holloway", "holloway.unit@hospital.test", "TEST-D0002", null)
            },
            listed.Select(d => (d.LastName, d.Email, d.EmployeeNumber, d.LinkedUserName)).ToArray());
    }
}
