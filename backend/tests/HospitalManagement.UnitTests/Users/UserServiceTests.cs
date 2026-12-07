using Data;
using Domain.Constants;
using Domain.Dtos;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Services.Common;
using Services.PatientService;
using Services.UserService;

namespace HospitalManagement.UnitTests.Users;

/// <summary>
/// User mirroring, login detection, linking and deactivation (ARCHITECTURE §2, §4; BUSINESS_FLOWS F-01, F-12;
/// R-007, R-008, R-013).
/// </summary>
public sealed class UserServiceTests : IDisposable
{
    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private UserService Service => new(_db, _caller, _audit, _cache);

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
    }

    // ---------- Sync on every request (F-01.1) ----------

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.1")]
    public async Task FirstRequest_CreatesProfile_AndAuditsProvisioningAndLogin()
    {
        _caller.As(Roles.Nurse);
        _caller.Subject = "sub-new";
        _caller.UserName = "nurse.new";

        Assert.True(await Service.SyncCurrentUserAsync(), "the first request of an active user must be let in");

        var user = await _db.Users.SingleAsync();
        Assert.Equal(("sub-new", "nurse.new", Roles.Nurse, "session-1"), (user.KeycloakId, user.UserName, user.Role, user.LastSessionId));
        Assert.Equal(new[] { AuditActions.UserProvisioned, AuditActions.UserLogin }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task SameSession_IsNotAnotherLogin_NewSessionIs()
    {
        await Service.SyncCurrentUserAsync();
        _audit.Entries.Clear();

        await Service.SyncCurrentUserAsync(); // same session id: token refresh
        Assert.Empty(_audit.Entries);

        _caller.SessionId = "session-2"; // new interactive sign-in
        await new UserService(_db, _caller, _audit, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync();
        Assert.Equal(new[] { AuditActions.UserLogin }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-12.1")]
    public async Task DeactivatedUser_SyncFails()
    {
        _db.AddUser(_caller.Subject!, _caller.UserName!, isActive: false);

        Assert.False(await Service.SyncCurrentUserAsync(), "a deactivated user must be refused");
        // Refused means refused: no login audited, and nothing cached that would let the next request in (rule 5).
        Assert.Empty(_audit.Entries);
        Assert.False(await Service.SyncCurrentUserAsync(), "the next request of a deactivated user must be refused too");
    }

    [Fact]
    [Trait("Risk", "R-077")]
    public async Task ProfileFollowsTheToken()
    {
        await Service.SyncCurrentUserAsync();
        _caller.UserName = "renamed.user";
        _caller.As(Roles.Doctor);
        _caller.SessionId = "session-2";

        await new UserService(_db, _caller, _audit, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync();

        var user = await _db.Users.SingleAsync();
        Assert.Equal(("renamed.user", Roles.Doctor), (user.UserName, user.Role));
    }

    // ---------- Status (F-12) ----------

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-12.1")]
    public async Task Deactivate_TakesEffectAtOnceOnThisInstance_AndIsAudited()
    {
        var nurse = _db.AddUser("sub-nurse", "nurse.user");
        var nurseCaller = new FakeCaller { Subject = "sub-nurse", UserName = "nurse.user" }.As(Roles.Nurse);
        Assert.True(await new UserService(_db, nurseCaller, _audit, _cache).SyncCurrentUserAsync(), "the nurse's first request must be let in"); // now cached

        var result = await Service.SetActiveAsync(nurse.Id, false);

        Assert.False(result.Value!.IsActive, "the user must be stored as inactive");
        var deactivated = Assert.Single(_audit.Entries, e => e.Action == AuditActions.UserDeactivated);
        Assert.Equal(nurse.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), deactivated.EntityId); // the nurse, not the caller (rule 10)
        // The cache entry was evicted, so the next request of that user is refused.
        Assert.False(await new UserService(_db, nurseCaller, _audit, _cache).SyncCurrentUserAsync(), "the next request of the deactivated user must be refused at once");
    }

    [Fact]
    [Trait("Risk", "R-007")]
    public async Task Deactivate_Yourself_IsInvalid()
    {
        var me = _db.AddUser(_caller.Subject!, _caller.UserName!);

        Assert.Equal(ResultStatus.Invalid, (await Service.SetActiveAsync(me.Id, false)).Status);
        Assert.True((await _db.Users.SingleAsync()).IsActive, "deactivating yourself must leave your account active");
        Assert.Empty(_audit.Entries); // a refused change is not audited as made (rule 5)
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task SetActive_NoChange_WritesNoAuditEntry()
    {
        var user = _db.AddUser("sub-x", "x.user");

        await Service.SetActiveAsync(user.Id, true);

        Assert.Empty(_audit.Entries);
    }

    // ---------- Linking (F-01.4, F-01.5) ----------

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.5")]
    public async Task Link_WrongPatientCorrected_UnlinkThenCorrectThenLink_ReplacesTheLink_AndAuditsEveryStep()
    {
        var serviceId = _db.AddService().Id;
        var wrong = _db.AddPatient(serviceId, "First", email: "pat.link@hospital.test"); // registered by mistake with this person's email
        var right = _db.AddPatient(serviceId, "Second", email: "second.link@hospital.test");
        var user = _db.AddUser("sub-p", "patient.user", email: "pat.link@hospital.test");
        var patients = new PatientServiceImp(_db, _caller, _audit, TestClock.Create()); // _caller is an Admin: only Admin changes an email (Q-073)
        PatientCreationDto Dto(string name, string email) => TestDb.PatientDto(name, email, serviceId);
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = wrong.Id })).Status); // rule 18

        // Q-080: remove the link, correct the wrong patient's email, give the right patient the person's email, link again.
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto())).Status);
        Assert.Equal(ResultStatus.Ok, (await patients.UpdateAsync(wrong.Id, Dto("First", "first.corrected@hospital.test"))).Status);
        Assert.Equal(ResultStatus.Ok, (await patients.UpdateAsync(right.Id, Dto("Second", "pat.link@hospital.test"))).Status);
        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = right.Id });

        Assert.Equal((ResultStatus.Ok, (int?)right.Id), (result.Status, result.Value!.PatientId));
        Assert.Null((await _db.Patients.AsNoTracking().SingleAsync(p => p.Id == wrong.Id)).UserId);
        Assert.Equal(new[] { "User.Linked", "User.Linked", "Patient.Updated", "Patient.Updated", "User.Linked" }, _audit.Actions.ToArray());
    }

    [Theory]
    [InlineData("doctor")]
    [InlineData("patient")]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-01.4")]
    public async Task Link_RecordOwnedByAnotherUser_IsConflict_AndChangesNothing(string kind)
    {
        var serviceId = _db.AddService().Id;
        var doctor = _db.AddDoctor();
        // Both accounts carry the patient's email, so only the already-linked rule can refuse (Q-065).
        var patient = _db.AddPatient(serviceId, email: "shared.owner@hospital.test");
        var owner = _db.AddUser("sub-owner", "owner", email: "shared.owner@hospital.test");
        var other = _db.AddUser("sub-other", "other", email: "shared.owner@hospital.test");
        await Service.LinkAsync(owner.Id, kind == "doctor" ? new UserLinkDto { DoctorId = doctor.Id } : new UserLinkDto { PatientId = patient.Id });

        var result = await Service.LinkAsync(other.Id,
            kind == "doctor" ? new UserLinkDto { DoctorId = doctor.Id } : new UserLinkDto { PatientId = patient.Id });

        Assert.Equal(ResultStatus.Conflict, result.Status);
        var linkedUserId = kind == "doctor" ? (await _db.Doctors.SingleAsync()).UserId : (await _db.Patients.SingleAsync()).UserId;
        Assert.Equal(owner.Id, linkedUserId);
    }

    [Fact]
    [Trait("Risk", "R-076")]
    public async Task Link_UnknownUserOrRecord_IsRefused()
    {
        var user = _db.AddUser("sub-u", "u");

        Assert.Equal(ResultStatus.NotFound, (await Service.LinkAsync(999, new UserLinkDto { PatientId = 1 })).Status);
        Assert.Equal(ResultStatus.Invalid, (await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = 999 })).Status);
        Assert.Equal(ResultStatus.Invalid, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = 999 })).Status);
    }

    // R-008's Evidence cell: "a new link replaces the old one". The direct replacement of a patient link (no unlink
    // in between) still happens when the account's email now matches another patient (Q-069).
    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.5")]
    public async Task Link_AnotherPatientAfterTheAccountEmailChanged_ReplacesThePatientLink_AndAuditsBoth()
    {
        var serviceId = _db.AddService().Id;
        var first = _db.AddPatient(serviceId, "First", email: "first.link@hospital.test");
        var second = _db.AddPatient(serviceId, "Second", email: "second.link@hospital.test");
        var user = _db.AddUser("sub-p", "patient.user", email: "first.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = first.Id })).Status); // rule 18
        user.Email = "second.link@hospital.test"; // a later sign-in after the Keycloak administrator changed the email
        await _db.SaveChangesAsync();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = second.Id });

        Assert.Equal((ResultStatus.Ok, (int?)second.Id), (result.Status, result.Value!.PatientId));
        Assert.Null((await _db.Patients.AsNoTracking().SingleAsync(p => p.Id == first.Id)).UserId);
        Assert.Equal(new[] { "User.Linked", "User.Linked" }, _audit.Actions.ToArray());
    }

    // A deliberate pin of R-083 (rule 11, RISK_REGISTER Q-091): today a link request that leaves out the patient id
    // removes the account's patient link (API_ENDPOINTS: `null` clears a link). If the product owner decides otherwise,
    // this test must change with the code.
    [Fact]
    [Trait("Risk", "R-083")]
    [Trait("Risk", "R-013")]
    public async Task Link_DoctorOnly_ClearsTheAccountsPatientLink_AsToday()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: "both.link@hospital.test");
        var doctor = _db.AddDoctor();
        var user = _db.AddUser("sub-both", "both.user", email: "both.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id, PatientId = patient.Id })).Status); // rule 18
        _audit.Entries.Clear();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id });

        int? noPatient = null;
        Assert.Equal((ResultStatus.Ok, (int?)doctor.Id, noPatient), (result.Status, result.Value!.DoctorId, result.Value.PatientId));
        Assert.Null((await _db.Patients.AsNoTracking().SingleAsync()).UserId);
        Assert.Equal(new[] { "User.Linked" }, _audit.Actions.ToArray());
    }

    // ---------- Email check of a patient link (F-01.8, Q-065 … Q-069) ----------

    // Q-066. A literal, not UserService.EmailMismatch (rule 2).
    private const string Mismatch = "The account's email does not match the patient's email.";

    [Theory]
    [InlineData("someone.else@hospital.test")] // another person
    [InlineData("ana.link@hospital.tes")]      // one character short
    [InlineData("ana .link@hospital.test")]    // a space inside is not trimmed
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.8")]
    public async Task Link_PatientEmailDiffers_IsConflictWithTheFixedText_AndKeepsTheOldLinks(string targetEmail)
    {
        var serviceId = _db.AddService().Id;
        var own = _db.AddPatient(serviceId, "Own", email: "ana.link@hospital.test");
        var target = _db.AddPatient(serviceId, "Target", email: targetEmail);
        var doctor = _db.AddDoctor("Own");
        var user = _db.AddUser("sub-ana", "ana.link", email: "ana.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id, PatientId = own.Id })).Status);
        _audit.Entries.Clear();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = target.Id });

        Assert.Equal((ResultStatus.Conflict, Mismatch), (result.Status, result.Error));
        Assert.Equal(user.Id, (await _db.Patients.SingleAsync(p => p.Id == own.Id)).UserId); // the old links are not cleared (rule 5)
        Assert.Equal(user.Id, (await _db.Doctors.SingleAsync(d => d.Id == doctor.Id)).UserId);
        Assert.Null((await _db.Patients.SingleAsync(p => p.Id == target.Id)).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-01.8")]
    public async Task Link_AccountWithoutEmail_IsConflict_AndLinksNothing(string? accountEmail)
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: "ana.link@hospital.test");
        var user = _db.AddUser("sub-ana", "ana.link", email: accountEmail);

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id });

        Assert.Equal((ResultStatus.Conflict, Mismatch), (result.Status, result.Error)); // Q-067: the same answer as a mismatch
        Assert.Null((await _db.Patients.SingleAsync()).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("  Ana.Link@Hospital.Test ", "ana.link@hospital.test")]   // account side: case and outer spaces
    [InlineData("ANA.LINK@HOSPITAL.TEST", "ana.link@hospital.test")]      // account side: case only
    [InlineData("\tana.link@hospital.test\n", "ana.link@hospital.test")]  // account side: other outer white space
    [InlineData("ana.link@hospital.test", " Ana.Link@Hospital.TEST  ")]   // patient side: stored normalised since Q-053, compared normalised anyway (Q-065)
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.8")]
    public async Task Link_EmailsDifferOnlyInLetterCaseOrOuterSpaces_LinksAndAudits(string accountEmail, string patientEmail)
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: patientEmail);
        var user = _db.AddUser("sub-ana", "ana.link", email: accountEmail);

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id });

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(user.Id, (await _db.Patients.SingleAsync()).UserId);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.UserLinked, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)), (entry.Action, entry.EntityId));
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.8")]
    public async Task Link_SamePatientSentAgain_AfterTheAccountEmailChanged_IsConflict_AndKeepsTheLink()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: "ana.link@hospital.test");
        var user = _db.AddUser("sub-ana", "ana.link", email: "ana.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id })).Status);
        user.Email = "ana.changed@hospital.test"; // a later sign-in with another email (SyncCurrentUserAsync copies it)
        await _db.SaveChangesAsync();
        _audit.Entries.Clear();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id });

        Assert.Equal((ResultStatus.Conflict, Mismatch), (result.Status, result.Error)); // Q-069: checked every time
        Assert.Equal(user.Id, (await _db.Patients.SingleAsync()).UserId);               // the existing link stays (Q-069)
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-01.4")]
    public async Task Link_PatientLinkedToAnotherAccount_EmailAlsoDiffers_ReportsTheExistingLink()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: "owner.link@hospital.test");
        var owner = _db.AddUser("sub-owner", "owner", email: "owner.link@hospital.test");
        var other = _db.AddUser("sub-other", "other", email: "other.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(owner.Id, new UserLinkDto { PatientId = patient.Id })).Status);
        _audit.Entries.Clear();

        var result = await Service.LinkAsync(other.Id, new UserLinkDto { PatientId = patient.Id });

        // Q-066: the already-linked answer is checked first. The id is the one this test created (rule 3).
        Assert.Equal((ResultStatus.Conflict, $"Patient with ID {patient.Id} is already linked to another user"), (result.Status, result.Error));
        Assert.Equal(owner.Id, (await _db.Patients.SingleAsync()).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    public async Task Link_ClearingThePatientLink_AccountWithoutEmail_ClearsIt_AndIsAudited()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: "ana.link@hospital.test");
        var user = _db.AddUser("sub-ana", "ana.link", email: "ana.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id })).Status);
        user.Email = null; // a later sign-in without an email
        await _db.SaveChangesAsync();
        _audit.Entries.Clear();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto());

        Assert.Equal(ResultStatus.Ok, result.Status); // Q-065: clearing a link is not checked
        Assert.Null((await _db.Patients.SingleAsync()).UserId);
        Assert.Equal(new[] { AuditActions.UserLinked }, _audit.Actions.ToArray());
    }

    // ---------- Added after mutation testing (phase 5) ----------

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task NewSession_OnTheSameInstance_IsANewLogin()
    {
        await Service.SyncCurrentUserAsync();
        _audit.Entries.Clear();
        _caller.SessionId = "session-2";

        await Service.SyncCurrentUserAsync(); // same cache, different session

        Assert.Equal(new[] { AuditActions.UserLogin }, _audit.Actions.ToArray());
    }

    /// <summary>
    /// By design a known session is not re-read from the database for a few minutes (ARCHITECTURE §3); deactivation
    /// through the API evicts it on this instance (tested above). Other instances keep it: R-039.
    /// </summary>
    [Fact]
    [Trait("Risk", "R-039")]
    public async Task KnownSession_IsServedFromTheCache()
    {
        await Service.SyncCurrentUserAsync();
        (await _db.Users.SingleAsync()).IsActive = false; // changed behind the service's back
        await _db.SaveChangesAsync();

        Assert.True(await Service.SyncCurrentUserAsync(), "a known session is served from the cache, even after the user was deactivated (R-039)");
    }

    [Fact]
    [Trait("Risk", "R-015")]
    [Trait("Risk", "R-024")]
    public async Task TokenWithoutHospitalRole_GetsAProfileWithoutRole()
    {
        _caller.RoleSet.Clear();
        _caller.RoleSet.Add("offline_access");

        Assert.True(await Service.SyncCurrentUserAsync(), "a token without a hospital role still gets a profile");
        Assert.Null((await _db.Users.SingleAsync()).Role);
    }

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Risk", "R-013")]
    public async Task Reactivate_IsAuditedAsActivation()
    {
        var user = _db.AddUser("sub-x", "x.user", isActive: false);

        var result = await Service.SetActiveAsync(user.Id, true);

        Assert.True(result.Value!.IsActive, "the reactivated user must be stored as active");
        Assert.Equal(new[] { AuditActions.UserActivated }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-01.5")]
    public async Task Link_ReplacesThePreviousDoctorLink_AndTheProfileShowsIt()
    {
        var first = _db.AddDoctor("First");
        var second = _db.AddDoctor("Second");
        var user = _db.AddUser("sub-d", "doctor.user");

        await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = first.Id });
        var result = await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = second.Id });

        Assert.Equal(second.Id, result.Value!.DoctorId);
        Assert.Null((await _db.Doctors.SingleAsync(d => d.Id == first.Id)).UserId);
    }

    [Fact]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-010")]
    public async Task CurrentIds_BelongToTheCaller_NotToAnyLinkedUser()
    {
        var serviceId = _db.AddService().Id;
        var someoneElse = _db.AddUser("sub-else", "else.user", email: "theirs.link@hospital.test");
        var me = _db.AddUser(_caller.Subject!, _caller.UserName!, email: "mine.link@hospital.test");
        var theirDoctor = _db.AddDoctor("Theirs");
        var theirPatient = _db.AddPatient(serviceId, "Theirs", email: "theirs.link@hospital.test");
        var myDoctor = _db.AddDoctor("Mine");
        var myPatient = _db.AddPatient(serviceId, "Mine", email: "mine.link@hospital.test");
        await Service.LinkAsync(someoneElse.Id, new UserLinkDto { DoctorId = theirDoctor.Id, PatientId = theirPatient.Id });
        await Service.LinkAsync(me.Id, new UserLinkDto { DoctorId = myDoctor.Id, PatientId = myPatient.Id });

        Assert.Equal(myDoctor.Id, await Service.GetCurrentDoctorIdAsync());
        Assert.Equal(myPatient.Id, await Service.GetCurrentPatientIdAsync());
    }

    [Fact]
    [Trait("Risk", "R-024")]
    public async Task RequestWithoutSubject_IsLetThrough_WithoutCreatingAProfile()
    {
        _caller.Subject = null;

        Assert.True(await Service.SyncCurrentUserAsync(), "a request without a subject is let through");
        Assert.Empty(_db.Users);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-077")]
    public async Task CurrentProfileAndUserList()
    {
        Assert.Null(await Service.GetCurrentAsync());
        _db.AddUser("sub-b", "b.user");
        _db.AddUser(_caller.Subject!, "a.user");

        Assert.Equal("a.user", (await Service.GetCurrentAsync())!.UserName);
        Assert.Equal(new[] { "a.user", "b.user" }, (await Service.GetAllAsync()).Select(u => u.UserName).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-021")]
    public async Task CurrentDoctorAndPatientIds_FollowTheLink()
    {
        var serviceId = _db.AddService().Id;
        var doctor = _db.AddDoctor();
        var patient = _db.AddPatient(serviceId, email: "caller.link@hospital.test");
        var user = _db.AddUser(_caller.Subject!, _caller.UserName!, email: "caller.link@hospital.test");
        Assert.Null(await Service.GetCurrentDoctorIdAsync());

        await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id, PatientId = patient.Id });

        Assert.Equal(doctor.Id, await Service.GetCurrentDoctorIdAsync());
        Assert.Equal(patient.Id, await Service.GetCurrentPatientIdAsync());
    }

    // ---------- Archived patients (RISK_REGISTER Q-095 E) ----------

    [Fact]
    [Trait("Risk", "R-085")]
    [Trait("Risk", "R-008")]
    public async Task Link_ToAnArchivedPatient_IsConflict_AndLinksNothing()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: "archived.link@hospital.test");
        patient.ArchivedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        await _db.SaveChangesAsync();
        var user = _db.AddUser("sub-archived", "archived.user", email: "archived.link@hospital.test");

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id });

        Assert.Equal((ResultStatus.Conflict, "The patient is archived."), (result.Status, result.Error));
        Assert.Null(_db.Patients.AsNoTracking().Single().UserId);
        Assert.Empty(_audit.Entries);
        // Positive control: after a restore the same link is made (rule 4).
        patient.ArchivedAt = null;
        await _db.SaveChangesAsync();
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id })).Status);
        Assert.Equal(user.Id, _db.Patients.AsNoTracking().Single().UserId);
    }

    [Fact]
    [Trait("Risk", "R-085")]
    public async Task Link_RepeatedForTheSameAccount_KeepsTheLinkOfAnArchivedPatient()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: "kept.link@hospital.test");
        var user = _db.AddUser("sub-kept", "kept.user", email: "kept.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id })).Status); // rule 18
        patient.ArchivedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        await _db.SaveChangesAsync();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id });

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(user.Id, _db.Patients.AsNoTracking().Single().UserId);
    }
}
