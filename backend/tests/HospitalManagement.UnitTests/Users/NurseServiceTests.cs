using Data;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Services.Common;
using Services.NurseService;

namespace HospitalManagement.UnitTests.Users;

/// <summary>
/// Nurse profiles and temporary assignments to another department (Q-139 1, 4; Q-140 5; BUSINESS_FLOWS F-17.1, F-17.8 …
/// F-17.10; R-109, R-112).
/// </summary>
public sealed class NurseServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private const string CarterEmail = "carter.unit@hospital.test";

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new() { Subject = "sub-admin" };
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly NurseService _service;
    private readonly int _ownDepartment, _otherDepartment, _nurseId;

    public NurseServiceTests()
    {
        _ownDepartment = AddDepartment("Cardiology");
        _otherDepartment = AddDepartment("Surgery");
        var nurse = new Nurse
        {
            FirstName = "Emily", LastName = "Carter", DepartmentId = _ownDepartment, Email = CarterEmail, EmployeeNumber = "TEST-U0001"
        };
        _db.Nurses.Add(nurse);
        _db.SaveChanges();
        _nurseId = nurse.Id;
        _service = new NurseService(_db, _audit, _caller, _clock);
    }

    public void Dispose() => _db.Dispose();

    private int AddDepartment(string name)
    {
        var department = new Department { Name = name };
        _db.Departments.Add(department);
        _db.SaveChanges();
        return department.Id;
    }

    private Task<ServiceResult<NurseAssignmentDto>> AssignAsync(DateTime endsAt, int? departmentId = null, int? nurseId = null) =>
        _service.AssignAsync(nurseId ?? _nurseId, new NurseAssignmentCreateDto { DepartmentId = departmentId ?? _otherDepartment, EndsAt = endsAt });

    private List<NurseAssignment> StoredAssignments() => _db.NurseAssignments.AsNoTracking().OrderBy(a => a.Id).ToList();

    [Theory]
    [InlineData("a minute ago", "An assignment must end in the future")]
    [InlineData("now", "An assignment must end in the future")]
    [InlineData("a second from now", null)]
    [InlineData("exactly 14 days from now", null)]
    [InlineData("14 days and a second from now", "An assignment ends at most 14 days after it starts")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.9")]
    public async Task Assign_TheEndIsInTheFuture_AndAtMostExactly14DaysAway(string end, string? refusal)
    {
        var endsAt = end switch
        {
            "a minute ago" => Now.UtcDateTime.AddMinutes(-1),
            "now" => Now.UtcDateTime,
            "a second from now" => Now.UtcDateTime.AddSeconds(1),
            "exactly 14 days from now" => Now.UtcDateTime.AddDays(14),
            _ => Now.UtcDateTime.AddDays(14).AddSeconds(1)
        };

        var result = await AssignAsync(endsAt);

        Assert.Equal<(ResultStatus, string?)>((refusal == null ? ResultStatus.Ok : ResultStatus.Invalid, refusal), (result.Status, result.Error));
        Assert.Equal(refusal == null ? 1 : 0, StoredAssignments().Count);
        Assert.Equal(refusal == null ? new[] { "Nurse.Assigned" } : Array.Empty<string>(), _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-17.8")]
    [Trait("Scenario", "F-17.10")]
    public async Task Assign_StartsNow_StoresTheEndInUtc_AndAuditsOnlyIds()
    {
        // 10:00 at +02:00 is 08:00 UTC, four days later.
        var endsAt = new DateTimeOffset(2027, 3, 5, 10, 0, 0, TimeSpan.FromHours(2)).LocalDateTime;
        OutsideUtc.Require(endsAt);

        var result = await AssignAsync(endsAt);

        Assert.True(result.Success, result.Error);
        var stored = Assert.Single(StoredAssignments());
        var expectedEnd = new DateTime(2027, 3, 5, 8, 0, 0, DateTimeKind.Utc);
        Assert.Equal<(int, int?, DateTime, DateTime, string?)>((_nurseId, _otherDepartment, Now.UtcDateTime, expectedEnd, "sub-admin"),
            (stored.NurseId, stored.DepartmentId, stored.StartsAt, stored.EndsAt, stored.CreatedBy));
        Assert.Equal<(int, DateTime, DateTime)>((stored.Id, Now.UtcDateTime, expectedEnd), (result.Value!.Id, result.Value.StartsAt, result.Value.EndsAt));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Nurse.Assigned", _nurseId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                $"{{\"NurseId\":{_nurseId},\"DepartmentId\":{_otherDepartment},\"EndsAt\":\"2027-03-05T08:00:00Z\"}}"),
            (entry.Action, entry.EntityId!, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.9")]
    public async Task Assign_WhileOneIsActive_IsConflict_ButFromItsEndAnotherIsAllowed()
    {
        var firstEnd = Now.UtcDateTime.AddDays(2);
        Assert.True((await AssignAsync(firstEnd)).Success, "the first assignment must be accepted");
        _audit.Entries.Clear();

        var second = await AssignAsync(Now.UtcDateTime.AddDays(10));

        Assert.Equal<(ResultStatus, string?)>(
            (ResultStatus.Conflict, "The nurse already has an active assignment; end it before making a new one"), (second.Status, second.Error));
        Assert.Equal(new[] { firstEnd }, StoredAssignments().Select(a => a.EndsAt).ToArray());
        Assert.Empty(_audit.Entries);

        // From the instant the first one ends, a new one may be made (a new decision, Q-140 5).
        _clock.SetUtcNow(firstEnd);
        var next = await AssignAsync(firstEnd.AddDays(3));
        Assert.True(next.Success, next.Error);
        Assert.Equal(2, StoredAssignments().Count);
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    public async Task Assign_AnotherNursesActiveAssignment_DoesNotBlockIt()
    {
        var colleague = new Nurse { FirstName = "James", LastName = "Whitfield", DepartmentId = _ownDepartment };
        _db.Nurses.Add(colleague);
        _db.SaveChanges();
        Assert.True((await AssignAsync(Now.UtcDateTime.AddDays(2), nurseId: colleague.Id)).Success, "the colleague's assignment must be accepted");

        var result = await AssignAsync(Now.UtcDateTime.AddDays(3));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal(new[] { colleague.Id, _nurseId }, StoredAssignments().Select(a => a.NurseId).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.3")]
    public async Task List_IsOrderedByLastNameThenFirstName()
    {
        _db.Nurses.AddRange(new Nurse { FirstName = "Zoe", LastName = "Adams" }, new Nurse { FirstName = "Anna", LastName = "Adams" });
        _db.SaveChanges();

        var nurses = await _service.GetAllAsync();

        Assert.Equal(new[] { ("Anna", "Adams"), ("Zoe", "Adams"), ("Emily", "Carter") }, nurses.Select(n => (n.FirstName, n.LastName)).ToArray());
    }

    [Theory]
    [InlineData("unknown nurse", ResultStatus.NotFound, "Nurse with ID 999 not found")]
    [InlineData("unknown department", ResultStatus.Invalid, "Department with ID 999 not found")]
    [InlineData("the nurse's own department", ResultStatus.Invalid, "The nurse already works in this department")]
    [InlineData("an end without a time zone", ResultStatus.Invalid, "endsAt must include a time zone: end it with Z (UTC) or an offset such as +01:00")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.9")]
    public async Task Assign_Refusals_StoreNothing(string request, ResultStatus status, string error)
    {
        var endsAt = Now.UtcDateTime.AddDays(1);
        var result = request switch
        {
            "unknown nurse" => await AssignAsync(endsAt, nurseId: 999),
            "unknown department" => await AssignAsync(endsAt, departmentId: 999),
            "the nurse's own department" => await AssignAsync(endsAt, departmentId: _ownDepartment),
            _ => await AssignAsync(DateTime.SpecifyKind(endsAt, DateTimeKind.Unspecified))
        };

        Assert.Equal<(ResultStatus, string?)>((status, error), (result.Status, result.Error));
        Assert.Empty(StoredAssignments());
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.10")]
    public async Task EndAssignment_EndsTheActiveOneNow_AndIsAudited()
    {
        Assert.True((await AssignAsync(Now.UtcDateTime.AddDays(5))).Success, "the assignment must be accepted");
        _clock.Advance(TimeSpan.FromHours(3));
        _audit.Entries.Clear();
        var endedAt = Now.UtcDateTime.AddHours(3);

        var result = await _service.EndAssignmentAsync(_nurseId);

        Assert.Equal((ResultStatus.Ok, true), (result.Status, result.Value));
        var stored = Assert.Single(StoredAssignments());
        Assert.Equal<(DateTime, DateTime?)>((endedAt, endedAt), (stored.EndsAt, stored.EndedEarlyAt));
        Assert.Null((await _service.GetByIdAsync(_nurseId))!.AssignedDepartmentId);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Nurse.AssignmentEnded", $"{{\"NurseId\":{_nurseId},\"DepartmentId\":{_otherDepartment}}}"), (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData("never assigned")]
    [InlineData("an assignment that has ended")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.10")]
    public async Task EndAssignment_WithoutAnActiveOne_IsNotFound_AndChangesNothing(string history)
    {
        var endedAt = Now.UtcDateTime.AddHours(1);
        var hadOne = history == "an assignment that has ended";
        var setup = hadOne ? await AssignAsync(endedAt) : null;
        Assert.Equal(hadOne, setup?.Success == true); // rule 18: the earlier assignment was accepted
        _clock.SetUtcNow(endedAt.AddMinutes(1));
        _audit.Entries.Clear();

        var result = await _service.EndAssignmentAsync(_nurseId);

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.NotFound, "The nurse has no active assignment"), (result.Status, result.Error));
        Assert.Equal(hadOne ? new[] { (endedAt, (DateTime?)null) } : Array.Empty<(DateTime, DateTime?)>(),
            StoredAssignments().Select(a => (a.EndsAt, a.EndedEarlyAt)).ToArray());
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    public async Task Nurse_ShowsTheActiveAssignment_OnlyWhileItIsActive()
    {
        var endsAt = Now.UtcDateTime.AddDays(1);
        Assert.True((await AssignAsync(endsAt)).Success, "the assignment must be accepted");

        var during = (await _service.GetByIdAsync(_nurseId))!;
        _clock.SetUtcNow(endsAt);
        var after = (await _service.GetByIdAsync(_nurseId))!;

        Assert.Equal<(int?, DateTime?)>((_otherDepartment, endsAt), (during.AssignedDepartmentId, during.AssignmentEndsAt));
        Assert.Equal<(int?, DateTime?)>((null, null), (after.AssignedDepartmentId, after.AssignmentEndsAt));
    }

    /// <summary>An assignment that starts in an hour, stored directly: AssignAsync always starts one at once.</summary>
    private async Task<(DateTime StartsAt, DateTime EndsAt)> AddLaterAssignmentAsync()
    {
        var (startsAt, endsAt) = (Now.UtcDateTime.AddHours(1), Now.UtcDateTime.AddDays(1));
        _db.NurseAssignments.Add(new NurseAssignment
        {
            NurseId = _nurseId, DepartmentId = _otherDepartment, StartsAt = startsAt, EndsAt = endsAt, CreatedBy = "sub-admin"
        });
        await _db.SaveChangesAsync();
        return (startsAt, endsAt);
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.10")]
    public async Task EndAssignment_BeforeItsStart_IsNotFound_FromItsStartItEnds()
    {
        var (startsAt, endsAt) = await AddLaterAssignmentAsync();

        _clock.SetUtcNow(startsAt.AddSeconds(-1));
        var before = await _service.EndAssignmentAsync(_nurseId);
        var storedBefore = StoredAssignments().Single();
        _clock.SetUtcNow(startsAt);
        var fromTheStart = await _service.EndAssignmentAsync(_nurseId);

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.NotFound, "The nurse has no active assignment"), (before.Status, before.Error));
        Assert.Equal<(DateTime, DateTime?)>((endsAt, null), (storedBefore.EndsAt, storedBefore.EndedEarlyAt));
        Assert.True(fromTheStart.Success, fromTheStart.Error);
        Assert.Equal(startsAt, StoredAssignments().Single().EndedEarlyAt);
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    public async Task Nurse_ShowsAnAssignment_OnlyFromItsStart()
    {
        var (startsAt, endsAt) = await AddLaterAssignmentAsync();

        _clock.SetUtcNow(startsAt.AddSeconds(-1));
        var before = (await _service.GetByIdAsync(_nurseId))!;
        _clock.SetUtcNow(startsAt);
        var fromTheStart = (await _service.GetByIdAsync(_nurseId))!;

        Assert.Null(before.AssignedDepartmentId);
        Assert.Null(before.AssignmentEndsAt);
        Assert.Equal(_otherDepartment, fromTheStart.AssignedDepartmentId);
        Assert.Equal(endsAt, fromTheStart.AssignmentEndsAt);
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-17.1")]
    public async Task CreateAndUpdate_StoreTheProfile_AndAuditOnlyTheDepartment()
    {
        var created = await _service.CreateAsync(new NurseSaveDto
        {
            FirstName = "  James ", LastName = " Whitfield", DepartmentId = _ownDepartment, Email = "james.unit@hospital.test",
            EmployeeNumber = "TEST-U0002"
        });
        Assert.True(created.Success, created.Error);
        var id = created.Value!.Id;
        Assert.Equal(("James", "Whitfield"), (created.Value.FirstName, created.Value.LastName)); // stored trimmed

        var updated = await _service.UpdateAsync(id, new NurseSaveDto
        {
            FirstName = "James", LastName = "Whitfield", DepartmentId = null, Email = "james.unit@hospital.test", EmployeeNumber = "TEST-U0002"
        });

        Assert.True(updated.Success, updated.Error);
        var stored = _db.Nurses.AsNoTracking().Single(n => n.Id == id);
        Assert.Equal<(string, string, int?)>(("James", "Whitfield", null), (stored.FirstName, stored.LastName, stored.DepartmentId));
        Assert.Equal(new[] { ("Nurse.Created", $"{{\"DepartmentId\":{_ownDepartment}}}"), ("Nurse.Updated", "{\"DepartmentId\":null,\"ChangedFields\":[\"DepartmentId\"]}") },
            _audit.Entries.Select(e => (e.Action, e.Details)).ToArray());
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.1")]
    public async Task CreateOrUpdate_WithAnUnknownDepartment_IsInvalid_AndStoresNothing(string action)
    {
        var dto = new NurseSaveDto
        {
            FirstName = "James", LastName = "Whitfield", DepartmentId = 999, Email = "james.unit@hospital.test", EmployeeNumber = "TEST-U0002"
        };

        var result = action == "create" ? await _service.CreateAsync(dto) : await _service.UpdateAsync(_nurseId, dto);

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Invalid, "Department with ID 999 not found"), (result.Status, result.Error));
        Assert.Equal(new[] { ("Emily", "Carter", (int?)_ownDepartment) },
            _db.Nurses.AsNoTracking().Select(n => new { n.FirstName, n.LastName, n.DepartmentId }).AsEnumerable()
                .Select(n => (n.FirstName, n.LastName, n.DepartmentId)).ToArray());
        Assert.Empty(_audit.Entries);
    }

    private static NurseSaveDto Save(string email, string number, string lastName = "Carter") =>
        new() { FirstName = "Emily", LastName = lastName, Email = email, EmployeeNumber = number };

    private List<(string?, string?)> StoredContacts() =>
        _db.Nurses.AsNoTracking().OrderBy(n => n.Id).Select(n => new { n.Email, n.EmployeeNumber }).AsEnumerable()
            .Select(n => (n.Email, n.EmployeeNumber)).ToList();

    [Theory]
    [InlineData(" TEST-N0101 ", "TEST-N0101")]
    [InlineData("test-n0101", "test-n0101")]
    [Trait("Risk", "R-127")]
    [Trait("Scenario", "F-17.24")]
    public async Task Create_StoresTheEmailTrimmedInLowerCase_AndTheNumberTrimmedAsTyped(string number, string storedNumber)
    {
        var result = await _service.CreateAsync(Save("  Emily.Unit@Hospital.TEST ", number, "Unit"));

        Assert.True(result.Success, result.Error);
        Assert.Equal<(string?, string?)>(("emily.unit@hospital.test", storedNumber), (result.Value!.Email, result.Value.EmployeeNumber));
        Assert.Equal<(string?, string?)>(("emily.unit@hospital.test", storedNumber), StoredContacts()[1]);
    }

    [Theory]
    [InlineData(CarterEmail, "TEST-U0009", "An employee with this email already exists.")]
    [InlineData(" Carter.Unit@Hospital.Test ", "TEST-U0009", "An employee with this email already exists.")]
    [InlineData("other.unit@hospital.test", "TEST-U0001", "An employee with this employee number already exists.")]
    [InlineData("other.unit@hospital.test", " TEST-U0001 ", "An employee with this employee number already exists.")]
    [Trait("Risk", "R-127")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-17.24")]
    public async Task Create_EmailOrNumberOfAnotherNurse_IsConflictWithTheFixedText_AndStoresNothing(string email, string number, string detail)
    {
        var result = await _service.CreateAsync(Save(email, number, "Second"));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, detail), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (CarterEmail, "TEST-U0001") }, StoredContacts());
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("create", "bennett.unit@hospital.test", "TEST-U0009", "An employee with this email already exists.")]
    [InlineData("create", " Bennett.Unit@Hospital.Test ", "TEST-U0009", "An employee with this email already exists.")]
    [InlineData("create", "other.unit@hospital.test", "TEST-D0001", "An employee with this employee number already exists.")]
    [InlineData("update", "bennett.unit@hospital.test", "TEST-U0001", "An employee with this email already exists.")]
    [InlineData("update", CarterEmail, "TEST-D0001", "An employee with this employee number already exists.")]
    [Trait("Risk", "R-133")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.2")]
    public async Task CreateOrUpdate_EmailOrNumberOfADoctor_IsConflictWithTheFixedText_AndStoresNothing(string action, string email,
        string number, string detail)
    {
        // Doctors and nurses form one HR register (Q-147 5).
        _db.AddDoctor("Bennett", email: "bennett.unit@hospital.test", employeeNumber: "TEST-D0001");

        var result = action == "create"
            ? await _service.CreateAsync(Save(email, number, "Second"))
            : await _service.UpdateAsync(_nurseId, Save(email, number));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, detail), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (CarterEmail, "TEST-U0001") }, StoredContacts());
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-127")]
    [Trait("Scenario", "F-17.24")]
    public async Task Update_OwnEmailAndNumberSentAgain_IsNotADuplicate_AndSaves()
    {
        var result = await _service.UpdateAsync(_nurseId, Save(CarterEmail, "TEST-U0001", "Carter-Moved"));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal("Carter-Moved", _db.Nurses.AsNoTracking().Single().LastName);
    }

    [Theory]
    [InlineData("another address")]
    [InlineData("an address for an older profile without one")]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-126")]
    [Trait("Scenario", "F-17.25")]
    public async Task Update_EmailOfLinkedNurse_IsConflictWithTheFixedText_AndChangesNothing(string what)
    {
        var account = _db.AddUser("sub-carter", "carter.account", email: CarterEmail);
        var nurse = _db.Nurses.Single();
        nurse.UserId = account.Id;
        // An older linked profile gets an email only after the link is removed, even its own account's (Q-146 6).
        nurse.Email = what == "another address" ? CarterEmail : null;
        _db.SaveChanges();
        var before = StoredContacts();

        var result = await _service.UpdateAsync(_nurseId, Save(what == "another address" ? "other.unit@hospital.test" : CarterEmail, "TEST-U0001"));

        Assert.Equal<(ResultStatus, string?)>(
            (ResultStatus.Conflict, "The email of a nurse who is linked to an account cannot be changed. Remove the link first."),
            (result.Status, result.Error));
        Assert.Equal(before, StoredContacts());
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(" Carter.Unit@Hospital.Test ", "TEST-U0001")]
    [InlineData(CarterEmail, "TEST-U0009")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.25")]
    public async Task Update_LinkedNurse_SameEmailInOtherCaseOrNumberChanged_Saves(string email, string number)
    {
        var account = _db.AddUser("sub-carter", "carter.account", email: CarterEmail);
        _db.Nurses.Single().UserId = account.Id;
        _db.SaveChanges();

        var result = await _service.UpdateAsync(_nurseId, Save(email, number));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal(new (string?, string?)[] { (CarterEmail, number) }, StoredContacts());
    }

    [Theory]
    [InlineData("first name", "[\"FirstName\"]")]
    [InlineData("last name", "[\"LastName\"]")]
    [InlineData("email", "[\"Email\"]")]
    [InlineData("employee number", "[\"EmployeeNumber\"]")]
    [InlineData("only case and spaces", "[]")]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-17.25")]
    public async Task Update_AuditsWhichFieldsChanged_NeverTheirValues(string change, string fields)
    {
        var dto = change switch
        {
            "first name" => new NurseSaveDto { FirstName = "Emilia", LastName = "Carter", Email = CarterEmail, EmployeeNumber = "TEST-U0001" },
            "last name" => Save(CarterEmail, "TEST-U0001", "Carter-Moved"),
            "email" => Save("new.unit@hospital.test", "TEST-U0001"),
            "employee number" => Save(CarterEmail, "TEST-U0007"),
            _ => Save(" CARTER.unit@hospital.test ", " TEST-U0001 ")
        };
        dto.DepartmentId = _ownDepartment;

        var result = await _service.UpdateAsync(_nurseId, dto);

        Assert.True(result.Success, result.Error);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Nurse.Updated", $"{{\"DepartmentId\":{_ownDepartment},\"ChangedFields\":{fields}}}"), (entry.Action, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-129")]
    [Trait("Scenario", "F-17.3")]
    public async Task List_ShowsEmailNumberAndTheLinkedAccountsUserName_OrNullUntilTheFirstSignIn()
    {
        var account = _db.AddUser("sub-carter", "carter.account", email: CarterEmail);
        _db.Nurses.Single().UserId = account.Id;
        _db.Nurses.Add(new Nurse { FirstName = "James", LastName = "Whitfield", Email = "james.unit@hospital.test", EmployeeNumber = "TEST-U0002" });
        _db.SaveChanges();

        var nurses = await _service.GetAllAsync();

        Assert.Equal(new (string, string?, string?, string?)[]
            {
                ("Carter", CarterEmail, "TEST-U0001", "carter.account"),
                ("Whitfield", "james.unit@hospital.test", "TEST-U0002", null)
            },
            nurses.Select(n => (n.LastName, n.Email, n.EmployeeNumber, n.LinkedUserName)).ToArray());
    }
}
