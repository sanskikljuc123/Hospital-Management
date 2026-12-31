using System.Linq.Expressions;
using Domain.Entities;

namespace Services.CareTeamService
{
    /// <summary>
    /// The caller's place in care teams (Q-139, Q-140, Q-177): a doctor by their own appointments and the stays they are
    /// or were responsible for or wrote a record on, and doctors and nurses by the departments they work in. A patient is in the team when one of their
    /// counting appointments or stays matches either (<see cref="CareTeamPatients"/>).
    /// </summary>
    /// <param name="DoctorId">The caller's doctor profile; null for a nurse.</param>
    /// <param name="DepartmentIds">The caller's departments: a doctor's own, a nurse's own and her active assignment's.</param>
    public sealed record CareTeam(int? DoctorId, IReadOnlyList<int> DepartmentIds)
    {
        /// <summary>Equal when the doctor and the departments, in order, are equal (a record compares lists by reference).</summary>
        public bool Equals(CareTeam? other) =>
            other is not null && DoctorId == other.DoctorId && DepartmentIds.SequenceEqual(other.DepartmentIds);

        public override int GetHashCode() => HashCode.Combine(DoctorId, DepartmentIds.Count);

        /// <summary>
        /// The appointments that put their patient in this team: booked, confirmed or completed (Q-140 1), with the
        /// caller as doctor or in one of the caller's departments, the department stored on the appointment (Q-140 3).
        /// Cancelled and missed appointments never count, whenever they were.
        /// </summary>
        public Expression<Func<Appointment, bool>> CountingAppointments()
        {
            var doctorId = DoctorId;
            var departmentIds = DepartmentIds.ToArray();
            return a => (a.Status == AppointmentStatus.Scheduled
                    || a.Status == AppointmentStatus.Confirmed
                    || a.Status == AppointmentStatus.Completed)
                // Rule mutant accepted: operand removed `doctorId != null` : an appointment always has a doctor, so without a doctor profile nothing equals null
                && ((doctorId != null && a.DoctorId == doctorId)
                    || (a.DepartmentId != null && departmentIds.Contains(a.DepartmentId.Value)));
        }

        /// <summary>
        /// The stays that put their patient in this team: open or discharged, now or before a transfer in one of the caller's
        /// departments (Q-177, Q-178), or with the caller as the responsible doctor, also a former one, or the doctor of a
        /// record on it, also after they changed department (Q-186); a deleted draft gives no access (Q-194). A cancelled stay never counts,
        /// nor a transfer an administrator corrected (Q-196).
        /// </summary>
        public Expression<Func<Admission, bool>> CountingAdmissions()
        {
            var doctorId = DoctorId;
            var departmentIds = DepartmentIds.ToArray();
            return a => a.Status != AdmissionStatus.Cancelled
                && (a.ResponsibleDoctorId == doctorId
                    || a.Records.Any(r => r.DoctorId == doctorId && r.DeletedAt == null)
                    || a.Changes.Any(c => c.CorrectedAt == null && (c.FromDoctorId == doctorId || departmentIds.Contains(c.FromDepartmentId)))
                    || departmentIds.Contains(a.DepartmentId));
        }
    }
}
