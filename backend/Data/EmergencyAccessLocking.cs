using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>
    /// Locks one emergency access (<c>SELECT … FOR UPDATE</c>), so the holder and an administrator ending it at the same
    /// moment never both end it: the second waits, then sees it ended (Q-173). Same pattern as <see cref="NurseLocking"/>.
    /// </summary>
    public static class EmergencyAccessLocking
    {
        public static async Task<EmergencyAccessGrant?> FindEmergencyAccessForUpdateAsync(this ApplicationDbContext context,
            int id, CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.EmergencyAccessGrants.FindAsync(new object[] { id }, cancellationToken);

            var rows = await context.EmergencyAccessGrants
                .FromSqlInterpolated($"SELECT * FROM \"EmergencyAccessGrants\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }
    }
}
