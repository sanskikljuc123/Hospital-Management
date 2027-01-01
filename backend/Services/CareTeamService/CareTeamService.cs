using Data;
using Domain.Constants;
using Microsoft.EntityFrameworkCore;
using Services.Common;

namespace Services.CareTeamService
{
    public class CareTeamService : ICareTeamService
    {
        private readonly ApplicationDbContext _context;
        private readonly ICurrentUserContext _caller;
        private readonly TimeProvider _time;

        public CareTeamService(ApplicationDbContext context, ICurrentUserContext caller, TimeProvider time)
        {
            _context = context;
            _caller = caller;
            _time = time;
        }

        public async Task<CareTeam?> GetCurrentAsync(CancellationToken cancellationToken = default)
        {
            var subject = _caller.Subject;
            if (subject == null) return null;
            // One role per account (Q-115); the doctor role decides if an account ever had both.
            if (_caller.IsInRole(Roles.Doctor)) return await DoctorTeamAsync(subject, cancellationToken);
            if (_caller.IsInRole(Roles.Nurse)) return await NurseTeamAsync(subject, cancellationToken);
            return null;
        }

        public async Task<bool> IncludesPatientAsync(CareTeam team, int patientId, CancellationToken cancellationToken = default) =>
            await _context.PatientIdsOf(team).Where(id => id == patientId).AnyAsync(cancellationToken);

        /// <summary>The doctor's own profile and, when they have one, their department of today.</summary>
        private async Task<CareTeam?> DoctorTeamAsync(string subject, CancellationToken cancellationToken)
        {
            var doctor = await _context.Doctors.AsNoTracking()
                .Where(d => d.User != null && d.User.KeycloakId == subject)
                .Select(d => new { d.Id, d.DepartmentId })
                .FirstOrDefaultAsync(cancellationToken);
            if (doctor == null) return null;
            return new CareTeam(doctor.Id, doctor.DepartmentId is { } department ? new[] { department } : Array.Empty<int>());
        }

        /// <summary>The nurse's department and the department of her assignment while it is active.</summary>
        private async Task<CareTeam?> NurseTeamAsync(string subject, CancellationToken cancellationToken)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var nurse = await _context.Nurses.AsNoTracking()
                .Where(n => n.User != null && n.User.KeycloakId == subject)
                .Select(n => new
                {
                    n.DepartmentId,
                    // Active from its first instant until just before its end (Q-140 5).
                    AssignedDepartmentId = n.Assignments
                        // Rule mutant accepted: operand removed `a.DepartmentId != null` : a nurse has at most one active assignment (Q-140 5), and a missing department is dropped again below
                        .Where(a => a.StartsAt <= now && now < a.EndsAt && a.DepartmentId != null)
                        .Select(a => a.DepartmentId)
                        .FirstOrDefault()
                })
                .FirstOrDefaultAsync(cancellationToken);
            if (nurse == null) return null;

            var departments = new[] { nurse.DepartmentId, nurse.AssignedDepartmentId }
                .Where(d => d.HasValue).Select(d => d!.Value).Distinct().ToArray();
            return departments.Length == 0 ? null : new CareTeam(null, departments);
        }
    }
}
