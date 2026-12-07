using System.Text.Json.Serialization;

namespace Domain.Entities
{
    public class Patient
    {
        public int Id { get; set; }
        /// <summary>Required, trimmed, at most 100 characters (RISK_REGISTER Q-094, Q-095 G).</summary>
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        /// <summary>A date without time: never moved by a time zone (Q-094).</summary>
        public DateOnly DateOfBirth { get; set; }
        /// <summary>International text in E.164 form, e.g. +38761123456 (Q-016).</summary>
        public string Phone { get; set; } = "";
        public string? Email { get; set; }

        public int ServiceId { get; set; }

        public virtual Service? Service { get; set; }

        /// <summary>Linked login account, if the patient has one.</summary>
        public int? UserId { get; set; }
        [JsonIgnore]
        public virtual User? User { get; set; }

        /// <summary>
        /// When an administrator archived the patient (UTC); null for an active patient. Archiving replaces deletion:
        /// the patient's appointments and records stay (Q-094, ARCHITECTURE D-14).
        /// </summary>
        public DateTime? ArchivedAt { get; set; }
    }
}
