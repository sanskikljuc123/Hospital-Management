using Domain.Constants;
using Microsoft.AspNetCore.Authorization;

namespace api.Auth
{
    public static class Policies
    {
        /// <summary>Administration: master data, user management, audit trail.</summary>
        public const string AdminOnly = nameof(AdminOnly);
        /// <summary>Anyone working in the hospital: Admin, Doctor, Nurse.</summary>
        public const string Staff = nameof(Staff);
        /// <summary>
        /// People who register and edit patients: Admin, Nurse (BUSINESS_FLOWS F-02). A doctor reads patients but does
        /// not write them (RISK_REGISTER Q-017, R-069).
        /// </summary>
        public const string PatientRegistration = nameof(PatientRegistration);
        /// <summary>People allowed to read clinical content: Doctor, Nurse.</summary>
        public const string ClinicalStaff = nameof(ClinicalStaff);
        /// <summary>People allowed to write clinical content: Doctor.</summary>
        public const string DoctorOnly = nameof(DoctorOnly);
        /// <summary>A patient acting on their own data: asking for a correction of a record, withdrawing it (Q-164).</summary>
        public const string PatientOnly = nameof(PatientOnly);
        /// <summary>Correction requests: a doctor answers them, a patient sends them (Q-164, Q-167).</summary>
        public const string DoctorOrPatient = nameof(DoctorOrPatient);

        public static void Configure(AuthorizationOptions options)
        {
            // A valid token alone is not enough: the caller must hold one of the hospital roles.
            // DefaultPolicy applies to every bare [Authorize]; FallbackPolicy to endpoints without any
            // authorization attribute. Only [AllowAnonymous] endpoints (/health, /alive) opt out.
            var hospitalUser = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireRole(Roles.All)
                .Build();
            options.DefaultPolicy = hospitalUser;
            options.FallbackPolicy = hospitalUser;

            options.AddPolicy(AdminOnly, p => p.RequireRole(Roles.Admin));
            options.AddPolicy(Staff, p => p.RequireRole(Roles.Admin, Roles.Doctor, Roles.Nurse));
            options.AddPolicy(PatientRegistration, p => p.RequireRole(Roles.Admin, Roles.Nurse));
            options.AddPolicy(ClinicalStaff, p => p.RequireRole(Roles.Doctor, Roles.Nurse));
            options.AddPolicy(DoctorOnly, p => p.RequireRole(Roles.Doctor));
            options.AddPolicy(PatientOnly, p => p.RequireRole(Roles.Patient));
            options.AddPolicy(DoctorOrPatient, p => p.RequireRole(Roles.Doctor, Roles.Patient));
        }
    }
}
