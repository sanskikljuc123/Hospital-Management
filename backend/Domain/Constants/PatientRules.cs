namespace Domain.Constants
{
    /// <summary>
    /// The rules of the patient model and its archive (RISK_REGISTER Q-094, Q-095, Q-096) and the texts of their
    /// refusals. The texts say nothing about the patient's data (R-017).
    /// </summary>
    public static class PatientRules
    {
        /// <summary>First and last name, counted after trimming (Q-095 G).</summary>
        public const int MaxNameLength = 100;

        /// <summary>The oldest date of birth is this many years before today (Q-094).</summary>
        public const int MaxAgeYears = 130;

        /// <summary>The 409 detail for any change of an archived patient (Q-095 C, D, E, J).</summary>
        public const string Archived = "The patient is archived.";

        /// <summary>The 409 detail for archiving a patient with a future Scheduled or Confirmed appointment (Q-094).</summary>
        public const string FutureAppointments =
            "The patient has future appointments. Cancel them before archiving the patient.";

        /// <summary>The 409 detail for archiving a patient who is in the hospital (R-160).</summary>
        public const string OpenAdmission = "The patient has an open admission. Discharge the patient before archiving.";

        /// <summary>The 409 detail for restoring a patient who is not archived (Q-095 A).</summary>
        public const string NotArchived = "The patient is not archived.";
    }
}
