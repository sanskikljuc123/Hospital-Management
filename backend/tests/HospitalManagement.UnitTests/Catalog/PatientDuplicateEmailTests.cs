using System.Globalization;
using Data;
using Domain.Dtos;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Services.Common;
using Services.PatientService;

namespace HospitalManagement.UnitTests.Catalog;

/// <summary>
/// R-049 (RISK_REGISTER Q-053, Q-054, Q-056): one patient per email, compared and stored trimmed and lower-cased. The
/// in-memory provider has no unique index; the database guard is proven by the API tests (PatientDuplicateTests,
/// ConcurrentRegistrationTests).
/// </summary>
public sealed class PatientDuplicateEmailTests : IDisposable
{
    // Q-056. A literal, not the service's constant (assertion rule 2).
    private const string DuplicateDetail = "A patient with this email is already registered.";

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly int _serviceId;

    public PatientDuplicateEmailTests() => _serviceId = _db.AddService().Id;
    public void Dispose() => _db.Dispose();

    private PatientServiceImp Service => new(_db, new FakeCaller(), _audit); // an Admin by default: some tests change an email (Q-073)

    // Phone and service as AddPatient stores them, so only the fields a test changes differ.
    private PatientCreationDto Dto(string name, string email) =>
        new() { UserName = name, Phone = 10000000, Email = email, ServiceId = _serviceId };

    private (int, string?, string?)[] Stored() =>
        _db.Patients.AsNoTracking().OrderBy(p => p.Id).Select(p => new { p.Id, p.UserName, p.Email }).AsEnumerable()
            .Select(p => (p.Id, p.UserName, p.Email)).ToArray();

    [Theory]
    [InlineData("ana@hospital.test")]
    [InlineData("ANA@Hospital.TEST")]
    [InlineData("  ana@hospital.test")]
    [InlineData("ana@hospital.test  ")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.3")]
    public async Task Create_EmailOfAnotherPatient_IsConflict_StoresNothing_AndAuditsNothing(string email)
    {
        var existing = _db.AddPatient(_serviceId, "Existing Patient", "ana@hospital.test");

        var result = await Service.CreateAsync(Dto("Second Registration", email));

        Assert.Equal((ResultStatus.Conflict, DuplicateDetail), (result.Status, result.Error));
        Assert.Equal(new[] { (existing.Id, (string?)"Existing Patient", (string?)"ana@hospital.test") }, Stored());
        // Positive control for the empty audit: Create_NewEmail_IsStoredTrimmedAndLowerCased_AndAudited (rule 4).
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.3")]
    public async Task Create_NewEmail_IsStoredTrimmedAndLowerCased_AndAudited()
    {
        _db.AddPatient(_serviceId, "Existing Patient", "ana@hospital.test"); // another patient exists: the check is per email

        var result = await Service.CreateAsync(Dto("New Person", "  New.Person@Hospital.TEST "));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("new.person@hospital.test", _db.Patients.AsNoTracking().Single(p => p.Id == result.Value!.Id).Email);
        Assert.Equal(new[] { "Patient.Created" }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-076")]
    [Trait("Scenario", "F-02.3")]
    public async Task Create_UnknownServiceAndEmailOfAnotherPatient_IsInvalid_NotConflict()
    {
        _db.AddPatient(_serviceId, "Existing Patient", "ana@hospital.test");

        // Q-059: the unknown service wins over the duplicate email.
        var result = await Service.CreateAsync(new PatientCreationDto
        { UserName = "Second Registration", Phone = 10000000, Email = "ana@hospital.test", ServiceId = _serviceId + 1000 });

        Assert.Equal((ResultStatus.Invalid, $"Service with ID {_serviceId + 1000} not found"), (result.Status, result.Error));
        Assert.Single(_db.Patients); // positive control for the duplicate: Create_EmailOfAnotherPatient_IsConflict_…
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.3")]
    public async Task Create_UnderTurkishCulture_LowerCasesTheEmailInvariantly()
    {
        ServiceResult<PatientDto> result;
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("tr-TR"); // "I" lower-cases to dotless "ı" here (rule 17)
        try { result = await Service.CreateAsync(Dto("Iris Example", "IRIS@HOSPITAL.TEST")); }
        finally { CultureInfo.CurrentCulture = previous; }

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("iris@hospital.test", _db.Patients.AsNoTracking().Single(p => p.Id == result.Value!.Id).Email);
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.3")]
    public async Task Create_EmailInOtherCase_UnderTurkishCulture_IsConflict()
    {
        _db.AddPatient(_serviceId, "Iris Example", "iris@hospital.test");
        ServiceResult<PatientDto> result;
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
        try { result = await Service.CreateAsync(Dto("Second Iris", "IRIS@HOSPITAL.TEST")); }
        finally { CultureInfo.CurrentCulture = previous; }

        Assert.Equal((ResultStatus.Conflict, DuplicateDetail), (result.Status, result.Error));
    }

    [Theory]
    [InlineData("ana@hospital.test")]
    [InlineData(" ANA@hospital.test ")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.7")]
    public async Task Update_KeepingOwnEmail_IsOk_AndEmailIsNotListedAsChanged(string email)
    {
        var own = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        _db.AddPatient(_serviceId, "Somebody Else", "else@hospital.test");

        var result = await Service.UpdateAsync(own.Id, Dto("Ana Renamed", email));

        Assert.Equal(ResultStatus.Ok, result.Status);
        var stored = _db.Patients.AsNoTracking().Single(p => p.Id == own.Id);
        Assert.Equal(("Ana Renamed", "ana@hospital.test"), (stored.UserName, stored.Email));
        // Q-056: only fields whose stored value changed are listed.
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Patient.Updated", """{"ChangedFields":["UserName"]}"""), (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData("ana@hospital.test")]
    [InlineData("Ana@Hospital.Test ")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.7")]
    public async Task Update_ToAnotherPatientsEmail_IsConflict_AndChangesNothing(string email)
    {
        var ana = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        var ben = _db.AddPatient(_serviceId, "Ben Example", "ben@hospital.test");

        var result = await Service.UpdateAsync(ben.Id, Dto("Ben Renamed", email));

        Assert.Equal((ResultStatus.Conflict, DuplicateDetail), (result.Status, result.Error));
        Assert.Equal(new[]
        {
            (ana.Id, (string?)"Ana Example", (string?)"ana@hospital.test"),
            (ben.Id, (string?)"Ben Example", (string?)"ben@hospital.test")
        }, Stored());
        Assert.Empty(_audit.Entries); // positive control: Update_KeepingOwnEmail_… finds Patient.Updated
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.7")]
    public async Task Update_ToANewEmail_IsOk_AndStoredNormalised_AndEmailIsListedAsChanged()
    {
        _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        var ben = _db.AddPatient(_serviceId, "Ben Example", "ben@hospital.test");

        var result = await Service.UpdateAsync(ben.Id, Dto("Ben Example", " Ben.New@Hospital.Test"));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("ben.new@hospital.test", _db.Patients.AsNoTracking().Single(p => p.Id == ben.Id).Email);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Patient.Updated", """{"ChangedFields":["Email"]}"""), (entry.Action, entry.Details));
    }
}
