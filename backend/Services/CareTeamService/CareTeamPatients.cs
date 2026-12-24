using Data;

namespace Services.CareTeamService
{
    /// <summary>The one query that says whose records a care team reaches, so no list or check can miss a source (R-158).</summary>
    public static class CareTeamPatients
    {
        /// <summary>The ids of the team's patients, by a counting appointment or a counting stay; an id may repeat.</summary>
        public static IQueryable<int> PatientIdsOf(this ApplicationDbContext context, CareTeam team) =>
            context.Appointments.Where(team.CountingAppointments()).Select(a => a.PatientId)
                .Concat(context.Admissions.Where(team.CountingAdmissions()).Select(a => a.PatientId));
    }
}
