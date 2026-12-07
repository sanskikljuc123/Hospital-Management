using System.ComponentModel.DataAnnotations;
using Domain.Constants;

namespace Domain.Dtos
{
    /// <summary>Input for registering or updating a patient (RISK_REGISTER Q-094, Q-095).</summary>
    public class PatientCreationDto
    {
        /// <summary>Required; stored trimmed, at most 100 characters after trimming (the service checks).</summary>
        [Required]
        public string? FirstName { get; set; }
        /// <summary>Required; stored trimmed, at most 100 characters after trimming (the service checks).</summary>
        [Required]
        public string? LastName { get; set; }
        /// <summary>"YYYY-MM-DD"; not after today (UTC) and at most 130 years before it (the service checks).</summary>
        [Required]
        public DateOnly? DateOfBirth { get; set; }
        /// <summary>International form: + and 8 to 15 digits, e.g. +38761123456 (Q-016).</summary>
        [Required(ErrorMessage = PhoneNumber.Message), E164Phone, MaxLength(PhoneNumber.MaxLength)]
        public string? Phone { get; set; }
        /// <summary>Required, one patient per email; stored trimmed and in lower case (RISK_REGISTER Q-053).</summary>
        [Required, EmailAddress, MaxLength(254)]
        public string? Email { get; set; }
        [Range(1, int.MaxValue)]
        public int ServiceId { get; set; }
    }

    /// <summary>A patient as returned by the API. Account links and navigation data are never exposed.</summary>
    public class PatientDto
    {
        public int Id { get; set; }
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public DateOnly DateOfBirth { get; set; }
        public string Phone { get; set; } = "";
        public string? Email { get; set; }
        public int ServiceId { get; set; }
        public string? ServiceName { get; set; }
        /// <summary>When the patient was archived (UTC); null for an active patient (Q-095 C).</summary>
        public DateTime? ArchivedAt { get; set; }
    }
}
