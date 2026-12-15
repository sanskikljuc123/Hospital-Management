namespace Domain.Entities
{
    /// <summary>
    /// Local profile of a Keycloak identity. Credentials and role assignments live in Keycloak;
    /// this row exists so domain data (doctors, patients, audit) can reference a user.
    /// </summary>
    public class User
    {
        public int Id { get; set; }
        /// <summary>The Keycloak subject ("sub" claim).</summary>
        public string KeycloakId { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        /// <summary>Most privileged realm role seen on the latest token.</summary>
        public string? Role { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; }
        public DateTime? LastLoginAt { get; set; }
        /// <summary>Keycloak session id of the last recorded login.</summary>
        public string? LastSessionId { get; set; }
        /// <summary>
        /// Set when an admin removes the account's patient link, cleared when an admin links a patient again. While set,
        /// the account is not linked to a patient automatically at sign-in (RISK_REGISTER Q-105, R-091).
        /// </summary>
        public bool PatientAutoLinkBlocked { get; set; }
        /// <summary>
        /// Set when an admin removes the account's nurse link, cleared when an admin links a nurse again. While set, the
        /// account is not linked to a nurse profile automatically at sign-in (Q-146 3, R-126).
        /// </summary>
        public bool NurseAutoLinkBlocked { get; set; }
        /// <summary>
        /// Set when an admin removes the account's doctor link, cleared when an admin links a doctor again. While set, the
        /// account is not linked to a doctor profile automatically at sign-in (Q-147 3, R-131).
        /// </summary>
        public bool DoctorAutoLinkBlocked { get; set; }
    }
}
