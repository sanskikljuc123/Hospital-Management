using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>
    /// Locks the rows an admission decides on (<c>SELECT … FOR UPDATE</c>, R-160): the stay itself, so a discharge, a
    /// transfer, its correction and a cancellation at the same moment each see the one before, and its department, so a department is never deleted while a patient is
    /// being admitted, transferred or returned to it. The patient's row is locked by <see cref="PatientLocking"/>. Same pattern as there, tested on
    /// PostgreSQL by <c>RowLockingTests</c> and <c>AdmissionRaceTests</c>.
    /// </summary>
    public static class AdmissionLocking
    {
        public static async Task<Admission?> FindAdmissionForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.Admissions.FindAsync(new object[] { id }, cancellationToken);

            var rows = await context.Admissions
                .FromSqlInterpolated($"SELECT * FROM \"Admissions\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }

        public static async Task<Department?> FindDepartmentForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.Departments.FindAsync(new object[] { id }, cancellationToken);

            var rows = await context.Departments
                .FromSqlInterpolated($"SELECT * FROM \"Departments\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }
    }
}
