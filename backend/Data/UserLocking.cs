using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>
    /// Locks one user's row (<c>SELECT … FOR UPDATE</c>), so the first requests of one sign-in, which the browser sends
    /// together, are handled one after another: the second waits until the first commits and then sees that the session
    /// is already recorded (R-164). Same pattern as <see cref="PatientLocking"/>; its PostgreSQL branch is covered by the
    /// API tests.
    /// </summary>
    public static class UserLocking
    {
        /// <summary>
        /// Call it before the context tracks this user: a user it already tracks keeps the values read before the lock,
        /// so a later caller must read what it needs again.
        /// </summary>
        public static async Task<User?> FindUserForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.Users.FindAsync(new object[] { id }, cancellationToken);

            // Not composed with further operators, so the locking clause stays at the top level of the query.
            var rows = await context.Users
                .FromSqlInterpolated($"SELECT * FROM \"Users\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }

        /// <summary>
        /// Holds back a change of this user's row until the transaction ends, such as a deactivation (R-174), but not other
        /// holders: bookings with one doctor do not wait for each other. Read what is needed after it.
        /// </summary>
        public static async Task LockUserForShareAsync(this ApplicationDbContext context, int id, CancellationToken cancellationToken)
        {
            if (!context.Database.IsRelational()) return;
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Users\" WHERE \"Id\" = {id} FOR SHARE", cancellationToken);
        }
    }
}
