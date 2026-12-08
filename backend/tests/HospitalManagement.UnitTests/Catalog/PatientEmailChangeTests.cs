using Data;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Services.Common;
using Services.PatientService;

namespace HospitalManagement.UnitTests.Catalog;

/// <summary>
/// Who may change a patient's email and when (RISK_REGISTER Q-073, Q-074, Q-075, Q-079, Q-081; BUSINESS_FLOWS F-02.7,
/// F-02.10, F-02.11). Order: 404, 400, 403 (non-admin changes the email), 409 linked, 409 duplicate. The row lock
/// (Q-085) needs PostgreSQL: PatientEmailChangeTests in the API tests.
/// </summary>
public sealed class PatientEmailChangeTests : IDisposable
{
    // Literals, not the service's constants (assertion rule 2).
    // A refusal without a text (an empty 403) and a patient linked to nobody; named, so the tuples below need no cast.
    private static string? NoText => null;
    private static int? NoUser => null;

    private const string LinkedDetail = "The email of a patient who is linked to an account cannot be changed. Remove the link first."; // Q-079

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new();
    private readonly int _serviceId;

    public PatientEmailChangeTests() => _serviceId = _db.AddService().Id;
    public void Dispose() => _db.Dispose();

    private PatientServiceImp Service => new(_db, _caller, _audit, TestClock.Create());

    /// <summary>The caller holds exactly these roles, comma-separated.</summary>
    private void ActAs(string roles)
    {
        _caller.RoleSet.Clear();
        _caller.RoleSet.UnionWith(roles.Split(','));
    }

    private PatientCreationDto Dto(string name, string email, int? serviceId = null) =>
        TestDb.PatientDto(name, email, serviceId ?? _serviceId);

    private (string? Name, string? Email, int ServiceId, int? UserId) Stored(int id)
    {
        var p = _db.Patients.AsNoTracking().Single(x => x.Id == id);
        return (p.FullName(), p.Email, p.ServiceId, p.UserId);
    }

    private Patient Linked(string email)
    {
        var patient = _db.AddPatient(_serviceId, "Ana Example", email);
        patient.UserId = _db.AddUser("sub-ana", "ana.user", email: email).Id;
        _db.SaveChanges();
        return patient;
    }

    // ---------- F-02.10: only Admin changes the email ----------

    // Break exception: only a row with two roles was removed (every account has one role, Q-115); the rest is unchanged and its breaks still apply.
    [Theory]
    [InlineData("Nurse", "ana.other@hospital.test")]
    [InlineData("Nurse", "ana@hospital.tes")]               // one character short: any difference counts
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.10")]
    public async Task Update_NonAdminChangesTheEmail_IsForbiddenWithoutText_AndChangesNothing(string roles, string email)
    {
        var ana = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        ActAs(roles);

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Renamed", email));

        Assert.Equal((ResultStatus.Forbidden, NoText), (result.Status, result.Error)); // an empty 403 (Q-073)
        Assert.Equal(("Ana Example", "ana@hospital.test", _serviceId, NoUser), Stored(ana.Id)); // the name is not saved either
        Assert.Empty(_audit.Entries); // positive control: Update_AdminChangesTheEmail_… finds Patient.Updated (rule 4)
    }

    [Theory]
    [InlineData("ana@hospital.test")]
    [InlineData(" ANA@Hospital.Test ")]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.7")]
    public async Task Update_NurseKeepsTheEmailInAnyCaseOrSpaces_IsOk_AndListsOnlyTheName(string email)
    {
        var ana = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        ActAs("Nurse");

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Renamed", email));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(("Ana Renamed", "ana@hospital.test", _serviceId, NoUser), Stored(ana.Id));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Patient.Updated", """{"ChangedFields":["LastName"]}"""), (entry.Action, entry.Details));
    }

    // Break exception: only a row with two roles was removed (every account has one role, Q-115); the rest is unchanged and its breaks still apply.
    [Theory]
    [InlineData("Admin")]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.10")]
    public async Task Update_AdminChangesTheEmail_IsOk_StoresItNormalised_AndAuditsTheFieldOnly(string roles)
    {
        var ana = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        ActAs(roles);

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Example", " Ana.New@Hospital.Test"));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(("Ana Example", "ana.new@hospital.test", _serviceId, NoUser), Stored(ana.Id));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Patient.Updated", """{"ChangedFields":["Email"]}"""), (entry.Action, entry.Details)); // Q-075: no address
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-076")]
    [Trait("Scenario", "F-02.10")]
    public async Task Update_MissingPatient_NurseChangingTheEmail_IsNotFound()
    {
        ActAs("Nurse");

        var result = await Service.UpdateAsync(999, Dto("Nobody Example", "nobody@hospital.test"));

        Assert.Equal((ResultStatus.NotFound, "Patient with ID 999 not found"), (result.Status, result.Error)); // 404 first (Q-073)
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-076")]
    [Trait("Scenario", "F-02.10")]
    public async Task Update_UnknownService_NurseChangingTheEmail_IsInvalid()
    {
        var ana = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        ActAs("Nurse");

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Example", "ana.other@hospital.test", _serviceId + 1000));

        Assert.Equal((ResultStatus.Invalid, $"Service with ID {_serviceId + 1000} not found"), (result.Status, result.Error)); // 400 before 403
        Assert.Equal(("Ana Example", "ana@hospital.test", _serviceId, NoUser), Stored(ana.Id));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-02.10")]
    public async Task Update_NurseChangesTheEmailOfALinkedPatient_IsForbidden_NotTheLinkConflict()
    {
        var ana = Linked("ana@hospital.test");
        var userId = ana.UserId;
        ActAs("Nurse");

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Example", "ana.other@hospital.test"));

        Assert.Equal((ResultStatus.Forbidden, NoText), (result.Status, result.Error)); // 403 before 409 (Q-073)
        Assert.Equal(("Ana Example", "ana@hospital.test", _serviceId, userId), Stored(ana.Id));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.10")]
    public async Task Update_NurseGivesAnotherPatientsEmail_IsForbidden_NotTheDuplicateConflict()
    {
        var ben = _db.AddPatient(_serviceId, "Ben Example", "ben@hospital.test");
        var ana = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        ActAs("Nurse");

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Example", "ben@hospital.test"));

        Assert.Equal((ResultStatus.Forbidden, NoText), (result.Status, result.Error));
        Assert.Equal(("Ana Example", "ana@hospital.test"), (Stored(ana.Id).Name, Stored(ana.Id).Email));
        Assert.Equal(("Ben Example", "ben@hospital.test"), (Stored(ben.Id).Name, Stored(ben.Id).Email));
        Assert.Empty(_audit.Entries);
    }

    // ---------- F-02.11: a linked patient's email stays until the link is removed ----------

    // Break exception: only a row with two roles was removed (every account has one role, Q-115); the rest is unchanged and its breaks still apply.
    [Theory]
    [InlineData("Admin")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.11")]
    public async Task Update_AdminChangesTheEmailOfALinkedPatient_IsConflictWithTheFixedText_AndChangesNothing(string roles)
    {
        var ana = Linked("ana@hospital.test");
        var userId = ana.UserId;
        ActAs(roles);

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Renamed", "ana.new@hospital.test"));

        Assert.Equal((ResultStatus.Conflict, LinkedDetail), (result.Status, result.Error));
        Assert.Equal(("Ana Example", "ana@hospital.test", _serviceId, userId), Stored(ana.Id));
        Assert.Empty(_audit.Entries); // positive control: Update_AdminRenamesALinkedPatient_… finds Patient.Updated
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.11")]
    public async Task Update_AdminGivesALinkedPatientAnotherPatientsEmail_ReportsTheLink_NotTheDuplicate()
    {
        _db.AddPatient(_serviceId, "Ben Example", "ben@hospital.test");
        var ana = Linked("ana@hospital.test");
        ActAs("Admin");

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Example", "ben@hospital.test"));

        Assert.Equal((ResultStatus.Conflict, LinkedDetail), (result.Status, result.Error)); // Q-079: before the duplicate
        Assert.Equal("ana@hospital.test", Stored(ana.Id).Email);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("ana@hospital.test")]
    [InlineData("  ANA@hospital.TEST ")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.11")]
    public async Task Update_AdminRenamesALinkedPatient_KeepingTheEmail_IsOk_AndKeepsTheLink(string email)
    {
        var ana = Linked("ana@hospital.test");
        var userId = ana.UserId;
        ActAs("Admin");

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Renamed", email));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(("Ana Renamed", "ana@hospital.test", _serviceId, userId), Stored(ana.Id));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Patient.Updated", """{"ChangedFields":["LastName"]}"""), (entry.Action, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-082")]
    [Trait("Scenario", "F-02.11")]
    public async Task Update_AdminChangesTheEmail_OnceTheLinkIsRemoved_IsOk()
    {
        var ana = Linked("ana@hospital.test");
        ana.UserId = null;
        _db.SaveChanges();
        ActAs("Admin");

        var result = await Service.UpdateAsync(ana.Id, Dto("Ana Example", "ana.new@hospital.test"));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(("Ana Example", "ana.new@hospital.test", _serviceId, NoUser), Stored(ana.Id));
    }
}
