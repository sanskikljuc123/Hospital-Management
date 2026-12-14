using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>
    /// Serializes a patient link and a change of the same patient's email (Q-085, R-008). Each checks what the other
    /// changes ("the emails match" / "the patient is not linked"); without a lock, two such requests at the same moment
    /// both pass their check and both save, leaving a linked patient whose email is not the account's. Both requests
    /// first lock the patient's row (<c>SELECT … FOR UPDATE</c>); the second waits until the first commits and then
    /// sees its result. The lock lasts until the request's transaction ends (<c>TransactionalWriteFilter</c>, D-8).
    /// Same pattern as <c>Services.Common.AppointmentLocking</c>. Its PostgreSQL branch cannot run on the in-memory
    /// database of the unit tests and is covered by the API tests, which G9 and the nightly run mutate it against
    /// (RISK_REGISTER Q-090, Q-143).
    /// </summary>
    public static class PatientLocking
    {
        public static async Task<Patient?> FindPatientForUpdateAsync(this ApplicationDbContext context, int id,
            CancellationToken cancellationToken)
        {
            // The in-memory provider used by unit tests has no row locks; it runs one request at a time anyway.
            if (!context.Database.IsRelational())
                return await context.Patients.FindAsync(new object[] { id }, cancellationToken);

            // Not composed with further operators, so the locking clause stays at the top level of the query.
            var rows = await context.Patients
                .FromSqlInterpolated($"SELECT * FROM \"Patients\" WHERE \"Id\" = {id} FOR UPDATE")
                .ToListAsync(cancellationToken);
            return rows.SingleOrDefault();
        }
    }
}
