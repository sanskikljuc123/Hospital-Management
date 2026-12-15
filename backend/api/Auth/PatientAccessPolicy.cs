using Domain.Constants;
using Services.CareTeamService;
using Services.Common;
using Services.UserService;

namespace api.Auth
{
    /// <summary>Which staff roles may see every patient's data for a given resource.</summary>
    public enum StaffScope
    {
        /// <summary>Admin, Doctor, Nurse (patient registry, appointments).</summary>
        Staff,
        /// <summary>Doctor, Nurse (clinical content), each only for the patients of their care team (Q-139, Q-140).</summary>
        ClinicalStaff
    }

    public enum AccessDecision
    {
        Allow,
        /// <summary>Staff asked for something that does not exist (patient registry and appointments only).</summary>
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
    }

    public sealed class PatientAccessPolicy : IPatientAccessPolicy
    {
        private readonly ICurrentUserContext _caller;
        private readonly IUserService _users;
        private readonly ICareTeamService _careTeams;

        public PatientAccessPolicy(ICurrentUserContext caller, IUserService users, ICareTeamService careTeams)
        {
            _caller = caller;
            _users = users;
            _careTeams = careTeams;
        }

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

        private bool IsClinicalStaffAsking(StaffScope scope) =>
            scope == StaffScope.ClinicalStaff && (_caller.IsInRole(Roles.Doctor) || _caller.IsInRole(Roles.Nurse));

        private bool IsRegistryStaffAsking(StaffScope scope) =>
            scope == StaffScope.Staff
            && (_caller.IsInRole(Roles.Admin) || _caller.IsInRole(Roles.Doctor) || _caller.IsInRole(Roles.Nurse) || _caller.IsInRole(Roles.Patient));
    }
}
