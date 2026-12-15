using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>
    /// Serializes changes to one nurse's assignments (Q-140 5, R-109): two assignments made at the same moment would
    /// both see "no active assignment" and both be saved. Each request first locks the nurse's row
    /// (<c>SELECT … FOR UPDATE</c>); the second waits until the first commits and then sees its assignment. Same pattern
    /// as <see cref="PatientLocking"/>, tested on PostgreSQL by <c>RowLockingTests</c> (RISK_REGISTER Q-090, Q-143).
    /// </summary>
    public static class NurseLocking
    {
        public static async Task<Nurse?> FindNurseForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.Nurses.FindAsync(new object[] { id }, cancellationToken);

            var rows = await context.Nurses
                .FromSqlInterpolated($"SELECT * FROM \"Nurses\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }
    }
}
