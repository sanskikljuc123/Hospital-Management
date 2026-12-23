using Domain.Constants;
using Services.CareTeamService;
using Services.Common;
using Services.EmergencyAccessService;
using Services.UserService;

namespace api.Auth
{
    /// <summary>Which staff roles may see every patient's data for a given resource.</summary>
    public enum StaffScope
    {
        /// <summary>Admin, Doctor, Nurse (patient registry, appointments, hospital stays).</summary>
        Staff,
        /// <summary>Doctor, Nurse (clinical content), each only for the patients of their care team (Q-139, Q-140).</summary>
        ClinicalStaff
    }

    public enum AccessDecision
    {
        Allow,
        /// <summary>Staff asked for something that does not exist (patient registry, appointments and hospital stays only).</summary>
        NotFound,
        /// <summary>
        /// Not the caller's patient, or outside the caller's care team — or it does not exist and the caller is not staff
        /// of the registry.
        /// </summary>
        Forbidden
    }

    /// <summary>The patients a caller may see in a list.</summary>
    /// <param name="Team">For clinical staff: the patients of this care team (Q-140), never all patients.</param>
    public readonly record struct PatientScope(bool AllPatients, int? OnlyPatientId, CareTeam? Team = null)
    {
        public static PatientScope All => new(true, null);
        public static PatientScope Nobody => new(false, null);
        public static PatientScope Only(int patientId) => new(false, patientId);
        public static PatientScope InTeam(CareTeam team) => new(false, null, team);
        public bool IsEmpty => !AllPatients && OnlyPatientId == null && Team == null;
    }

    /// <summary>A read decision; <paramref name="EmergencyGrantId"/> is set when only an emergency access allows it (Q-170).</summary>
    public readonly record struct ReadDecision(AccessDecision Decision, int? EmergencyGrantId = null);

    /// <summary>
    /// The single place that decides whether the caller may reach data that belongs to a patient
    /// (ARCHITECTURE.md §3, decision D-9). Role attributes decide which endpoints a role may call; this policy
    /// decides which patient's data; services enforce business rules. Controllers never resolve ownership
    /// themselves (guarded by an architecture test).
    /// <para>
    /// Rules: for the patient registry and appointments, staff reach every patient. For clinical content, a doctor or
    /// nurse reaches only the patients of their care team, and gets the same answer (403) for a missing id as for a
    /// patient outside the team (Q-140 4). Anyone else reaches only the patient record linked to their account, and
    /// gets the same answer (403) for a missing id as for someone else's, so ids cannot be probed.
    /// </para>
    /// </summary>
    public interface IPatientAccessPolicy
    {
        /// <summary>The patients the caller may list.</summary>
        Task<PatientScope> ListScopeAsync(StaffScope scope, CancellationToken cancellationToken = default);

        /// <summary>
        /// Whether the caller may reach a resource of <paramref name="resourcePatientId"/>;
        /// pass <c>null</c> when the resource does not exist.
        /// </summary>
        Task<AccessDecision> CheckAsync(int? resourcePatientId, StaffScope scope, CancellationToken cancellationToken = default);

        /// <summary>
        /// As <see cref="CheckAsync"/>, for a read only: a doctor or nurse outside the care team is also allowed while they
        /// hold an active emergency access to the patient, and the decision names that access so the read is audited
        /// (Q-170, Q-172). The team is asked first, so a team read is never an emergency read. Every write asks
        /// <see cref="CheckAsync"/>, which emergency access never opens (R-151).
        /// </summary>
        Task<ReadDecision> CheckReadAsync(int? resourcePatientId, StaffScope scope, CancellationToken cancellationToken = default);

        /// <summary>Whether the caller reads clinical content as a doctor or nurse: drafts and history included (R-101).</summary>
        bool ReadsAsClinicalStaff { get; }
    }

    public sealed class PatientAccessPolicy : IPatientAccessPolicy
    {
        private readonly ICurrentUserContext _caller;
        private readonly IUserService _users;
        private readonly ICareTeamService _careTeams;
        private readonly IEmergencyAccessService _emergency;

        public PatientAccessPolicy(ICurrentUserContext caller, IUserService users, ICareTeamService careTeams,
            IEmergencyAccessService emergency)
        {
            _caller = caller;
            _users = users;
            _careTeams = careTeams;
            _emergency = emergency;
        }

        public bool ReadsAsClinicalStaff => IsClinicalStaffAsking(StaffScope.ClinicalStaff);

        public async Task<PatientScope> ListScopeAsync(StaffScope scope, CancellationToken cancellationToken = default)
        {
            if (IsClinicalStaffAsking(scope))
            {
                var team = await _careTeams.GetCurrentAsync(cancellationToken);
                // Stryker disable once Conditional : equivalent; InTeam(null) is the same value as Nobody, and B-0162 breaks the null branch
                return team is null ? PatientScope.Nobody : PatientScope.InTeam(team);
            }
            if (IsRegistryStaffAsking(scope)) return PatientScope.All;
            var own = await _users.GetCurrentPatientIdAsync(cancellationToken);
            return own.HasValue ? PatientScope.Only(own.Value) : PatientScope.Nobody;
        }

        public async Task<AccessDecision> CheckAsync(int? resourcePatientId, StaffScope scope, CancellationToken cancellationToken = default)
        {
            if (IsClinicalStaffAsking(scope))
            {
                // A missing record and a record outside the team get the same answer (Q-140 4, R-111).
                if (!resourcePatientId.HasValue) return AccessDecision.Forbidden;
                var team = await _careTeams.GetCurrentAsync(cancellationToken);
                return team is not null && await _careTeams.IncludesPatientAsync(team, resourcePatientId.Value, cancellationToken)
                    ? AccessDecision.Allow
                    : AccessDecision.Forbidden;
            }
            if (IsRegistryStaffAsking(scope)) return resourcePatientId.HasValue ? AccessDecision.Allow : AccessDecision.NotFound;
            if (!resourcePatientId.HasValue) return AccessDecision.Forbidden;

            var own = await _users.GetCurrentPatientIdAsync(cancellationToken);
            return own == resourcePatientId ? AccessDecision.Allow : AccessDecision.Forbidden;
        }

        public async Task<ReadDecision> CheckReadAsync(int? resourcePatientId, StaffScope scope,
            CancellationToken cancellationToken = default)
        {
            var decision = await CheckAsync(resourcePatientId, scope, cancellationToken);
            // The team first: its reads are not emergency reads. Administrators and patients never hold emergency access.
            if (decision == AccessDecision.Allow || !resourcePatientId.HasValue || !IsClinicalStaffAsking(scope))
                return new ReadDecision(decision);
            var grantId = await _emergency.GetActiveGrantIdAsync(resourcePatientId.Value, cancellationToken);
            return grantId is { } grant ? new ReadDecision(AccessDecision.Allow, grant) : new ReadDecision(decision);
        }

        private bool IsClinicalStaffAsking(StaffScope scope) =>
            scope == StaffScope.ClinicalStaff && (_caller.IsInRole(Roles.Doctor) || _caller.IsInRole(Roles.Nurse));

        private bool IsRegistryStaffAsking(StaffScope scope) =>
            scope == StaffScope.Staff
            && (_caller.IsInRole(Roles.Admin) || _caller.IsInRole(Roles.Doctor) || _caller.IsInRole(Roles.Nurse));
    }
}
