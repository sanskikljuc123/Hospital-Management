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
    /// It lives in the data layer, which G9 does not mutate, as <c>PatientLocking</c> does (RISK_REGISTER Q-090): its
    /// PostgreSQL branch cannot run on the in-memory database of the unit tests and is covered by the API tests.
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
    }
}
