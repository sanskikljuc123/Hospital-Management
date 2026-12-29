namespace Services.CareTeamService
{
    /// <summary>Who is in a patient's care team (Q-139, Q-140). Asked by the services that decide by the caller's departments.</summary>
    public interface ICareTeamService
    {
        /// <summary>
        /// The caller's team: a Doctor by their linked doctor profile, a Nurse by her linked nurse profile. Null when the
        /// caller has no such profile, is in no other role, or is a nurse without a department and without an active
        /// assignment: such a caller reaches no medical record (Q-140 4).
        /// </summary>
        Task<CareTeam?> GetCurrentAsync(CancellationToken cancellationToken = default);

        /// <summary>Whether the patient has a counting appointment or stay for <paramref name="team"/>.</summary>
        Task<bool> IncludesPatientAsync(CareTeam team, int patientId, CancellationToken cancellationToken = default);
    }
}
