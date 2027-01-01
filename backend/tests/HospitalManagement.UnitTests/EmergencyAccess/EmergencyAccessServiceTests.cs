using System.Globalization;
using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Services.CareTeamService;
using Services.Common;
using Services.EmergencyAccessService;

namespace HospitalManagement.UnitTests.EmergencyAccess;

/// <summary>
/// Emergency access (BUSINESS_FLOWS F-21; RISK_REGISTER Q-170 … Q-174, R-151 … R-156): who may open it, the reason, the
/// exact 24 hours, the limit of 3, the early end and the audit. Which endpoints it opens is decided by the access policy
/// and proven by the API tests (EmergencyAccessTests). Expected texts and instants are literals (assertion rule 2).
/// </summary>
[Trait("Category", "Security")]
public sealed class EmergencyAccessServiceTests : IDisposable
{
    private const long Day = 86_400_000_000L; // 24 hours in microseconds (Q-170)
    private const string OtherNeedsText = "With the reason Other, describe it in 10 to 200 characters other than spaces";
    private const string TextOnlyWithOther = "A description is given only with the reason Other";
    private const string LimitReached = "You already have 3 active emergency accesses";
    private const string AlreadyHeld = "You already have emergency access to this patient";
    private const string AlreadyEnded = "This emergency access has already ended";
    private const string AdminEnded =
        "An administrator ended your emergency access to this patient. You can open a new one 24 hours after it was ended.";
    private static readonly DateTime Start = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc); // TestClock.Now

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly FakeCaller _caller = new FakeCaller().As(Roles.Doctor);
    private readonly FakeTimeProvider _clock = TestClock.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCareTeams _careTeams = new();
    private readonly int _serviceId, _patientId, _doctorId, _userId;

    public EmergencyAccessServiceTests()
    {
        _serviceId = _db.AddService().Id;
        _patientId = _db.AddPatient(_serviceId).Id;
        var doctor = _db.AddDoctor("Holder");
        _userId = _db.AddUser(_caller.Subject!, "caller.user").Id;
        doctor.UserId = _userId;
        _db.SaveChanges();
        _doctorId = doctor.Id;
    }

    public void Dispose() => _db.Dispose();

    private EmergencyAccessService Service => new(_db, _caller, _audit, _careTeams, _clock);

    private static EmergencyAccessCreateDto Request(int patientId, EmergencyAccessReason reason = EmergencyAccessReason.PatientUnconscious,
        string? text = null) => new() { PatientId = patientId, Reason = reason, ReasonText = text };

    private async Task<EmergencyAccessGrantDto> GrantAsync(int? patientId = null)
    {
        var result = await Service.GrantAsync(Request(patientId ?? _patientId));
        Assert.True(result.Success, $"the grant must be accepted, got {result.Status}: {result.Error}"); // rule 18
        return result.Value!;
    }

    private int NewPatient() => _db.AddPatient(_serviceId, $"Other Patient {Guid.NewGuid():N}").Id;

    /// <summary>The grants stored and the audit actions, joined: a tuple compares an array by reference.</summary>
    private (int Count, string Actions) Stored() =>
        (_db.EmergencyAccessGrants.AsNoTracking().Count(), string.Join(",", _audit.Actions));

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.1")]
    public async Task Grant_ListedReason_StartsNowEndsExactly24HoursLater_AuditedWithIdsOnly()
    {
        var grant = await GrantAsync();

        Assert.Equal((_patientId, Start, new DateTime(2026, 3, 11, 12, 0, 0, DateTimeKind.Utc)), (grant.PatientId, grant.StartsAt, grant.EndsAt));
        Assert.Equal(DateTimeKind.Utc, grant.EndsAt.Kind); // rule 17
        var stored = _db.EmergencyAccessGrants.AsNoTracking().Single();
        Assert.Equal((grant.Id, _userId, (int?)_doctorId, (int?)null, EmergencyAccessReason.PatientUnconscious, (string?)null),
            (stored.Id, stored.HolderUserId, stored.DoctorId, stored.NurseId, stored.Reason, stored.ReasonText));
        // The exact entry an administrator reads: an allowlist of fields, no clinical content (rule 4, Q-172).
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("EmergencyAccess.Granted", "Patient", _patientId.ToString(CultureInfo.InvariantCulture),
                $$"""{"GrantId":{{grant.Id}},"Reason":"PatientUnconscious","ReasonText":null,"EndsAt":"2026-03-11T12:00:00Z"}"""),
            entry);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(Day - 1)]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.5")]
    public async Task ActiveGrant_FromItsFirstInstantUntil1MicrosecondBefore24Hours_IsActive(long microsecondsAfterStart)
    {
        var grant = await GrantAsync();
        _clock.Advance(TimeSpan.FromMicroseconds(microsecondsAfterStart));

        Assert.Equal(grant.Id, await Service.GetActiveGrantIdAsync(_patientId));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.7")]
    public async Task ActiveGrant_HolderUnlinkedFromTheProfile_IsNotActive_LinkedAgain_IsActive()
    {
        var grant = await GrantAsync();
        var doctor = _db.Doctors.Single(d => d.Id == _doctorId);

        doctor.UserId = null;
        _db.SaveChanges();
        var unlinked = await Service.GetActiveGrantIdAsync(_patientId);
        doctor.UserId = _userId;
        _db.SaveChanges();

        Assert.Null(unlinked);
        Assert.Equal(grant.Id, await Service.GetActiveGrantIdAsync(_patientId)); // the same grant, linked again (rule 4)
    }

    // As below: a grant that waits for its first instant is not active, so it does not count toward the limit of three yet.
    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.8")]
    public async Task Grant_OneOfThreeStartsIn1Microsecond_DoesNotCountYet_AtItsFirstInstantItDoes()
    {
        var waiting = await GrantAsync();
        await GrantAsync(NewPatient());
        await GrantAsync(NewPatient());
        _db.EmergencyAccessGrants.Single(g => g.Id == waiting.Id).StartsAt = Start.AddMicroseconds(1);
        await _db.SaveChangesAsync();

        var before = await Service.GrantAsync(Request(NewPatient()));
        Assert.True((await Service.EndAsync(before.Value!.Id)).Success, "the extra access must be ended"); // rule 18: two and the waiting one
        _clock.Advance(TimeSpan.FromMicroseconds(1));
        var atItsStart = await Service.GrantAsync(Request(NewPatient()));

        Assert.Equal<(ResultStatus, string?)>((ResultStatus.Ok, null), (before.Status, before.Error));
        Assert.Equal((ResultStatus.Conflict, LimitReached), (atItsStart.Status, atItsStart.Error));
    }

    // The server's clock can be set back after a grant; the access then waits for its first instant again.
    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.5")]
    public async Task ActiveGrant_1MicrosecondBeforeItsFirstInstant_IsNotActive_AndCannotBeEnded()
    {
        var grant = await GrantAsync();
        var stored = _db.EmergencyAccessGrants.Single();
        stored.StartsAt = Start.AddMicroseconds(1);
        await _db.SaveChangesAsync();

        Assert.Null(await Service.GetActiveGrantIdAsync(_patientId));
        var ended = await Service.EndAsync(grant.Id);
        Assert.Equal((ResultStatus.Conflict, AlreadyEnded), (ended.Status, ended.Error));

        _clock.Advance(TimeSpan.FromMicroseconds(1)); // rule 4: from its first instant it is active
        Assert.Equal(grant.Id, await Service.GetActiveGrantIdAsync(_patientId));
    }

    [Theory]
    [InlineData(Day)]
    [InlineData(Day + 1)]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.5")]
    public async Task ActiveGrant_At24HoursOrLater_IsNotActive(long microsecondsAfterStart)
    {
        var grant = await GrantAsync();
        _clock.Advance(TimeSpan.FromMicroseconds(Day - 1));
        Assert.Equal(grant.Id, await Service.GetActiveGrantIdAsync(_patientId)); // still active a microsecond before (rule 4)
        _clock.Advance(TimeSpan.FromMicroseconds(microsecondsAfterStart - (Day - 1)));

        Assert.Null(await Service.GetActiveGrantIdAsync(_patientId));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.9")]
    public async Task ActiveGrant_OpensOnlyItsPatient_ForOnlyItsHolder()
    {
        var grant = await GrantAsync();
        var otherPatient = NewPatient();
        Assert.Equal(grant.Id, await Service.GetActiveGrantIdAsync(_patientId)); // positive control (rule 4)

        Assert.Null(await Service.GetActiveGrantIdAsync(otherPatient));
        _caller.Subject = "sub-colleague";
        Assert.Null(await Service.GetActiveGrantIdAsync(_patientId));
    }

    [Theory]
    [InlineData("abcdefghij")]
    [InlineData("a b c d e f g h i j")]
    [InlineData(null, 200)]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.2")]
    public async Task Grant_OtherWithTextOf10Or200CharactersOtherThanSpaces_IsAccepted(string? text, int length = 0)
    {
        var sent = text ?? new string('x', length);

        var result = await Service.GrantAsync(Request(_patientId, EmergencyAccessReason.Other, sent));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal((EmergencyAccessReason.Other, sent),
            _db.EmergencyAccessGrants.AsNoTracking().Select(g => new { g.Reason, g.ReasonText }).AsEnumerable()
                .Select(g => (g.Reason, g.ReasonText)).Single());
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("   ", 0)]
    [InlineData("\t\n  ", 0)]
    [InlineData("abcdefghi", 0)]
    [InlineData(null, 201)]
    [InlineData("abcdefghi                                                  ", 0)]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.2")]
    public async Task Grant_OtherWithMissingBlankOrOutOfLimitText_IsRefused_StoresAndAuditsNothing(string? text, int length)
    {
        var sent = length > 0 ? new string('x', length) : text;

        var result = await Service.GrantAsync(Request(_patientId, EmergencyAccessReason.Other, sent));

        Assert.Equal((ResultStatus.Invalid, OtherNeedsText), (result.Status, result.Error));
        Assert.Equal((0, ""), Stored());
    }

    [Theory]
    [InlineData(EmergencyAccessReason.PatientInEmergencyDepartment)]
    [InlineData(EmergencyAccessReason.PatientUnconscious)]
    [InlineData(EmergencyAccessReason.UrgentConsultation)]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.2")]
    public async Task Grant_ListedReasonWithADescription_IsRefused_StoresNothing(EmergencyAccessReason reason)
    {
        var result = await Service.GrantAsync(Request(_patientId, reason, "A description of ten or more"));

        Assert.Equal((ResultStatus.Invalid, TextOnlyWithOther), (result.Status, result.Error));
        Assert.Equal((0, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.8")]
    public async Task Grant_WithTwoActive_TheThirdIsAccepted()
    {
        await GrantAsync(NewPatient());
        await GrantAsync(NewPatient());
        _audit.Entries.Clear();

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal((3, "EmergencyAccess.Granted"), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.8")]
    public async Task Grant_WithThreeActive_Returns409WithTheReason_StoresNothing()
    {
        await GrantAsync(NewPatient());
        await GrantAsync(NewPatient());
        await GrantAsync(NewPatient());
        _audit.Entries.Clear();

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal((ResultStatus.Conflict, LimitReached), (result.Status, result.Error));
        Assert.Equal((3, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.8")]
    public async Task Grant_ExpiredAtThisInstantOrEndedEarly_DoesNotCount()
    {
        var expired = await GrantAsync(NewPatient());
        _clock.Advance(TimeSpan.FromHours(1));
        var endedEarly = await GrantAsync(NewPatient());
        Assert.True((await Service.EndAsync(endedEarly.Id)).Success, "setup: the holder ends it early"); // rule 18
        await GrantAsync(NewPatient());
        await GrantAsync(NewPatient());
        // The first one ends at this very instant: from then on it counts no more.
        _clock.SetUtcNow(new DateTimeOffset(expired.EndsAt));

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(5, _db.EmergencyAccessGrants.AsNoTracking().Count());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.5")]
    public async Task Grant_SecondForTheSamePatientWhileActive_Returns409_StoresNothing()
    {
        await GrantAsync();
        _audit.Entries.Clear();

        var result = await Service.GrantAsync(Request(_patientId, EmergencyAccessReason.UrgentConsultation));

        Assert.Equal((ResultStatus.Conflict, AlreadyHeld), (result.Status, result.Error));
        Assert.Equal((1, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.7")]
    public async Task Grant_PatientInCallersTeam_Returns409_StoresNothing()
    {
        _careTeams.Current = new CareTeam(_doctorId, Array.Empty<int>());
        _careTeams.Members.Add(_patientId);

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal((ResultStatus.Conflict, "This patient is already in your care team"), (result.Status, result.Error));
        Assert.Equal((0, ""), Stored());
        Assert.Equal(new[] { _patientId }, _careTeams.Asked);
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.7")]
    public async Task Grant_ArchivedPatient_Returns409_StoresNothing()
    {
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Start.AddDays(-1);
        _db.SaveChanges();

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal((ResultStatus.Conflict, "The patient is archived."), (result.Status, result.Error));
        Assert.Equal((0, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.7")]
    public async Task Grant_UnknownPatient_Returns404WithTheRegistryText()
    {
        var result = await Service.GrantAsync(Request(999_999));

        Assert.Equal((ResultStatus.NotFound, "Patient with ID 999999 not found"), (result.Status, result.Error));
        Assert.Equal((0, ""), Stored());
    }

    [Theory]
    [InlineData(Roles.Doctor, "sub-unlinked", "This account is not linked to a doctor profile")]
    [InlineData(Roles.Nurse, "sub-unlinked", "This account is not linked to a nurse profile")]
    [InlineData(Roles.Nurse, "sub-caller", "This account is not linked to a nurse profile")]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.7")]
    public async Task Grant_UnlinkedOrOtherRolesProfile_IsRefusedWithTheReason_StoresNothing(string role, string subject, string reason)
    {
        // The last row: the account is linked, but to a doctor profile, while its role is Nurse.
        _caller.As(role).Subject = subject;

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal((ResultStatus.Forbidden, reason), (result.Status, result.Error));
        Assert.Equal((0, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.1")]
    public async Task Grant_NurseWithoutADepartment_IsAccepted()
    {
        var nurseUser = _db.AddUser("sub-nurse", "nurse.user").Id;
        var nurse = new Nurse { FirstName = "Test", LastName = "Nurse", DepartmentId = null, UserId = nurseUser };
        _db.Nurses.Add(nurse);
        _db.SaveChanges();
        _caller.As(Roles.Nurse).Subject = "sub-nurse";
        _careTeams.Current = null; // a nurse without a department has no care team (Q-140 4)

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal(ResultStatus.Ok, result.Status);
        var stored = _db.EmergencyAccessGrants.AsNoTracking().Single();
        Assert.Equal((nurseUser, (int?)null, (int?)nurse.Id), (stored.HolderUserId, stored.DoctorId, stored.NurseId));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.1")]
    public async Task Grant_ByTheSecondOfTwoLinkedNurses_IsHeldByThatNurse()
    {
        var firstUser = _db.AddUser("sub-first-nurse", "first.nurse").Id;
        _db.Nurses.Add(new Nurse { FirstName = "First", LastName = "Nurse", UserId = firstUser });
        var nurseUser = _db.AddUser("sub-nurse", "nurse.user").Id;
        var nurse = new Nurse { FirstName = "Test", LastName = "Nurse", UserId = nurseUser };
        _db.Nurses.Add(nurse);
        _db.SaveChanges();
        _caller.As(Roles.Nurse).Subject = "sub-nurse";
        _careTeams.Current = null;

        var grant = await GrantAsync();

        var stored = _db.EmergencyAccessGrants.AsNoTracking().Single();
        Assert.Equal((nurseUser, (int?)nurse.Id), (stored.HolderUserId, stored.NurseId)); // the caller's own nurse profile
        Assert.Equal(grant.Id, await Service.GetActiveGrantIdAsync(_patientId)); // a linked nurse reads under it

        nurse.UserId = null;
        _db.SaveChanges();
        Assert.Null(await Service.GetActiveGrantIdAsync(_patientId)); // unlinked, the nurse reads no more (Q-170)
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.8")]
    public async Task Grant_AnotherPersonsActiveGrants_DoNotCountTowardTheLimit()
    {
        var otherUser = _db.AddUser("sub-other", "other.user").Id;
        for (var i = 0; i < 3; i++)
            _db.EmergencyAccessGrants.Add(new EmergencyAccessGrant
            {
                HolderUserId = otherUser, DoctorId = _doctorId, PatientId = NewPatient(),
                Reason = EmergencyAccessReason.UrgentConsultation, StartsAt = Start, EndsAt = Start.AddHours(24)
            });
        _db.SaveChanges();

        var result = await Service.GrantAsync(Request(_patientId));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(4, _db.EmergencyAccessGrants.AsNoTracking().Count());
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.1")]
    public async Task Grant_StartingBetweenTwoMicroseconds_StartsAndEndsOnTheWholeMicrosecond()
    {
        _clock.SetUtcNow(new DateTimeOffset(Start).AddTicks(5)); // half a microsecond past the start

        var grant = await GrantAsync();

        Assert.Equal((Start, Start.AddHours(24)), (grant.StartsAt, grant.EndsAt));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.6")]
    public async Task End_ByHolder_EndsItNow_AndAudits()
    {
        var grant = await GrantAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        _audit.Entries.Clear();

        var result = await Service.EndAsync(grant.Id);

        Assert.Equal(ResultStatus.Ok, result.Status);
        var now = new DateTime(2026, 3, 10, 14, 0, 0, DateTimeKind.Utc);
        var stored = _db.EmergencyAccessGrants.AsNoTracking().Single();
        Assert.Equal((now, (DateTime?)now, "sub-caller"), (stored.EndsAt, stored.EndedEarlyAt, stored.EndedBy));
        Assert.Null(await Service.GetActiveGrantIdAsync(_patientId));
        Assert.Equal(new[] { ("EmergencyAccess.Ended", (string?)"Patient", (string?)_patientId.ToString(CultureInfo.InvariantCulture),
            $$"""{"GrantId":{{grant.Id}},"EndedByAdmin":false}""") }, _audit.Entries.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task End_ByAdmin_EndsItNow_AndAuditsTheAdmin()
    {
        var grant = await GrantAsync();
        _audit.Entries.Clear();
        _caller.As(Roles.Admin).Subject = "sub-admin";

        var result = await Service.EndAsync(grant.Id);

        Assert.Equal(ResultStatus.Ok, result.Status);
        var stored = _db.EmergencyAccessGrants.AsNoTracking().Single();
        Assert.Equal((Start, "sub-admin"), (stored.EndsAt, stored.EndedBy));
        Assert.Equal(new[] { $$"""{"GrantId":{{grant.Id}},"EndedByAdmin":true}""" }, _audit.Entries.Select(e => e.Details).ToArray());
    }

    [Theory]
    [InlineData(Roles.Doctor, false)]
    [InlineData(Roles.Nurse, false)]
    [InlineData(Roles.Doctor, true)]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.6")]
    public async Task End_ByOtherStaffOrUnknownId_IsTheSameEmptyForbidden_GrantStays(string role, bool unknownId)
    {
        var grant = await GrantAsync();
        _audit.Entries.Clear();
        _caller.As(role).Subject = unknownId ? "sub-caller" : "sub-colleague";

        var result = await Service.EndAsync(unknownId ? grant.Id + 1000 : grant.Id);

        // ServiceResult.Denied: no reason, so the answer is the empty 403 (R-156).
        Assert.Equal((ResultStatus.Forbidden, (string?)null), (result.Status, result.Error));
        Assert.Equal(new DateTime(2026, 3, 11, 12, 0, 0, DateTimeKind.Utc), _db.EmergencyAccessGrants.AsNoTracking().Single().EndsAt);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.6")]
    public async Task End_AlreadyEnded_Returns409_AndAuditsNothing()
    {
        var grant = await GrantAsync();
        Assert.True((await Service.EndAsync(grant.Id)).Success, "setup: the first end"); // rule 18
        _audit.Entries.Clear();

        var result = await Service.EndAsync(grant.Id);

        Assert.Equal((ResultStatus.Conflict, AlreadyEnded), (result.Status, result.Error));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.5")]
    public async Task Grant_AfterTheEnd_NewReason_IsANewGrantAndANewAuditEntry()
    {
        var first = await GrantAsync();
        _clock.Advance(TimeSpan.FromHours(24));

        var second = await Service.GrantAsync(Request(_patientId, EmergencyAccessReason.Other, "Called in by the night registrar"));

        Assert.Equal(ResultStatus.Ok, second.Status);
        Assert.NotEqual(first.Id, second.Value!.Id);
        Assert.Equal(new DateTime(2026, 3, 12, 12, 0, 0, DateTimeKind.Utc), second.Value.EndsAt);
        Assert.Equal(new[] { "EmergencyAccess.Granted", "EmergencyAccess.Granted" }, _audit.Actions.ToArray());
        Assert.Equal(second.Value.Id, await Service.GetActiveGrantIdAsync(_patientId));
    }

    // ---------- After an administrator's end (Q-215) ----------

    private async Task<(ResultStatus, string?)> AskAsync(int? patientId = null)
    {
        var result = await Service.GrantAsync(Request(patientId ?? _patientId, EmergencyAccessReason.UrgentConsultation));
        return (result.Status, result.Error);
    }

    /// <summary>An administrator ends it now; then the caller is the holder again and the audit is empty.</summary>
    private async Task EndByAdminAsync(int grantId)
    {
        var (subject, role) = (_caller.Subject, _caller.RoleSet.Single());
        _caller.As(Roles.Admin).Subject = "sub-admin";
        Assert.True((await Service.EndAsync(grantId)).Success, "setup: the administrator ends the access"); // rule 18
        _caller.As(role).Subject = subject;
        _audit.Entries.Clear();
    }

    /// <summary>A new account linked to a new profile of the role becomes the caller. Returns the profile's id.</summary>
    private int BecomeNew(string role, string subject)
    {
        int profileId;
        if (role == Roles.Nurse)
        {
            var nurse = new Nurse { FirstName = "Test", LastName = "Nurse" };
            _db.Nurses.Add(nurse);
            _db.SaveChanges();
            profileId = nurse.Id;
        }
        else profileId = _db.AddDoctor(subject).Id;
        LinkAndBecome(role, profileId, subject);
        return profileId;
    }

    /// <summary>The profile is linked to a new account, which becomes the caller.</summary>
    private void LinkAndBecome(string role, int profileId, string subject)
    {
        var userId = _db.AddUser(subject, subject).Id;
        if (role == Roles.Nurse) _db.Nurses.Single(n => n.Id == profileId).UserId = userId;
        else _db.Doctors.Single(d => d.Id == profileId).UserId = userId;
        _db.SaveChanges();
        _caller.As(role).Subject = subject;
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AfterAnAdminEndedIt_Returns409_StoresAndAuditsNothing(string role)
    {
        BecomeNew(role, "sub-holder");
        await EndByAdminAsync((await GrantAsync()).Id);

        Assert.Equal((ResultStatus.Conflict, AdminEnded), await AskAsync());
        Assert.Equal((1, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_1MicrosecondBefore24HoursAfterTheAdminsEnd_IsRefused_At24Hours_IsAccepted()
    {
        var first = await GrantAsync();
        _clock.Advance(TimeSpan.FromHours(2)); // the end differs from the start, so the block counts from the end
        await EndByAdminAsync(first.Id);

        _clock.Advance(TimeSpan.FromMicroseconds(Day - 1));
        Assert.Equal((ResultStatus.Conflict, AdminEnded), await AskAsync());
        Assert.Equal((1, ""), Stored());

        _clock.Advance(TimeSpan.FromMicroseconds(1));
        Assert.Equal((ResultStatus.Ok, (string?)null), await AskAsync());
        Assert.Equal((2, "EmergencyAccess.Granted"), Stored());
        Assert.Equal(EmergencyAccessReason.UrgentConsultation,
            _db.EmergencyAccessGrants.AsNoTracking().Single(g => g.Id != first.Id).Reason); // the new reason
    }

    [Theory]
    [InlineData(Roles.Doctor)] // a doctor only
    [InlineData(Roles.Admin)] // a doctor who is also an administrator
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_RightAfterTheHolderEndedIt_IsAccepted(string alsoRole)
    {
        _caller.RoleSet.Add(alsoRole);
        Assert.True((await Service.EndAsync((await GrantAsync()).Id)).Success, "setup: the holder ends it"); // rule 18
        _audit.Entries.Clear();

        Assert.Equal((ResultStatus.Ok, (string?)null), await AskAsync());
        Assert.Equal((2, "EmergencyAccess.Granted"), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AdminEndedItForOnePatient_AnotherPatientIsAccepted()
    {
        await EndByAdminAsync((await GrantAsync()).Id);
        Assert.Equal((ResultStatus.Conflict, AdminEnded), await AskAsync()); // the block exists (rule 4)

        Assert.Equal((ResultStatus.Ok, (string?)null), await AskAsync(NewPatient()));
        Assert.Equal((2, "EmergencyAccess.Granted"), Stored());
    }

    [Theory]
    [InlineData(Roles.Doctor)] // both NurseIds are null
    [InlineData(Roles.Nurse)] // both DoctorIds are null
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AdminEndedAColleaguesAccess_AnotherPersonOfTheSameRoleIsAccepted(string role)
    {
        BecomeNew(role, "sub-holder");
        await EndByAdminAsync((await GrantAsync()).Id);
        Assert.Equal((ResultStatus.Conflict, AdminEnded), await AskAsync()); // the block exists (rule 4)
        BecomeNew(role, "sub-colleague");

        Assert.Equal((ResultStatus.Ok, (string?)null), await AskAsync());
        Assert.Equal((2, "EmergencyAccess.Granted"), Stored());
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AdminEndedIt_TheProfileOnANewAccount_IsStillRefused(string role)
    {
        var profileId = BecomeNew(role, "sub-holder");
        await EndByAdminAsync((await GrantAsync()).Id);
        LinkAndBecome(role, profileId, "sub-new-account");

        Assert.Equal((ResultStatus.Conflict, AdminEnded), await AskAsync());
        Assert.Equal((1, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AdminEndedIt_TheAccountOnAnotherProfile_IsStillRefused()
    {
        await EndByAdminAsync((await GrantAsync()).Id);
        _db.Doctors.Single(d => d.Id == _doctorId).UserId = null;
        _db.AddDoctor("Second profile").UserId = _userId;
        _db.SaveChanges();

        Assert.Equal((ResultStatus.Conflict, AdminEnded), await AskAsync());
        Assert.Equal((1, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_FormerHolderEndedIt_TheProfileOnANewAccount_IsAccepted()
    {
        // Who ended it is compared with the access's own holder, not with the account that asks now.
        Assert.True((await Service.EndAsync((await GrantAsync()).Id)).Success, "setup: the holder ends it"); // rule 18
        _audit.Entries.Clear();
        LinkAndBecome(Roles.Doctor, _doctorId, "sub-new-account");

        Assert.Equal((ResultStatus.Ok, (string?)null), await AskAsync());
        Assert.Equal((2, "EmergencyAccess.Granted"), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_ActiveAndAlsoEndedByAnAdmin_SaysItIsHeldAlready()
    {
        // The profile's former account lost its access an hour ago; the caller's own access is active.
        var former = _db.AddUser("sub-former", "former.user").Id;
        _db.EmergencyAccessGrants.AddRange(
            new EmergencyAccessGrant
            {
                HolderUserId = former, DoctorId = _doctorId, PatientId = _patientId, Reason = EmergencyAccessReason.UrgentConsultation,
                StartsAt = Start.AddHours(-2), EndsAt = Start.AddHours(-1), EndedEarlyAt = Start.AddHours(-1), EndedBy = "sub-admin"
            },
            new EmergencyAccessGrant
            {
                HolderUserId = _userId, DoctorId = _doctorId, PatientId = _patientId, Reason = EmergencyAccessReason.UrgentConsultation,
                StartsAt = Start, EndsAt = Start.AddHours(24)
            });
        _db.SaveChanges();

        Assert.Equal((ResultStatus.Conflict, AlreadyHeld), await AskAsync());
        Assert.Equal((2, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AdminEndedItAndThreeOthersAreActive_NamesTheAdminsEnd()
    {
        await EndByAdminAsync((await GrantAsync()).Id);
        for (var i = 0; i < 3; i++) await GrantAsync(NewPatient());
        _audit.Entries.Clear();

        Assert.Equal((ResultStatus.Conflict, AdminEnded), await AskAsync());
        Assert.Equal((4, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AdminEndedItAndThePatientIsArchived_SaysArchived()
    {
        await EndByAdminAsync((await GrantAsync()).Id);
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Start;
        _db.SaveChanges();

        Assert.Equal((ResultStatus.Conflict, "The patient is archived."), await AskAsync());
        Assert.Equal((1, ""), Stored());
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.10")]
    public async Task AuditRead_RecordsThePatientAndIdsOnly()
    {
        await Service.AuditReadAsync(41, _patientId, EmergencyRead.History, 7);

        Assert.Equal(new[] { ("EmergencyAccess.Read", (string?)"Patient", (string?)_patientId.ToString(CultureInfo.InvariantCulture),
            """{"GrantId":41,"Read":"History","RecordId":7}""") }, _audit.Entries.ToArray());
    }

    /// <summary>The caller's care team and its patients, set by the test; records which patients it was asked about.</summary>
    private sealed class FakeCareTeams : ICareTeamService
    {
        public CareTeam? Current { get; set; }
        public HashSet<int> Members { get; } = new();
        public List<int> Asked { get; } = new();

        public Task<CareTeam?> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task<bool> IncludesPatientAsync(CareTeam team, int patientId, CancellationToken cancellationToken = default)
        {
            Asked.Add(patientId);
            return Task.FromResult(team == Current && Members.Contains(patientId));
        }
    }
}
