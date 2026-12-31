using api.Auth;
using Domain.Constants;
using Domain.Dtos;
using HospitalManagement.UnitTests.Appointments;
using Services.CareTeamService;
using Services.Common;
using Services.EmergencyAccessService;
using Services.UserService;

namespace HospitalManagement.UnitTests.Authorization;

/// <summary>
/// The single ownership policy (ARCHITECTURE D-9, §3). The API tests prove the endpoints use it
/// (BolaTests); these tests pin down the rules themselves, role by role.
/// </summary>
[Trait("Category", "Security")]
public class PatientAccessPolicyTests
{
    private const int OwnPatient = 7, OtherPatient = 8;

    private readonly AppointmentTestBed.FakeUser _caller = new();
    private readonly FakeUsers _users = new();
    private readonly FakeCareTeams _careTeams = new();
    private readonly FakeEmergencyGrants _grants = new();
    private PatientAccessPolicy Policy => new(_caller, _users, _careTeams, _grants);

    // Break exception: only the clinical rows moved to the care-team tests below (Q-140); the registry rows assert as before and B-0005 still applies.
    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-004")]
    public async Task Staff_ReachEveryPatient_AndGetNotFoundForMissing(string role)
    {
        _caller.ActAs(role);

        // Compared with literal values, not with PatientScope.All: a broken factory would change both sides.
        var list = await Policy.ListScopeAsync(StaffScope.Staff);
        Assert.Equal(new PatientScope(AllPatients: true, OnlyPatientId: null), list);
        Assert.False(list.IsEmpty, "staff reach every patient, so the scope is not empty");
        Assert.Equal(AccessDecision.Allow, await Policy.CheckAsync(OtherPatient, StaffScope.Staff));
        Assert.Equal(AccessDecision.NotFound, await Policy.CheckAsync(null, StaffScope.Staff));
        Assert.Empty(_careTeams.Asked);
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-111")]
    [Trait("Scenario", "F-17.4")]
    [Trait("Scenario", "F-17.6")]
    public async Task ClinicalStaff_WithACareTeam_ListTheTeam_AndReachOnlyItsPatients(string role)
    {
        _caller.ActAs(role);
        _careTeams.Current = new CareTeam(5, new[] { 3 });
        _careTeams.Members.Add(OwnPatient);

        // A team, never "all patients" (Q-140): compared with literal values.
        var list = await Policy.ListScopeAsync(StaffScope.ClinicalStaff);
        Assert.Equal(new PatientScope(AllPatients: false, OnlyPatientId: null, Team: new CareTeam(5, new[] { 3 })), list);
        Assert.False(list.IsEmpty, "a doctor or nurse with a care team reaches its patients");
        Assert.Equal(AccessDecision.Allow, await Policy.CheckAsync(OwnPatient, StaffScope.ClinicalStaff));
        // Outside the team and an unknown record get the same answer, so ids cannot be probed (Q-140 4).
        Assert.Equal(AccessDecision.Forbidden, await Policy.CheckAsync(OtherPatient, StaffScope.ClinicalStaff));
        Assert.Equal(AccessDecision.Forbidden, await Policy.CheckAsync(null, StaffScope.ClinicalStaff));
        Assert.Equal(new[] { OwnPatient, OtherPatient }, _careTeams.Asked);
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-107")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.6")]
    public async Task ClinicalStaff_WithoutACareTeam_ReachNoPatient(string role)
    {
        _caller.ActAs(role);
        _careTeams.Current = null;
        _careTeams.Members.Add(OwnPatient);

        var list = await Policy.ListScopeAsync(StaffScope.ClinicalStaff);
        Assert.Equal(new PatientScope(AllPatients: false, OnlyPatientId: null, Team: null), list);
        Assert.True(list.IsEmpty, "a doctor or nurse without a profile or department reaches no record (Q-140 4)");
        Assert.Equal(AccessDecision.Forbidden, await Policy.CheckAsync(OwnPatient, StaffScope.ClinicalStaff));
        Assert.Empty(_careTeams.Asked);
    }

    // An administrator is refused clinical data by the role, before any care team is asked (R-020, R-005). The fake offers a
    // team that holds the patient, which the real CareTeamService never gives an administrator (CareTeamService.cs:26-28):
    // without it, that second guard hid a policy that let Admin in (B-1008, RED_EVIDENCE 2026-12-08).
    [Fact]
    [Trait("Risk", "R-020")]
    [Trait("Risk", "R-005")]
    public async Task Admin_IsNotClinicalStaff()
    {
        _careTeams.Current = new CareTeam(5, new[] { 3 });
        _careTeams.Members.Add(OtherPatient);
        // Positive control (rule 21 c): with the same team a doctor reaches the patient, so the refusal below is the role's.
        var doctor = new AppointmentTestBed.FakeUser();
        doctor.ActAs(Roles.Doctor);
        Assert.Equal(AccessDecision.Allow, await new PatientAccessPolicy(doctor, _users, _careTeams, _grants).CheckAsync(OtherPatient, StaffScope.ClinicalStaff));
        _caller.ActAs(Roles.Admin);

        var decision = await Policy.CheckAsync(OtherPatient, StaffScope.ClinicalStaff);
        var list = await Policy.ListScopeAsync(StaffScope.ClinicalStaff);

        Assert.Equal(AccessDecision.Forbidden, decision);
        Assert.Equal(new PatientScope(AllPatients: false, OnlyPatientId: null), list);
        Assert.True(list.IsEmpty, "an administrator reaches no clinical data, so the scope is empty");
        // Only the doctor's check above asked the care team (rule 10): the administrator was decided by the role alone.
        Assert.Equal(1, _careTeams.CurrentCalls);
        Assert.Equal(new[] { OtherPatient }, _careTeams.Asked);
    }

    [Theory]
    [InlineData(StaffScope.Staff)]
    [InlineData(StaffScope.ClinicalStaff)]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-003")]
    [Trait("Risk", "R-004")]
    public async Task LinkedPatient_ReachesOnlyOwnRecord_AndMissingLooksLikeForeign(StaffScope scope)
    {
        _caller.ActAs(Roles.Patient);
        _users.OwnPatientId = OwnPatient;

        var list = await Policy.ListScopeAsync(scope);
        Assert.Equal(new PatientScope(AllPatients: false, OnlyPatientId: OwnPatient), list);
        Assert.False(list.IsEmpty, "a linked patient reaches their own record, so the scope is not empty");
        Assert.Equal(AccessDecision.Allow, await Policy.CheckAsync(OwnPatient, scope));
        Assert.Equal(AccessDecision.Forbidden, await Policy.CheckAsync(OtherPatient, scope));
        Assert.Equal(AccessDecision.Forbidden, await Policy.CheckAsync(null, scope));
        // A patient is never judged by a care team (R-101).
        Assert.Equal(0, _careTeams.CurrentCalls);
    }

    [Fact]
    [Trait("Risk", "R-001")]
    [Trait("Scenario", "F-10.3")]
    public async Task UnlinkedPatient_ReachesNothing()
    {
        _caller.ActAs(Roles.Patient);
        _users.OwnPatientId = null;

        var list = await Policy.ListScopeAsync(StaffScope.Staff);
        Assert.Equal(new PatientScope(AllPatients: false, OnlyPatientId: null), list);
        Assert.True(list.IsEmpty, "an unlinked patient reaches nothing, so the scope is empty");
        Assert.Equal(AccessDecision.Forbidden, await Policy.CheckAsync(OwnPatient, StaffScope.Staff));
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-151")]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.3")]
    [Trait("Scenario", "F-21.4")]
    public async Task WithAnActiveEmergencyAccess_ReadIsAllowed_WriteAndListStayTheTeams(string role)
    {
        _caller.ActAs(role);
        _careTeams.Current = new CareTeam(5, new[] { 3 });
        _careTeams.Members.Add(OwnPatient);
        _grants.Active[OtherPatient] = 41;

        Assert.Equal(new ReadDecision(AccessDecision.Allow, 41), await Policy.CheckReadAsync(OtherPatient, StaffScope.ClinicalStaff));
        // Every write asks CheckAsync, which emergency access never opens (R-151).
        Assert.Equal(AccessDecision.Forbidden, await Policy.CheckAsync(OtherPatient, StaffScope.ClinicalStaff));
        Assert.Equal(new PatientScope(AllPatients: false, OnlyPatientId: null, Team: new CareTeam(5, new[] { 3 })),
            await Policy.ListScopeAsync(StaffScope.ClinicalStaff));
        // Without a grant for the patient, and for an unknown record, the read stays refused.
        Assert.Equal(new ReadDecision(AccessDecision.Forbidden), await Policy.CheckReadAsync(OtherPatient + 1, StaffScope.ClinicalStaff));
        Assert.Equal(new ReadDecision(AccessDecision.Forbidden), await Policy.CheckReadAsync(null, StaffScope.ClinicalStaff));
        Assert.Equal(new[] { OtherPatient, OtherPatient + 1 }, _grants.Asked);
        Assert.True(Policy.ReadsAsClinicalStaff, "a doctor or nurse reads drafts and history");
    }

    [Theory]
    [InlineData(Roles.Doctor)]
    [InlineData(Roles.Nurse)]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.3")]
    public async Task TeamRead_IsAllowedWithoutAskingForAGrant(string role)
    {
        _caller.ActAs(role);
        _careTeams.Current = new CareTeam(5, new[] { 3 });
        _careTeams.Members.Add(OwnPatient);
        _grants.Active[OwnPatient] = 41;

        // A team read is never an emergency read, so it is not audited as one (Q-172).
        Assert.Equal(new ReadDecision(AccessDecision.Allow), await Policy.CheckReadAsync(OwnPatient, StaffScope.ClinicalStaff));
        Assert.Empty(_grants.Asked);
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Patient)]
    [Trait("Risk", "R-154")]
    [Trait("Scenario", "F-21.7")]
    public async Task AdminOrPatient_NeverReadUnderEmergencyAccess(string role)
    {
        _caller.ActAs(role);
        _users.OwnPatientId = OwnPatient;
        _grants.Active[OtherPatient] = 41;
        _grants.Active[OwnPatient] = 42;

        Assert.Equal(new ReadDecision(AccessDecision.Forbidden), await Policy.CheckReadAsync(OtherPatient, StaffScope.ClinicalStaff));
        Assert.Empty(_grants.Asked);
        Assert.False(Policy.ReadsAsClinicalStaff, "an administrator or patient never reads drafts");
    }

    /// <summary>The caller's active emergency accesses by patient, set by the test; records which patients it was asked about.</summary>
    private sealed class FakeEmergencyGrants : IEmergencyAccessService
    {
        public Dictionary<int, int> Active { get; } = new();
        public List<int> Asked { get; } = new();

        public Task<int?> GetActiveGrantIdAsync(int patientId, CancellationToken cancellationToken = default)
        {
            Asked.Add(patientId);
            return Task.FromResult(Active.TryGetValue(patientId, out var id) ? id : (int?)null);
        }

        public Task<ServiceResult<EmergencyAccessGrantDto>> GrantAsync(EmergencyAccessCreateDto dto, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EmergencyAccessGrantDto?> GetActiveGrantAsync(int patientId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ServiceResult<bool>> EndAsync(int grantId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task AuditReadAsync(int grantId, int patientId, EmergencyRead read, int? recordId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>The caller's care team and its patients, set by the test; records which patients it was asked about.</summary>
    private sealed class FakeCareTeams : ICareTeamService
    {
        public CareTeam? Current { get; set; }
        public HashSet<int> Members { get; } = new();
        public List<int> Asked { get; } = new();
        public int CurrentCalls { get; private set; }

        public Task<CareTeam?> GetCurrentAsync(CancellationToken cancellationToken = default)
        {
            CurrentCalls++;
            return Task.FromResult(Current);
        }

        public Task<bool> IncludesPatientAsync(CareTeam team, int patientId, CancellationToken cancellationToken = default)
        {
            Asked.Add(patientId);
            return Task.FromResult(team == Current && Members.Contains(patientId));
        }
    }

    private sealed class FakeUsers : IUserService
    {
        public int? OwnPatientId { get; set; }
        public Task<int?> GetCurrentPatientIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(OwnPatientId);

        public Task<bool> SyncCurrentUserAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CurrentUserDto?> GetCurrentAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int?> GetCurrentDoctorIdAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<UserDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ServiceResult<UserStatusResultDto>> SetActiveAsync(int id, bool isActive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ServiceResult<UserDto>> LinkAsync(int id, UserLinkDto link, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
