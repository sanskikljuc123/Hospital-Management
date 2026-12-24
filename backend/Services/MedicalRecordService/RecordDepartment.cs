using Data;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Services.MedicalRecordService
{
    /// <summary>
    /// The department a nurse's rule asks for on an existing record, the same for a save, a delete and an addendum (R-144,
    /// R-159): the one stored on a stay's record when it was started, or the visit's.
    /// </summary>
    internal static class RecordDepartment
    {
        /// <summary>Whether the record's department is one of the nurse's; a record without a visit or a stay has none.</summary>
        public static async Task<bool> IsInDepartmentsOfAsync(this ApplicationDbContext context, MedicalRecord record,
            RecordEditor editor, CancellationToken cancellationToken)
        {
            var departmentId = record.AdmissionId != null
                ? record.StayDepartmentId
                : await context.Appointments.AsNoTracking()
                    .Where(a => a.Id == record.AppointmentId)
                    .Select(a => a.DepartmentId)
                    .FirstOrDefaultAsync(cancellationToken);
            return departmentId is { } department && editor.DepartmentIds.Contains(department);
        }
    }
}
