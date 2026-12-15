using Data;
using Microsoft.EntityFrameworkCore;

namespace Services.Common
{
    /// <summary>
    /// Doctors and nurses form one HR register (Q-147 5): an email or an employee number belongs to at most one of them.
    /// The unique indexes see one table each; this check sees both. The 409 texts name no person and no value (R-017).
    /// </summary>
    public static class StaffRegister
    {
        public const string DuplicateEmail = "An employee with this email already exists.";
        public const string DuplicateEmployeeNumber = "An employee with this employee number already exists.";

        /// <summary>Trimmed and in lower case, as the account's email is compared at sign-in (Q-146 1, Q-147).</summary>
        public static string NormaliseEmail(string? email) => email!.Trim().ToLowerInvariant();

        /// <summary>
        /// The 409 text when another doctor or nurse already holds the email or the number; null when both are free. The
        /// profile being saved is left out by its own id in its own table only: a doctor and a nurse may share an id.
        /// </summary>
        public static async Task<string?> DuplicateAsync(ApplicationDbContext context, int? exceptDoctorId,
            int? exceptNurseId, string email, string number, CancellationToken cancellationToken)
        {
            if (await context.Doctors.AnyAsync(d => d.Id != exceptDoctorId && d.Email == email, cancellationToken)
                || await context.Nurses.AnyAsync(n => n.Id != exceptNurseId && n.Email == email, cancellationToken))
                return DuplicateEmail;
            if (await context.Doctors.AnyAsync(d => d.Id != exceptDoctorId && d.EmployeeNumber == number, cancellationToken)
                || await context.Nurses.AnyAsync(n => n.Id != exceptNurseId && n.EmployeeNumber == number, cancellationToken))
                return DuplicateEmployeeNumber;
            return null;
        }
    }
}
