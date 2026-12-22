using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>
    /// Serializes changes to one medical record. Saving a draft, signing it and deleting it each check the record's
    /// status and revision first; without a lock, two such requests at the same moment both pass their check, so an
    /// edit could land after the signature (R-100) or overwrite another doctor's save (R-056). Each of them first
    /// locks the record's row (<c>SELECT … FOR UPDATE</c>); the second request waits until the first commits and then
    /// sees its result. The lock lasts until the request's transaction ends (<c>TransactionalWriteFilter</c>, D-8).
    /// Its PostgreSQL branch cannot run on the in-memory database of the unit tests and is covered by the API tests
    /// (<c>RowLockingTests</c>), which G9 and the nightly run mutate it against (RISK_REGISTER Q-143).
    /// </summary>
    public static class MedicalRecordLocking
    {
        public static async Task<MedicalRecord?> FindMedicalRecordForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.MedicalRecords.FindAsync(new object[] { id }, cancellationToken);

            // Not composed with further operators, so the locking clause stays at the top level of the query.
            var rows = await context.MedicalRecords
                .FromSqlInterpolated($"SELECT * FROM \"MedicalRecords\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }

        /// <summary>
        /// The same for a correction request: accepting, refusing and withdrawing each check that it is still open, so two
        /// decisions at the same moment are serialized and the second sees the first (Q-164, R-149).
        /// </summary>
        public static async Task<CorrectionRequest?> FindCorrectionRequestForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            if (!context.Database.IsRelational())
                return await context.CorrectionRequests.FindAsync(new object[] { id }, cancellationToken);

            var rows = await context.CorrectionRequests
                .FromSqlInterpolated($"SELECT * FROM \"CorrectionRequests\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            // The id is the key, so there is at most one row.
            // Stryker disable once Linq : equivalent; every caller first finds the request's record by its id (GetRecordIdAsync) and refuses an unknown one, and requests are never deleted, so the row is always there
            return rows.FirstOrDefault();
        }
    }
}
