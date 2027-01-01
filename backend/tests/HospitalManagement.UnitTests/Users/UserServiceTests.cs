using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Time.Testing;
using Services.CareTeamService;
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
    private readonly FakeTimeProvider _clock = TestClock.Create();
    private UserService Service => ServiceOf(_db, _caller, _cache);

    private UserService ServiceOf(ApplicationDbContext db, FakeCaller caller, IMemoryCache cache) =>
        new(db, caller, _audit, cache, new CareTeamService(db, caller, _clock), _clock);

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
        await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync();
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

        await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync();

        var user = await _db.Users.SingleAsync();
        Assert.Equal(("renamed.user", Roles.Doctor), (user.UserName, user.Role));
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Scenario", "F-01.12")]
    public async Task Sync_NewSessionOfAKnownAccount_StoresTheSessionAndTheLoginTime()
    {
        _db.AddUser(_caller.Subject!, _caller.UserName!).LastSessionId = "session-0";
        await _db.SaveChangesAsync();
        var before = DateTime.UtcNow;

        Assert.True(await Service.SyncCurrentUserAsync(), "an active user must be let in");

        var stored = await _db.Users.AsNoTracking().SingleAsync();
        Assert.Equal("session-1", stored.LastSessionId);
        Assert.InRange(stored.LastLoginAt.GetValueOrDefault(), before, DateTime.UtcNow);
        Assert.Equal(new[] { AuditActions.UserLogin }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-077")]
    public async Task Sync_SameSessionWithANewName_StoresTheNameWithoutALogin()
    {
        await Service.SyncCurrentUserAsync();
        _audit.Entries.Clear();
        _caller.UserName = "renamed.user";

        // An expired cache entry: the same session is synced again.
        using var expired = new MemoryCache(new MemoryCacheOptions());
        await ServiceOf(_db, _caller, expired).SyncCurrentUserAsync();

        Assert.Equal("renamed.user", (await _db.Users.AsNoTracking().SingleAsync()).UserName);
        Assert.Empty(_audit.Entries); // positive control (rule 4): the test above finds a login in the same spy
    }

    [Fact]
    [Trait("Risk", "R-077")]
    public async Task Sync_TokenWithoutAUserName_StoresTheSubjectAsTheName()
    {
        _caller.UserName = null;

        await Service.SyncCurrentUserAsync();

        Assert.Equal("sub-caller", (await _db.Users.AsNoTracking().SingleAsync()).UserName);
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Scenario", "F-01.12")]
    public async Task Sync_AuditOfANewAccountFails_IsNotTakenForALostProfileInsert()
    {
        var failure = new DbUpdateException("Simulated audit store failure");
        _audit.FailOnce = failure;

        Assert.Same(failure, await Assert.ThrowsAsync<DbUpdateException>(() => Service.SyncCurrentUserAsync()));
        Assert.Empty(_audit.Entries); // no login recorded as if another request had created the profile
    }

    // ---------- Status (F-12) ----------

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-12.1")]
    public async Task Sync_AccountDeactivatedDuringTheLinkAtSignIn_IsRefusedAndNotTrustedAfterwards()
    {
        _db.AddPatient(_db.AddService().Id, email: AutoEmail);
        SignInAsVerifiedPatient();
        var deactivated = false;
        _audit.AfterLog = action =>
        {
            if (action == AuditActions.UserAutoLinked)
            {
                _db.Users.Single().IsActive = false;
                _db.SaveChanges();
                deactivated = true;
            }
        };

        var first = await Service.SyncCurrentUserAsync();
        Assert.True(deactivated, "the account must have been deactivated while its first request was checked"); // rule 18

        Assert.False(first, "a request still being checked when its account is deactivated must be refused");
        Assert.False(await Service.SyncCurrentUserAsync(), "the next request must not be let in from the cache");
    }

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Risk", "R-091")]
    [Trait("Scenario", "F-12.1")]
    public async Task Sync_DeactivatedPatientInANewSession_IsRefusedAndNotLinked()
    {
        // Positive control (rule 4): Sync_SameSessionThenNewSession_LinksOnlyAtNewSession links the same patient when active.
        var patient = _db.AddPatient(_db.AddService().Id, email: AutoEmail);
        SignInAsVerifiedPatient();
        _db.AddUser(_caller.Subject!, _caller.UserName!, isActive: false, email: AutoEmail);

        Assert.False(await Service.SyncCurrentUserAsync(), "a deactivated user must be refused");

        Assert.Null((await _db.Patients.AsNoTracking().SingleAsync(p => p.Id == patient.Id)).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-12.1")]
    public async Task Deactivate_TakesEffectAtOnceOnThisInstance_AndIsAudited()
    {
        var nurse = _db.AddUser("sub-nurse", "nurse.user");
        var nurseCaller = new FakeCaller { Subject = "sub-nurse", UserName = "nurse.user" }.As(Roles.Nurse);
        Assert.True(await ServiceOf(_db, nurseCaller, _cache).SyncCurrentUserAsync(), "the nurse's first request must be let in"); // now cached

        var result = await Service.SetActiveAsync(nurse.Id, false);

        Assert.False(result.Value!.IsActive, "the user must be stored as inactive");
        var deactivated = Assert.Single(_audit.Entries, e => e.Action == AuditActions.UserDeactivated);
        Assert.Equal(nurse.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), deactivated.EntityId); // the nurse, not the caller (rule 10)
        // The cache entry was evicted, so the next request of that user is refused.
        Assert.False(await ServiceOf(_db, nurseCaller, _cache).SyncCurrentUserAsync(), "the next request of the deactivated user must be refused at once");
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
    [Trait("Risk", "R-007")]
    public async Task Activate_Yourself_IsAccepted_AndChangesNothing()
    {
        var me = _db.AddUser(_caller.Subject!, _caller.UserName!);

        var result = await Service.SetActiveAsync(me.Id, true);

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error)); // only deactivating yourself is refused
        Assert.True((await _db.Users.AsNoTracking().SingleAsync()).IsActive, "the account must stay active");
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-013")]
    public async Task SetActive_NoChange_WritesNoAuditEntry()
    {
        var user = _db.AddUser("sub-x", "x.user");

        await Service.SetActiveAsync(user.Id, true);

        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("Scheduled", 1, "this doctor", 1)]
    [InlineData("Confirmed", 1, "this doctor", 1)]
    [InlineData("Scheduled", 0, "this doctor", 0)] // starts exactly now
    [InlineData("Scheduled", -1, "this doctor", 0)]
    [InlineData("Completed", 1, "this doctor", 0)]
    [InlineData("Cancelled", 1, "this doctor", 0)]
    [InlineData("NoShow", 1, "this doctor", 0)]
    [InlineData("Scheduled", 1, "another doctor", 0)]
    [InlineData("Scheduled", 1, "no doctor profile", 0)]
    [InlineData("Scheduled", 1, "already inactive", 1)]
    [Trait("Risk", "R-055")]
    [Trait("Scenario", "F-12.2")]
    public async Task Deactivate_ReturnsTheNumberOfTheDoctorsFutureAppointments(string status, int ticksFromNow, string of, int expected)
    {
        var account = _db.AddUser("sub-doctor", "doctor.user", isActive: of != "already inactive");
        var doctor = _db.AddDoctor("Own");
        doctor.UserId = of == "no doctor profile" ? null : account.Id;
        var start = TestClock.Now.UtcDateTime.AddTicks(ticksFromNow);
        _db.Appointments.Add(new Appointment
        {
            PatientId = _db.AddPatient(_db.AddService().Id).Id, DoctorId = of == "another doctor" ? _db.AddDoctor("Other").Id : doctor.Id,
            ScheduledAt = start, DurationMinutes = 30, EndsAt = start.AddMinutes(30), Status = Enum.Parse<AppointmentStatus>(status)
        });
        await _db.SaveChangesAsync();

        var result = await Service.SetActiveAsync(account.Id, false);

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal(expected, result.Value!.FutureAppointments);
        Assert.False((await _db.Users.AsNoTracking().SingleAsync()).IsActive, "the account must be stored as inactive");
    }

    // ---------- The doctor link of a deactivated account (Q-219) ----------

    [Theory]
    [InlineData("remove")]
    [InlineData("replace")]
    [InlineData("add")]
    [Trait("Risk", "R-055")]
    [Trait("Risk", "R-131")]
    [Trait("Risk", "R-173")]
    [Trait("Scenario", "F-12.5")]
    public async Task Link_DoctorLinkOfADeactivatedAccountChanged_IsConflict_AndKeepsTheLinks(string change)
    {
        var account = _db.AddUser("sub-doctor", "doctor.user", isActive: false, email: "left.doctor@hospital.test");
        account.Role = Roles.Doctor;
        var (own, other) = (_db.AddDoctor("Own"), _db.AddDoctor("Other", email: "left.doctor@hospital.test"));
        own.UserId = change == "add" ? null : account.Id;
        await _db.SaveChangesAsync();

        var result = await Service.LinkAsync(account.Id, new UserLinkDto { DoctorId = change == "remove" ? null : other.Id });

        Assert.Equal((ResultStatus.Conflict, "Reactivate the account before changing its doctor link."), (result.Status, result.Error));
        // Rule 5; positive control: Link_DeactivatedAccountWithTheDoctorLinkUnchanged_IsAccepted.
        Assert.Equal(new[] { change == "add" ? (int?)null : account.Id, null },
            await _db.Doctors.AsNoTracking().OrderBy(d => d.Id).Select(d => d.UserId).ToArrayAsync());
        Assert.False((await _db.Users.AsNoTracking().SingleAsync()).DoctorAutoLinkBlocked, "a refused change must not block the link at sign-in");
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-055")]
    [Trait("Risk", "R-173")]
    [Trait("Scenario", "F-12.5")]
    public async Task Link_DeactivatedAccountWithTheDoctorLinkUnchanged_IsAccepted(bool hasDoctor)
    {
        var account = _db.AddUser("sub-doctor", "doctor.user", isActive: false, email: "left.doctor@hospital.test");
        var doctor = _db.AddDoctor("Own");
        doctor.UserId = hasDoctor ? account.Id : null;
        var patient = _db.AddPatient(_db.AddService().Id, email: "left.doctor@hospital.test");
        await _db.SaveChangesAsync();
        int? doctorId = hasDoctor ? doctor.Id : null;

        var result = await Service.LinkAsync(account.Id, new UserLinkDto { DoctorId = doctorId, PatientId = patient.Id });

        Assert.Equal((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal((doctorId, (int?)patient.Id), (result.Value!.DoctorId, result.Value.PatientId));
        Assert.Equal(new[] { AuditActions.UserLinked }, _audit.Actions.ToArray());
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
        // Both accounts are doctors' and carry the profiles' email, so only the already-linked rule can refuse (Q-065,
        // Q-147).
        var doctor = _db.AddDoctor(email: "shared.owner@hospital.test");
        var patient = _db.AddPatient(serviceId, email: "shared.owner@hospital.test");
        var owner = _db.AddUser("sub-owner", "owner", email: "shared.owner@hospital.test");
        var other = _db.AddUser("sub-other", "other", email: "shared.owner@hospital.test");
        owner.Role = other.Role = Roles.Doctor;
        await _db.SaveChangesAsync();
        var first = await Service.LinkAsync(owner.Id,
            kind == "doctor" ? new UserLinkDto { DoctorId = doctor.Id } : new UserLinkDto { PatientId = patient.Id });
        Assert.Equal(ResultStatus.Ok, first.Status); // rule 18

        var result = await Service.LinkAsync(other.Id,
            kind == "doctor" ? new UserLinkDto { DoctorId = doctor.Id } : new UserLinkDto { PatientId = patient.Id });

        var expectedDetail = kind == "doctor"
            ? $"Doctor with ID {doctor.Id} is already linked to another user"
            : $"Patient with ID {patient.Id} is already linked to another user";
        Assert.Equal((ResultStatus.Conflict, expectedDetail), (result.Status, result.Error));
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
        var doctor = _db.AddDoctor(email: "both.link@hospital.test");
        var user = _db.AddUser("sub-both", "both.user", email: "both.link@hospital.test");
        user.Role = Roles.Doctor;
        await _db.SaveChangesAsync();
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
        var doctor = _db.AddDoctor("Own", email: "ana.link@hospital.test");
        var user = _db.AddUser("sub-ana", "ana.link", email: "ana.link@hospital.test");
        user.Role = Roles.Doctor;
        await _db.SaveChangesAsync();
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

    /// <summary>The accepted limit of R-039 is 5 minutes: another instance refuses a deactivated user from then on.</summary>
    [Fact]
    [Trait("Risk", "R-039")]
    [Trait("Scenario", "F-12.1")]
    public async Task KnownSession_IsTrustedUntilJustBefore5Minutes_ThenReadAgain()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions { Clock = new CacheClock(_clock) });
        var service = ServiceOf(_db, _caller, cache);
        Assert.True(await service.SyncCurrentUserAsync(), "the first request of an active user must be let in"); // rule 18
        (await _db.Users.SingleAsync()).IsActive = false; // as another instance deactivates
        await _db.SaveChangesAsync();

        _clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromMicroseconds(1));
        var justBefore = await service.SyncCurrentUserAsync();
        _clock.Advance(TimeSpan.FromMicroseconds(1));
        var at5Minutes = await service.SyncCurrentUserAsync();

        Assert.Equal((true, false), (justBefore, at5Minutes));
    }

    /// <summary>The test's clock in the form the memory cache takes.</summary>
    private sealed class CacheClock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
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
        var first = _db.AddDoctor("First", email: "first.doctor@hospital.test");
        var second = _db.AddDoctor("Second", email: "second.doctor@hospital.test");
        var user = _db.AddUser("sub-d", "doctor.user", email: "first.doctor@hospital.test");
        user.Role = Roles.Doctor;
        await _db.SaveChangesAsync();
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = first.Id })).Status); // rule 18
        user.Email = "second.doctor@hospital.test"; // a later sign-in after the Keycloak administrator changed the email
        await _db.SaveChangesAsync();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = second.Id });

        Assert.Equal(second.Id, result.Value!.DoctorId);
        Assert.Null((await _db.Doctors.SingleAsync(d => d.Id == first.Id)).UserId);
    }

    // ---------- Nurse profiles (Q-139 1, R-112) ----------

    private const string NurseEmail = "nurse.user@hospital.test";

    /// <summary>An account whose last sign-in had the Nurse role, as the manual nurse link requires (Q-146).</summary>
    private User AddNurseAccount(string subject, string userName, string? email = NurseEmail)
    {
        var user = _db.AddUser(subject, userName, email: email);
        user.Role = Roles.Nurse;
        _db.SaveChanges();
        return user;
    }

    /// <summary>A nurse profile with <paramref name="email"/>; the accounts below carry the same one unless a test says not.</summary>
    private Nurse AddNurse(string lastName, int? userId = null, string? email = NurseEmail)
    {
        var nurse = new Nurse { FirstName = "Test", LastName = lastName, UserId = userId, Email = email };
        _db.Nurses.Add(nurse);
        _db.SaveChanges();
        return nurse;
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.2")]
    public async Task Link_Nurse_ReplacesThePreviousNurseLink_AndIsAudited()
    {
        var first = AddNurse("First");
        var second = AddNurse("Second");
        var user = AddNurseAccount("sub-n", "nurse.user", NurseEmail);
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { NurseId = first.Id })).Status); // rule 18
        _audit.Entries.Clear();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { NurseId = second.Id });

        Assert.Equal<(ResultStatus, int?)>((ResultStatus.Ok, second.Id), (result.Status, result.Value!.NurseId));
        Assert.Equal(new[] { (first.Id, (int?)null), (second.Id, (int?)user.Id) },
            _db.Nurses.AsNoTracking().OrderBy(n => n.Id).Select(n => new { n.Id, n.UserId }).AsEnumerable()
                .Select(n => (n.Id, n.UserId)).ToArray());
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("User.Linked", $"{{\"DoctorId\":null,\"PatientId\":null,\"NurseId\":{second.Id}}}"), (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData("unknown nurse", ResultStatus.Invalid, "Nurse with ID 999 not found")]
    [InlineData("nurse linked to another account", ResultStatus.Conflict, "is already linked to another user")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.2")]
    public async Task Link_Nurse_UnknownOrLinkedElsewhere_IsRefused_AndChangesNothing(string target, ResultStatus status, string error)
    {
        var owner = _db.AddUser("sub-owner", "owner.user", email: NurseEmail);
        var taken = AddNurse("Taken", owner.Id);
        var user = AddNurseAccount("sub-n", "nurse.user", NurseEmail);
        var nurseId = target == "unknown nurse" ? 999 : taken.Id;

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { NurseId = nurseId });

        Assert.Equal(status, result.Status);
        Assert.EndsWith(error, result.Error);
        Assert.Equal<int?>(owner.Id, (await _db.Nurses.AsNoTracking().SingleAsync()).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("another person", "someone.else@hospital.test", NurseEmail)]
    [InlineData("one character short", "nurse.user@hospital.tes", NurseEmail)]
    [InlineData("account without email", null, NurseEmail)]
    [InlineData("account email blank", "   ", NurseEmail)]
    [InlineData("older profile without email", NurseEmail, null)]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-17.23")]
    public async Task Link_Nurse_EmailDiffersOrMissing_IsConflictWithTheFixedText_AndLinksNothing(string what, string? accountEmail,
        string? profileEmail)
    {
        _ = what;
        var nurse = AddNurse("Mismatch", email: profileEmail);
        var user = AddNurseAccount("sub-n", "nurse.user", accountEmail);

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { NurseId = nurse.Id });

        // Positive control (rule 4): Link_Nurse_EmailsDifferOnlyInLetterCaseOrOuterSpaces_Links.
        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, "The account's email does not match the nurse's email."),
            (result.Status, result.Error));
        Assert.Null((await _db.Nurses.AsNoTracking().SingleAsync()).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("  Nurse.User@Hospital.Test ")]
    [InlineData("NURSE.USER@HOSPITAL.TEST")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.23")]
    public async Task Link_Nurse_EmailsDifferOnlyInLetterCaseOrOuterSpaces_Links(string accountEmail)
    {
        var nurse = AddNurse("Match");
        var user = AddNurseAccount("sub-n", "nurse.user", accountEmail);

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { NurseId = nurse.Id });

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal<int?>(user.Id, (await _db.Nurses.AsNoTracking().SingleAsync()).UserId);
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Patient)]
    [InlineData(null)]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.23")]
    public async Task Link_Nurse_AccountWithoutTheNurseRole_IsConflictWithTheFixedText_AndLinksNothing(string? role)
    {
        var nurse = AddNurse("Role");
        var user = AddNurseAccount("sub-n", "nurse.user"); // same email: only the role differs
        user.Role = role;
        _db.SaveChanges();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { NurseId = nurse.Id });

        // Positive control (rule 4): Link_Nurse_EmailsDifferOnlyInLetterCaseOrOuterSpaces_Links, with the Nurse role.
        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, "Only an account with the Nurse role can be linked to a nurse."),
            (result.Status, result.Error));
        Assert.Null((await _db.Nurses.AsNoTracking().SingleAsync()).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("nurse", false, true, false)]
    [InlineData("patient", true, false, false)]
    [InlineData("doctor", false, false, true)]
    [Trait("Risk", "R-126")]
    [Trait("Risk", "R-131")]
    [Trait("Risk", "R-091")]
    [Trait("Scenario", "F-17.22")]
    [Trait("Scenario", "F-18.5")]
    public async Task Link_ClearingOneKindOfLink_BlocksOnlyThatKindAtSignIn(string kind, bool patientBlocked, bool nurseBlocked,
        bool doctorBlocked)
    {
        var user = AddNurseAccount("sub-n", "nurse.user", NurseEmail);
        if (kind == "doctor")
        {
            user.Role = Roles.Doctor; // only a doctor's account takes a doctor profile (Q-147)
            await _db.SaveChangesAsync();
        }
        var link = kind switch
        {
            "nurse" => new UserLinkDto { NurseId = AddNurse("Blocked").Id },
            "patient" => new UserLinkDto { PatientId = _db.AddPatient(_db.AddService().Id, email: NurseEmail).Id },
            _ => new UserLinkDto { DoctorId = _db.AddDoctor("Blocked", email: NurseEmail).Id }
        };
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, link)).Status); // rule 18

        var cleared = await Service.LinkAsync(user.Id, new UserLinkDto());

        Assert.Equal(ResultStatus.Ok, cleared.Status);
        var stored = await _db.Users.AsNoTracking().SingleAsync();
        Assert.Equal((patientBlocked, nurseBlocked, doctorBlocked),
            (stored.PatientAutoLinkBlocked, stored.NurseAutoLinkBlocked, stored.DoctorAutoLinkBlocked));
    }

    // ---------- Nurse link at sign-in (Q-146, R-112, R-126, R-128) ----------

    /// <summary>A Nurse-only caller with a verified email, signing in for the first time.</summary>
    private void SignInAsVerifiedNurse(string? email = NurseEmail)
    {
        _caller.As(Roles.Nurse);
        _caller.Subject = "sub-auto-nurse";
        _caller.UserName = "auto.nurse";
        _caller.Email = email;
        _caller.EmailVerified = true;
    }

    private int? StoredUserIdOfNurse(int nurseId) => _db.Nurses.AsNoTracking().Single(n => n.Id == nurseId).UserId;

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-128")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-17.21")]
    public async Task Sync_NewSessionVerifiedNurseEmailMatches_LinksTheProfileAndAuditsItsIdOnly()
    {
        var nurse = AddNurse("Auto");
        // Another person's unlinked patient record: only this account's own links may stop the nurse link.
        _db.AddPatient(_db.AddService().Id, email: "someone.else@hospital.test");
        SignInAsVerifiedNurse("  Nurse.User@Hospital.TEST "); // other case and outer spaces still match (Q-146 1)

        Assert.True(await Service.SyncCurrentUserAsync(), "an active nurse must be let in");

        Assert.Equal(new[] { "User.Provisioned", "User.Login", "User.AutoLinked" }, _audit.Actions.ToArray());
        var user = await _db.Users.AsNoTracking().SingleAsync();
        Assert.Equal(user.Id, StoredUserIdOfNurse(nurse.Id));
        var linked = _audit.Entries.Single(e => e.Action == "User.AutoLinked");
        Assert.Equal(("User", user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{{\"NurseId\":{nurse.Id}}}"),
            (linked.EntityType, linked.EntityId, linked.Details));
    }

    /// <summary>Each row changes one input of the linking test above, which is its positive control (rule 4).</summary>
    private static readonly Dictionary<string, Action<FakeCaller, ApplicationDbContext, Nurse>> NurseNotEligible = new()
    {
        ["email not verified"] = (caller, _, _) => caller.EmailVerified = false,
        ["no email"] = (caller, _, _) => caller.Email = null,
        ["blank email"] = (caller, _, _) => caller.Email = "   ",
        ["email one character short"] = (caller, _, _) => caller.Email = "nurse.user@hospital.tes",
        ["Nurse and Doctor"] = (caller, _, _) => caller.RoleSet.Add(Roles.Doctor),
        ["Nurse and Admin"] = (caller, _, _) => caller.RoleSet.Add(Roles.Admin),
        ["no hospital role"] = (caller, _, _) => caller.RoleSet.Clear(),
        ["Patient only"] = (caller, _, _) => caller.As(Roles.Patient),
        ["Doctor only"] = (caller, _, _) => caller.As(Roles.Doctor),
        ["older profile without email"] = (_, db, nurse) =>
        {
            nurse.Email = null;
            db.SaveChanges();
        },
        ["account linked to a doctor"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: NurseEmail);
            db.AddDoctor("Linked").UserId = user.Id;
            db.SaveChanges();
        },
        ["account linked to another nurse"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: NurseEmail);
            db.Nurses.Add(new Nurse { FirstName = "Test", LastName = "Linked", UserId = user.Id });
            db.SaveChanges();
        },
        ["account linked to a patient"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: NurseEmail);
            db.AddPatient(db.AddService().Id).UserId = user.Id;
            db.SaveChanges();
        },
        ["link removed by an admin"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: NurseEmail);
            user.NurseAutoLinkBlocked = true;
            db.SaveChanges();
        },
    };

    public static TheoryData<string> NurseNotEligibleCases => new(NurseNotEligible.Keys);

    [Theory]
    [MemberData(nameof(NurseNotEligibleCases))]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-126")]
    [Trait("Scenario", "F-17.21")]
    public async Task Sync_NurseNotEligible_DoesNotLink(string notEligibleCase)
    {
        var nurse = AddNurse("Auto");
        SignInAsVerifiedNurse();
        NurseNotEligible[notEligibleCase](_caller, _db, nurse);

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed"); // rule 18

        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Null(StoredUserIdOfNurse(nurse.Id));
        Assert.Contains("User.Login", _audit.Actions); // the sign-in took the path that tries to link
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.21")]
    public async Task Sync_NurseProfileLinkedToAnotherUser_KeepsThatLink()
    {
        var owner = _db.AddUser("sub-owner", "owner.user", email: NurseEmail);
        var nurse = AddNurse("Taken", owner.Id);
        SignInAsVerifiedNurse();

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed");

        // Positive control (rule 4): Sync_NewSessionVerifiedNurseEmailMatches_LinksTheProfileAndAuditsItsIdOnly.
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Equal(owner.Id, StoredUserIdOfNurse(nurse.Id));
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.21")]
    public async Task Sync_NurseSameSessionThenNewSession_LinksOnlyAtTheNewSession()
    {
        SignInAsVerifiedNurse();
        Assert.True(await Service.SyncCurrentUserAsync(), "first sign-in"); // no profile yet: nothing to link
        var nurse = AddNurse("Later"); // created by the admin during the session (Q-146 5)
        _audit.Entries.Clear();

        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "same session");
        Assert.Null(StoredUserIdOfNurse(nurse.Id));
        Assert.Empty(_audit.Entries);

        _caller.SessionId = "session-2";
        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "new session");

        Assert.Equal(new[] { "User.Login", "User.AutoLinked" }, _audit.Actions.ToArray());
        Assert.Equal((await _db.Users.AsNoTracking().SingleAsync()).Id, StoredUserIdOfNurse(nurse.Id));
    }

    [Fact]
    [Trait("Risk", "R-126")]
    [Trait("Risk", "R-083")]
    [Trait("Scenario", "F-17.22")]
    public async Task Link_RemovingNurseLink_BlocksNurseAutoLink_UntilAdminLinksANurseAgain()
    {
        var nurse = AddNurse("Removed");
        SignInAsVerifiedNurse();
        Assert.True(await Service.SyncCurrentUserAsync(), "first sign-in links"); // rule 18
        var userId = (await _db.Users.AsNoTracking().SingleAsync()).Id;
        Assert.Equal(userId, StoredUserIdOfNurse(nurse.Id));

        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(userId, new UserLinkDto())).Status);
        _caller.SessionId = "session-2";
        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "second sign-in");

        Assert.Null(StoredUserIdOfNurse(nurse.Id));
        Assert.True((await _db.Users.AsNoTracking().SingleAsync()).NurseAutoLinkBlocked, "a removed nurse link must block the sign-in link");

        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(userId, new UserLinkDto { NurseId = nurse.Id })).Status);
        Assert.False((await _db.Users.AsNoTracking().SingleAsync()).NurseAutoLinkBlocked, "an admin's new nurse link lifts the block");
        Assert.Equal(userId, StoredUserIdOfNurse(nurse.Id));
    }

    // ---------- Doctor profiles and their link (Q-147, R-130, R-131, R-134) ----------

    private const string DoctorEmail = "doctor.user@hospital.test";

    /// <summary>An account whose last sign-in had the Doctor role, as a new doctor link requires (Q-147 4).</summary>
    private User AddDoctorAccount(string subject, string userName, string? email = DoctorEmail)
    {
        var user = _db.AddUser(subject, userName, email: email);
        user.Role = Roles.Doctor;
        _db.SaveChanges();
        return user;
    }

    [Theory]
    [InlineData("another person", "someone.else@hospital.test", DoctorEmail)]
    [InlineData("one character short", "doctor.user@hospital.tes", DoctorEmail)]
    [InlineData("account without email", null, DoctorEmail)]
    [InlineData("account email blank", "   ", DoctorEmail)]
    [InlineData("older profile without email", DoctorEmail, null)]
    [Trait("Risk", "R-130")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.4")]
    public async Task Link_Doctor_EmailDiffersOrMissing_IsConflictWithTheFixedText_AndLinksNothing(string what, string? accountEmail,
        string? profileEmail)
    {
        _ = what;
        var doctor = _db.AddDoctor("Mismatch", email: profileEmail);
        var user = AddDoctorAccount("sub-d", "doctor.user", accountEmail);

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id });

        // Positive control (rule 4): Link_Doctor_EmailsDifferOnlyInLetterCaseOrOuterSpaces_LinksAndAudits.
        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Conflict, "The account's email does not match the doctor's email."),
            (result.Status, result.Error));
        Assert.Null((await _db.Doctors.AsNoTracking().SingleAsync()).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("  Doctor.User@Hospital.Test ")]
    [InlineData("DOCTOR.USER@HOSPITAL.TEST")]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.4")]
    public async Task Link_Doctor_EmailsDifferOnlyInLetterCaseOrOuterSpaces_LinksAndAudits(string accountEmail)
    {
        var doctor = _db.AddDoctor("Match", email: DoctorEmail);
        var user = AddDoctorAccount("sub-d", "doctor.user", accountEmail);

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id });

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (result.Status, result.Error));
        Assert.Equal<int?>(user.Id, (await _db.Doctors.AsNoTracking().SingleAsync()).UserId);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("User.Linked", $"{{\"DoctorId\":{doctor.Id},\"PatientId\":null,\"NurseId\":null}}"), (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData(Roles.Nurse)]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Patient)]
    [InlineData(null)]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.4")]
    public async Task Link_Doctor_AccountWithoutTheDoctorRole_IsConflictWithTheFixedText_AndLinksNothing(string? role)
    {
        var doctor = _db.AddDoctor("Role", email: DoctorEmail);
        var user = AddDoctorAccount("sub-d", "doctor.user"); // same email: only the role differs
        user.Role = role;
        _db.SaveChanges();

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id });

        // Positive control (rule 4): Link_Doctor_EmailsDifferOnlyInLetterCaseOrOuterSpaces_LinksAndAudits, with the role.
        Assert.Equal<(ResultStatus, string?)>(
            (ResultStatus.Conflict, "Only an account with the Doctor role can be linked to a doctor."), (result.Status, result.Error));
        Assert.Null((await _db.Doctors.AsNoTracking().SingleAsync()).UserId);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-130")]
    [Trait("Risk", "R-083")]
    [Trait("Scenario", "F-18.4")]
    public async Task Link_DoctorLinkMadeBeforeTheRules_SentAgainWithAPatient_IsKept()
    {
        // A patient account linked to a doctor profile before Q-147 (decision 4 keeps it); the admin now links its own
        // patient record and sends the doctor id again, so the doctor link is not removed (API_ENDPOINTS: null clears).
        var doctor = _db.AddDoctor("Older");
        var user = _db.AddUser("sub-p", "patient.user", email: "older.link@hospital.test");
        user.Role = Roles.Patient;
        doctor.UserId = user.Id;
        await _db.SaveChangesAsync();
        var patient = _db.AddPatient(_db.AddService().Id, email: "older.link@hospital.test");

        var result = await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id, PatientId = patient.Id });

        Assert.Equal<(ResultStatus, string?, int?, int?)>((ResultStatus.Ok, null, doctor.Id, patient.Id),
            (result.Status, result.Error, result.Value?.DoctorId, result.Value?.PatientId));
        Assert.False((await _db.Users.AsNoTracking().SingleAsync()).DoctorAutoLinkBlocked, "a kept doctor link removes nothing");
    }

    /// <summary>A Doctor-only caller with a verified email, signing in for the first time.</summary>
    private void SignInAsVerifiedDoctor(string? email = DoctorEmail)
    {
        _caller.As(Roles.Doctor);
        _caller.Subject = "sub-auto-doctor";
        _caller.UserName = "auto.doctor";
        _caller.Email = email;
        _caller.EmailVerified = true;
    }

    private int? StoredUserIdOfDoctor(int doctorId) => _db.Doctors.AsNoTracking().Single(d => d.Id == doctorId).UserId;

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-18.6")]
    public async Task Sync_NewSessionVerifiedDoctorEmailMatches_LinksTheProfileAndAuditsItsIdOnly()
    {
        var doctor = _db.AddDoctor("Auto", email: DoctorEmail);
        // Another person's unlinked patient record: only this account's own links may stop the doctor link.
        _db.AddPatient(_db.AddService().Id, email: "someone.else@hospital.test");
        SignInAsVerifiedDoctor("  Doctor.User@Hospital.TEST "); // other case and outer spaces still match

        Assert.True(await Service.SyncCurrentUserAsync(), "an active doctor must be let in");

        Assert.Equal(new[] { "User.Provisioned", "User.Login", "User.AutoLinked" }, _audit.Actions.ToArray());
        var user = await _db.Users.AsNoTracking().SingleAsync();
        Assert.Equal(user.Id, StoredUserIdOfDoctor(doctor.Id));
        var linked = _audit.Entries.Single(e => e.Action == "User.AutoLinked");
        Assert.Equal(("User", user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{{\"DoctorId\":{doctor.Id}}}"),
            (linked.EntityType, linked.EntityId, linked.Details));
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.6")]
    public async Task Sync_DoctorAccountWithAPatientLink_StillLinksTheDoctorProfile()
    {
        // A doctor may be a patient of the hospital too (Q-147): the patient link does not stop the doctor link.
        var doctor = _db.AddDoctor("Auto", email: DoctorEmail);
        var patient = _db.AddPatient(_db.AddService().Id, email: DoctorEmail);
        var user = _db.AddUser("sub-auto-doctor", "auto.doctor", email: DoctorEmail);
        patient.UserId = user.Id;
        await _db.SaveChangesAsync();
        SignInAsVerifiedDoctor();

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed");

        Assert.Equal<(int?, int?)>((user.Id, user.Id), (StoredUserIdOfDoctor(doctor.Id), _db.Patients.AsNoTracking().Single().UserId));
        Assert.Contains("User.AutoLinked", _audit.Actions);
    }

    /// <summary>Each row changes one input of the linking test above, which is its positive control (rule 4).</summary>
    private static readonly Dictionary<string, Action<FakeCaller, ApplicationDbContext, Doctor>> DoctorNotEligible = new()
    {
        ["email not verified"] = (caller, _, _) => caller.EmailVerified = false,
        ["no email"] = (caller, _, _) => caller.Email = null,
        ["blank email"] = (caller, _, _) => caller.Email = "   ",
        ["email one character short"] = (caller, _, _) => caller.Email = "doctor.user@hospital.tes",
        ["Doctor and Nurse"] = (caller, _, _) => caller.RoleSet.Add(Roles.Nurse),
        ["Doctor and Admin"] = (caller, _, _) => caller.RoleSet.Add(Roles.Admin),
        ["Doctor and Patient"] = (caller, _, _) => caller.RoleSet.Add(Roles.Patient),
        ["no hospital role"] = (caller, _, _) => caller.RoleSet.Clear(),
        ["Nurse only"] = (caller, _, _) => caller.As(Roles.Nurse),
        ["Patient only"] = (caller, _, _) => caller.As(Roles.Patient),
        ["older profile without email"] = (_, db, doctor) =>
        {
            doctor.Email = null;
            db.SaveChanges();
        },
        ["account linked to a nurse"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: DoctorEmail);
            db.Nurses.Add(new Nurse { FirstName = "Test", LastName = "Linked", UserId = user.Id });
            db.SaveChanges();
        },
        ["account linked to another doctor"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: DoctorEmail);
            db.AddDoctor("Linked").UserId = user.Id;
            db.SaveChanges();
        },
        ["link removed by an admin"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: DoctorEmail);
            user.DoctorAutoLinkBlocked = true;
            db.SaveChanges();
        },
    };

    public static TheoryData<string> DoctorNotEligibleCases => new(DoctorNotEligible.Keys);

    [Theory]
    [MemberData(nameof(DoctorNotEligibleCases))]
    [Trait("Risk", "R-134")]
    [Trait("Risk", "R-131")]
    [Trait("Scenario", "F-18.6")]
    public async Task Sync_DoctorNotEligible_DoesNotLink(string notEligibleCase)
    {
        var doctor = _db.AddDoctor("Auto", email: DoctorEmail);
        SignInAsVerifiedDoctor();
        DoctorNotEligible[notEligibleCase](_caller, _db, doctor);

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed"); // rule 18

        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Null(StoredUserIdOfDoctor(doctor.Id));
        Assert.Contains("User.Login", _audit.Actions); // the sign-in took the path that tries to link
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.6")]
    public async Task Sync_DoctorProfileLinkedToAnotherUser_KeepsThatLink()
    {
        var owner = _db.AddUser("sub-owner", "owner.user", email: DoctorEmail);
        var doctor = _db.AddDoctor("Taken", email: DoctorEmail);
        doctor.UserId = owner.Id;
        await _db.SaveChangesAsync();
        SignInAsVerifiedDoctor();

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed");

        // Positive control (rule 4): Sync_NewSessionVerifiedDoctorEmailMatches_LinksTheProfileAndAuditsItsIdOnly.
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Equal(owner.Id, StoredUserIdOfDoctor(doctor.Id));
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.6")]
    public async Task Sync_DoctorSameSessionThenNewSession_LinksOnlyAtTheNewSession()
    {
        SignInAsVerifiedDoctor();
        Assert.True(await Service.SyncCurrentUserAsync(), "first sign-in"); // no profile yet: nothing to link
        var doctor = _db.AddDoctor("Later", email: DoctorEmail); // created by the admin during the session
        _audit.Entries.Clear();

        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "same session");
        Assert.Null(StoredUserIdOfDoctor(doctor.Id));
        Assert.Empty(_audit.Entries);

        _caller.SessionId = "session-2";
        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "new session");

        Assert.Equal(new[] { "User.Login", "User.AutoLinked" }, _audit.Actions.ToArray());
        Assert.Equal((await _db.Users.AsNoTracking().SingleAsync()).Id, StoredUserIdOfDoctor(doctor.Id));
    }

    [Fact]
    [Trait("Risk", "R-131")]
    [Trait("Risk", "R-083")]
    [Trait("Scenario", "F-18.5")]
    public async Task Link_RemovingDoctorLink_BlocksDoctorAutoLink_UntilAdminLinksADoctorAgain()
    {
        var doctor = _db.AddDoctor("Removed", email: DoctorEmail);
        SignInAsVerifiedDoctor();
        Assert.True(await Service.SyncCurrentUserAsync(), "first sign-in links"); // rule 18
        var userId = (await _db.Users.AsNoTracking().SingleAsync()).Id;
        Assert.Equal(userId, StoredUserIdOfDoctor(doctor.Id));

        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(userId, new UserLinkDto())).Status);
        _caller.SessionId = "session-2";
        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "second sign-in");

        Assert.Null(StoredUserIdOfDoctor(doctor.Id));
        Assert.True((await _db.Users.AsNoTracking().SingleAsync()).DoctorAutoLinkBlocked, "a removed doctor link must block the sign-in link");

        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(userId, new UserLinkDto { DoctorId = doctor.Id })).Status);
        Assert.False((await _db.Users.AsNoTracking().SingleAsync()).DoctorAutoLinkBlocked, "an admin's new doctor link lifts the block");
        Assert.Equal(userId, StoredUserIdOfDoctor(doctor.Id));
    }

    [Fact]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-010")]
    public async Task CurrentIds_BelongToTheCaller_NotToAnyLinkedUser()
    {
        var serviceId = _db.AddService().Id;
        var someoneElse = _db.AddUser("sub-else", "else.user", email: "theirs.link@hospital.test");
        var me = _db.AddUser(_caller.Subject!, _caller.UserName!, email: "mine.link@hospital.test");
        someoneElse.Role = me.Role = Roles.Doctor;
        await _db.SaveChangesAsync();
        var theirDoctor = _db.AddDoctor("Theirs", email: "theirs.link@hospital.test");
        var theirPatient = _db.AddPatient(serviceId, "Theirs", email: "theirs.link@hospital.test");
        var myDoctor = _db.AddDoctor("Mine", email: "mine.link@hospital.test");
        var myPatient = _db.AddPatient(serviceId, "Mine", email: "mine.link@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(someoneElse.Id,
            new UserLinkDto { DoctorId = theirDoctor.Id, PatientId = theirPatient.Id })).Status); // rule 18
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(me.Id,
            new UserLinkDto { DoctorId = myDoctor.Id, PatientId = myPatient.Id })).Status);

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

    [Theory]
    [InlineData(Roles.Doctor, true, false, "own")]
    [InlineData(Roles.Doctor, false, false, "")]
    [InlineData(Roles.Nurse, true, false, "own")]
    [InlineData(Roles.Nurse, true, true, "own,assigned")]
    [InlineData(Roles.Nurse, false, true, "assigned")]
    [InlineData(Roles.Nurse, false, false, "")]
    [InlineData(Roles.Admin, true, true, "")] // the profiles are there, but the role is not
    [InlineData(Roles.Patient, true, true, "")]
    [Trait("Risk", "R-157")]
    [Trait("Scenario", "F-22.19")]
    public async Task CurrentProfile_DepartmentIds_AreWhereTheCallerWorksNow(string role, bool hasDepartment, bool assigned, string expected)
    {
        var own = new Department { Name = "Own" };
        var other = new Department { Name = "Assigned" };
        _db.Departments.AddRange(own, other);
        var user = _db.AddUser(_caller.Subject!, "a.user");
        var doctor = _db.AddDoctor();
        var nurse = new Nurse { FirstName = "Test", LastName = "Nurse", UserId = user.Id };
        _db.Nurses.Add(nurse);
        doctor.UserId = user.Id;
        doctor.Department = nurse.Department = hasDepartment ? own : null;
        var now = _clock.GetUtcNow().UtcDateTime;
        if (assigned) _db.NurseAssignments.Add(new NurseAssignment { Nurse = nurse, Department = other, StartsAt = now, EndsAt = now.AddHours(1) });
        _db.SaveChanges();
        _caller.As(role);

        var me = await Service.GetCurrentAsync();

        Assert.Equal(("a.user", expected),
            (me!.UserName, string.Join(",", me.DepartmentIds.Select(id => id == own.Id ? "own" : id == other.Id ? "assigned" : "unknown"))));
    }

    [Fact]
    [Trait("Risk", "R-021")]
    public async Task CurrentDoctorAndPatientIds_FollowTheLink()
    {
        var serviceId = _db.AddService().Id;
        var doctor = _db.AddDoctor(email: "caller.link@hospital.test");
        var patient = _db.AddPatient(serviceId, email: "caller.link@hospital.test");
        var user = _db.AddUser(_caller.Subject!, _caller.UserName!, email: "caller.link@hospital.test");
        user.Role = Roles.Doctor;
        await _db.SaveChangesAsync();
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

    // ---------- Link at sign-in by email (F-01.9, F-01.10; Q-105) ----------

    private const string AutoEmail = "auto.link@hospital.test";

    /// <summary>A Patient-only caller with a verified email, signing in for the first time.</summary>
    private void SignInAsVerifiedPatient(string? email = AutoEmail)
    {
        _caller.As(Roles.Patient);
        _caller.Subject = "sub-auto";
        _caller.UserName = "auto.user";
        _caller.Email = email;
        _caller.EmailVerified = true;
    }

    private int? StoredUserIdOf(int patientId) => _db.Patients.AsNoTracking().Single(p => p.Id == patientId).UserId;

    private bool StoredBlockFlagOf(int userId) => _db.Users.AsNoTracking().Single(u => u.Id == userId).PatientAutoLinkBlocked;

    [Fact]
    [Trait("Risk", "R-091")]
    [Trait("Risk", "R-094")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_NewSessionVerifiedPatientEmailMatches_LinksAndAuditsAutoLinked()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: AutoEmail);
        SignInAsVerifiedPatient("  Auto.Link@Hospital.TEST "); // other case and outer spaces still match (Q-053)

        Assert.True(await Service.SyncCurrentUserAsync(), "an active patient must be let in");

        Assert.Equal(new[] { "User.Provisioned", "User.Login", "User.AutoLinked" }, _audit.Actions.ToArray());
        var user = await _db.Users.AsNoTracking().SingleAsync();
        Assert.Equal(user.Id, StoredUserIdOf(patient.Id));
        var linked = _audit.Entries.Single(e => e.Action == "User.AutoLinked");
        Assert.Equal(("User", user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{{\"PatientId\":{patient.Id}}}"), (linked.EntityType, linked.EntityId, linked.Details));
    }

    /// <summary>Each row changes one input of the linking test above, which is its positive control (rule 4).</summary>
    private static readonly Dictionary<string, Action<FakeCaller, ApplicationDbContext, Domain.Entities.Patient>> NotEligible = new()
    {
        ["email not verified"] = (caller, _, _) => caller.EmailVerified = false,
        ["no email"] = (caller, _, _) => caller.Email = null,
        ["blank email"] = (caller, _, _) => caller.Email = "   ",
        ["email one character short"] = (caller, _, _) => caller.Email = "auto.link@hospital.tes",
        ["Patient and Doctor"] = (caller, _, _) => caller.RoleSet.Add(Roles.Doctor),
        ["no hospital role"] = (caller, _, _) => caller.RoleSet.Clear(),
        ["Nurse only"] = (caller, _, _) => caller.As(Roles.Nurse),
        ["patient archived"] = (_, db, patient) =>
        {
            patient.ArchivedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
            db.SaveChanges();
        },
        ["link removed by an admin"] = (caller, db, _) =>
        {
            var user = db.AddUser(caller.Subject!, caller.UserName!, email: AutoEmail);
            user.PatientAutoLinkBlocked = true;
            db.SaveChanges();
        },
    };

    public static TheoryData<string> NotEligibleCases => new(NotEligible.Keys);

    [Theory]
    [MemberData(nameof(NotEligibleCases))]
    [Trait("Risk", "R-091")]
    [Trait("Risk", "R-094")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-092")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_NotEligible_DoesNotLink(string notEligibleCase)
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: AutoEmail);
        SignInAsVerifiedPatient();
        NotEligible[notEligibleCase](_caller, _db, patient);

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed"); // rule 18

        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Null(StoredUserIdOf(patient.Id));
        Assert.Contains("User.Login", _audit.Actions); // the sign-in took the path that tries to link
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_PatientLinkedToAnotherUser_KeepsThatLink()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: AutoEmail);
        var owner = _db.AddUser("sub-owner", "owner.user", email: AutoEmail);
        patient.UserId = owner.Id;
        await _db.SaveChangesAsync();
        SignInAsVerifiedPatient();

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed");

        // Positive control (rule 4): Sync_NewSessionVerifiedPatientEmailMatches_LinksAndAuditsAutoLinked.
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Equal(owner.Id, StoredUserIdOf(patient.Id));
    }

    [Fact]
    [Trait("Risk", "R-091")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_SameSessionThenNewSession_LinksOnlyAtNewSession()
    {
        SignInAsVerifiedPatient();
        Assert.True(await Service.SyncCurrentUserAsync(), "first sign-in"); // no patient yet: nothing to link
        var patient = _db.AddPatient(_db.AddService().Id, email: AutoEmail); // registered during the session

        // The same session again, past the sync cache: not a new sign-in, so no link yet.
        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "the same session must be let in again"); // rule 18
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions); // positive control: the new session below links (rule 4)
        Assert.Null(StoredUserIdOf(patient.Id));

        _caller.SessionId = "session-2";
        Assert.True(await ServiceOf(_db, _caller, new MemoryCache(new MemoryCacheOptions())).SyncCurrentUserAsync(),
            "the new session must be let in");
        Assert.Equal(_db.Users.AsNoTracking().Single().Id, StoredUserIdOf(patient.Id));
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_AlreadyLinkedUser_EmailNowMatchesAnother_KeepsLink()
    {
        var serviceId = _db.AddService().Id;
        var own = _db.AddPatient(serviceId, "Own", email: "own.link@hospital.test");
        var other = _db.AddPatient(serviceId, "Other", email: AutoEmail);
        var user = _db.AddUser("sub-auto", "auto.user", email: "own.link@hospital.test");
        own.UserId = user.Id;
        await _db.SaveChangesAsync();
        SignInAsVerifiedPatient(); // the account's email now matches the other patient

        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed");

        // Positive control (rule 4): Sync_NewSessionVerifiedPatientEmailMatches_LinksAndAuditsAutoLinked.
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Equal(user.Id, StoredUserIdOf(own.Id));
        Assert.Null(StoredUserIdOf(other.Id));
    }

    [Fact]
    [Trait("Risk", "R-093")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_PatientEmailChangedBeforeTheLock_DoesNotLink()
    {
        // Two contexts on one in-memory store: this request's context still holds the patient with its old email (what
        // the locked row returns), while the store already has the account's email (what the candidate query reads),
        // as when an admin changes the email between the query and the lock (Q-085).
        var store = "unit-" + Guid.NewGuid();
        DbContextOptions<ApplicationDbContext> Options() => new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(store)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        await using var request = new ApplicationDbContext(Options());
        var patient = request.AddPatient(request.AddService().Id, email: "before.change@hospital.test");
        await using (var admin = new ApplicationDbContext(Options()))
        {
            admin.Patients.Single(p => p.Id == patient.Id).Email = AutoEmail;
            await admin.SaveChangesAsync();
        }
        Assert.Equal("before.change@hospital.test", patient.Email); // the request still sees the old email (rule 18)
        SignInAsVerifiedPatient();

        Assert.True(await ServiceOf(request, _caller, _cache).SyncCurrentUserAsync(), "the sign-in itself must succeed");

        // Positive control (rule 4): Sync_NewSessionVerifiedPatientEmailMatches_LinksAndAuditsAutoLinked.
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
        Assert.Null(patient.UserId);
    }

    [Fact]
    [Trait("Risk", "R-091")]
    [Trait("Scenario", "F-01.10")]
    public async Task Link_RemovingPatientLink_BlocksAutoLink_UntilAdminLinksAgain()
    {
        var patient = _db.AddPatient(_db.AddService().Id, email: AutoEmail);
        var user = _db.AddUser("sub-auto", "auto.user", email: AutoEmail);
        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id })).Status); // rule 18
        Assert.False(StoredBlockFlagOf(user.Id), "a linked account is not blocked");

        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto())).Status);
        Assert.True(StoredBlockFlagOf(user.Id), "removing the patient link must block linking at sign-in");

        SignInAsVerifiedPatient();
        _caller.SessionId = "session-after-unlink";
        Assert.True(await Service.SyncCurrentUserAsync(), "the sign-in itself must succeed");
        Assert.Null(StoredUserIdOf(patient.Id));

        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { PatientId = patient.Id })).Status);
        Assert.False(StoredBlockFlagOf(user.Id), "an admin's new patient link must lift the block");
    }

    [Fact]
    [Trait("Risk", "R-091")]
    public async Task Link_NoPreviousPatientLink_NoPatientId_LeavesFlagFalse()
    {
        var doctor = _db.AddDoctor(email: AutoEmail);
        var user = _db.AddUser("sub-auto", "auto.user", email: AutoEmail);
        user.Role = Roles.Doctor;
        await _db.SaveChangesAsync();

        Assert.Equal(ResultStatus.Ok, (await Service.LinkAsync(user.Id, new UserLinkDto { DoctorId = doctor.Id })).Status);

        Assert.False(StoredBlockFlagOf(user.Id), "without an earlier patient link nothing was removed, so nothing is blocked");
        Assert.Equal(user.Id, _db.Doctors.AsNoTracking().Single().UserId); // the act took the link path (rule 18)
    }

    [Theory]
    [InlineData("update")]
    [InlineData("database")]
    [Trait("Risk", "R-093")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_AutoLinkSaveFails_StaysUnlinkedWithoutAudit(string failure)
    {
        var failOnce = new FailPatientSaveOnce(failure);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("unit-" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(failOnce)
            .Options;
        await using var db = new ApplicationDbContext(options);
        var patient = db.AddPatient(db.AddService().Id, email: AutoEmail);
        SignInAsVerifiedPatient();

        Assert.True(await ServiceOf(db, _caller, _cache).SyncCurrentUserAsync(), "a failed link must not refuse the sign-in");
        Assert.True(failOnce.Failed, "the link save must have been attempted and failed"); // rule 18
        await db.SaveChangesAsync(); // a later save of the same request must not store the failed link

        Assert.Null(db.Patients.AsNoTracking().Single(p => p.Id == patient.Id).UserId);
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
    }

    [Fact]
    [Trait("Risk", "R-093")]
    [Trait("Risk", "R-094")]
    [Trait("Scenario", "F-01.9")]
    public async Task Sync_ConcurrentFirstSignIn_RequestThatLosesTheProfileInsertAlsoLinks()
    {
        // Another request of the same sign-in creates the profile first; this request's insert then fails on the
        // unique subject, as on PostgreSQL (the in-memory database has no unique index, so the double stages it).
        var store = "unit-" + Guid.NewGuid();
        DbContextOptions<ApplicationDbContext> Options(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(store)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .AddInterceptors(interceptors)
                .Options;
        var otherRequest = new ProfileCreatedByAnotherRequestFirst(() => new ApplicationDbContext(Options()));
        await using var request = new ApplicationDbContext(Options(otherRequest));
        var patient = request.AddPatient(request.AddService().Id, email: AutoEmail);
        SignInAsVerifiedPatient();

        Assert.True(await ServiceOf(request, _caller, _cache).SyncCurrentUserAsync(), "the losing request must be let in");
        Assert.True(otherRequest.Created, "the other request must have created the profile first"); // rule 18

        Assert.Equal(new[] { "User.AutoLinked" }, _audit.Actions.ToArray()); // the other request audited sign-in and login
        Assert.Equal(otherRequest.ProfileId, request.Patients.AsNoTracking().Single(p => p.Id == patient.Id).UserId);
        Assert.Equal(1, await request.Users.CountAsync()); // the refused profile is not saved again with the login
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-128")]
    [Trait("Scenario", "F-17.21")]
    public async Task Sync_ConcurrentFirstSignIn_NurseRequestThatLosesTheProfileInsertAlsoLinks()
    {
        // As the patient test above: another request of the same sign-in creates the profile first.
        var store = "unit-" + Guid.NewGuid();
        DbContextOptions<ApplicationDbContext> Options(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(store)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .AddInterceptors(interceptors)
                .Options;
        var otherRequest = new ProfileCreatedByAnotherRequestFirst(() => new ApplicationDbContext(Options()));
        await using var request = new ApplicationDbContext(Options(otherRequest));
        var nurse = new Nurse { FirstName = "Test", LastName = "Concurrent", Email = NurseEmail };
        request.Nurses.Add(nurse);
        request.SaveChanges();
        SignInAsVerifiedNurse();

        Assert.True(await ServiceOf(request, _caller, _cache).SyncCurrentUserAsync(), "the losing request must be let in");
        Assert.True(otherRequest.Created, "the other request must have created the profile first"); // rule 18

        Assert.Equal(new[] { "User.AutoLinked" }, _audit.Actions.ToArray()); // the other request audited sign-in and login
        Assert.Equal(otherRequest.ProfileId, request.Nurses.AsNoTracking().Single(n => n.Id == nurse.Id).UserId);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("database")]
    [Trait("Risk", "R-128")]
    [Trait("Scenario", "F-17.21")]
    public async Task Sync_NurseAutoLinkSaveFails_StaysUnlinkedWithoutAudit(string failure)
    {
        var failOnce = new FailNurseSaveOnce(failure);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("unit-" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(failOnce)
            .Options;
        await using var db = new ApplicationDbContext(options);
        var nurse = new Nurse { FirstName = "Test", LastName = "Failing", Email = NurseEmail };
        db.Nurses.Add(nurse);
        db.SaveChanges();
        SignInAsVerifiedNurse();

        Assert.True(await ServiceOf(db, _caller, _cache).SyncCurrentUserAsync(), "a failed link must not refuse the sign-in");
        Assert.True(failOnce.Failed, "the link save must have been attempted and failed"); // rule 18
        await db.SaveChangesAsync(); // a later save of the same request must not store the failed link

        Assert.Null(db.Nurses.AsNoTracking().Single(n => n.Id == nurse.Id).UserId);
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.6")]
    public async Task Sync_ConcurrentFirstSignIn_DoctorRequestThatLosesTheProfileInsertAlsoLinks()
    {
        // As the nurse test above: another request of the same sign-in creates the profile first.
        var store = "unit-" + Guid.NewGuid();
        DbContextOptions<ApplicationDbContext> Options(params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors) =>
            new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(store)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .AddInterceptors(interceptors)
                .Options;
        var otherRequest = new ProfileCreatedByAnotherRequestFirst(() => new ApplicationDbContext(Options()));
        await using var request = new ApplicationDbContext(Options(otherRequest));
        var doctor = request.AddDoctor("Concurrent", email: DoctorEmail);
        SignInAsVerifiedDoctor();

        Assert.True(await ServiceOf(request, _caller, _cache).SyncCurrentUserAsync(), "the losing request must be let in");
        Assert.True(otherRequest.Created, "the other request must have created the profile first"); // rule 18

        Assert.Equal(new[] { "User.AutoLinked" }, _audit.Actions.ToArray()); // the other request audited sign-in and login
        Assert.Equal(otherRequest.ProfileId, request.Doctors.AsNoTracking().Single(d => d.Id == doctor.Id).UserId);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("database")]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.6")]
    public async Task Sync_DoctorAutoLinkSaveFails_StaysUnlinkedWithoutAudit(string failure)
    {
        var failOnce = new FailDoctorSaveOnce(failure);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("unit-" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(failOnce)
            .Options;
        await using var db = new ApplicationDbContext(options);
        var doctor = db.AddDoctor("Failing", email: DoctorEmail);
        SignInAsVerifiedDoctor();

        Assert.True(await ServiceOf(db, _caller, _cache).SyncCurrentUserAsync(), "a failed link must not refuse the sign-in");
        Assert.True(failOnce.Failed, "the link save must have been attempted and failed"); // rule 18
        await db.SaveChangesAsync(); // a later save of the same request must not store the failed link

        Assert.Null(db.Doctors.AsNoTracking().Single(d => d.Id == doctor.Id).UserId);
        Assert.DoesNotContain("User.AutoLinked", _audit.Actions);
    }

    /// <summary>Fails the first save that links a nurse, as a lost lock or a unique index would.</summary>
    private sealed class FailNurseSaveOnce(string failure) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public bool Failed { get; private set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var linksANurse = eventData.Context!.ChangeTracker.Entries<Nurse>()
                .Any(e => e.State == EntityState.Modified && e.Entity.UserId != null);
            if (Failed || !linksANurse) return ValueTask.FromResult(result);
            Failed = true;
            throw failure == "update"
                ? new DbUpdateException("link failed")
                : new Npgsql.PostgresException("lock not available", "ERROR", "ERROR", "55P03");
        }
    }

    /// <summary>Fails the first save that links a doctor, as a lost lock or a unique index would.</summary>
    private sealed class FailDoctorSaveOnce(string failure) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public bool Failed { get; private set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var linksADoctor = eventData.Context!.ChangeTracker.Entries<Doctor>()
                .Any(e => e.State == EntityState.Modified && e.Entity.UserId != null);
            if (Failed || !linksADoctor) return ValueTask.FromResult(result);
            Failed = true;
            throw failure == "update"
                ? new DbUpdateException("link failed")
                : new Npgsql.PostgresException("lock not available", "ERROR", "ERROR", "55P03");
        }
    }

    /// <summary>Before the first profile insert, saves the same profile from another context and fails the insert.</summary>
    private sealed class ProfileCreatedByAnotherRequestFirst(Func<ApplicationDbContext> otherContext)
        : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public bool Created { get; private set; }
        public int ProfileId { get; private set; }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var insert = eventData.Context!.ChangeTracker.Entries<Domain.Entities.User>().SingleOrDefault(e => e.State == EntityState.Added);
            if (Created || insert == null) return result;
            Created = true;
            await using var other = otherContext();
            var profile = other.AddUser(insert.Entity.KeycloakId, insert.Entity.UserName, email: insert.Entity.Email);
            profile.LastSessionId = insert.Entity.LastSessionId; // the same sign-in: that request recorded its session too
            await other.SaveChangesAsync(cancellationToken);
            ProfileId = profile.Id;
            throw new DbUpdateException("duplicate key value violates unique constraint \"IX_Users_KeycloakId\"");
        }
    }

    /// <summary>Fails the first save that links a patient, as a lost lock or a unique index would.</summary>
    private sealed class FailPatientSaveOnce(string failure) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public bool Failed { get; private set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var linksAPatient = eventData.Context!.ChangeTracker.Entries<Domain.Entities.Patient>()
                .Any(e => e.State == EntityState.Modified && e.Entity.UserId != null);
            if (Failed || !linksAPatient) return ValueTask.FromResult(result);
            Failed = true;
            throw failure == "update"
                ? new DbUpdateException("link failed")
                : new Npgsql.PostgresException("lock not available", "ERROR", "ERROR", "55P03");
        }
    }
}
