using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>
    /// Locks one doctor's row (<c>SELECT … FOR UPDATE</c>), so a change of the doctor's email and the link of an account
    /// at sign-in or by an administrator never interleave: the second waits until the first commits and then sees it
    /// (Q-147, R-134). Same pattern as <see cref="NurseLocking"/>.
    /// </summary>
    public static class DoctorLocking
    {
        public static async Task<Doctor?> FindDoctorForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.Doctors.FindAsync(new object[] { id }, cancellationToken);

            var rows = await context.Doctors
                .FromSqlInterpolated($"SELECT * FROM \"Doctors\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }
    }
}
