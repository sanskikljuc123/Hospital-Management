using System.ComponentModel.DataAnnotations;
using Domain.Entities;

namespace Domain.Dtos
{
    /// <summary>Body of POST /api/EmergencyAccess: whose records, and why (Q-171).</summary>
    public class EmergencyAccessCreateDto
    {
        [Required]
        public int? PatientId { get; set; }
        [Required]
        // A number that names no listed reason is refused, not stored (Q-171): the JSON converter accepts numbers.
        [EnumDataType(typeof(EmergencyAccessReason))]
        public EmergencyAccessReason? Reason { get; set; }
        /// <summary>Only with <see cref="EmergencyAccessReason.Other"/>: 10 to 200 characters other than spaces.</summary>
        [MaxLength(500)]
        public string? ReasonText { get; set; }
    }

    /// <summary>An emergency access the caller opened: from now until exactly 24 hours later (Q-170).</summary>
    public class EmergencyAccessGrantDto
    {
        public int Id { get; set; }
        public int PatientId { get; set; }
        public DateTime StartsAt { get; set; }
        public DateTime EndsAt { get; set; }
    }

    /// <summary>How the caller reaches a patient's records now.</summary>
    public enum PatientRecordAccess
    {
        /// <summary>The caller is in the patient's care team.</summary>
        CareTeam,
        /// <summary>The caller holds an active emergency access: read only, until <see cref="EmergencyAccessStatusDto.EndsAt"/>.</summary>
        Emergency,
        /// <summary>Neither: the records are not shown.</summary>
        None
    }

    /// <summary>The caller's own access to one patient's records; never someone else's (R-156).</summary>
    public class EmergencyAccessStatusDto
    {
        public PatientRecordAccess Access { get; set; }
        public int? GrantId { get; set; }
        public DateTime? EndsAt { get; set; }
    }

    /// <summary>Which read an emergency-access audit entry records.</summary>
    public enum EmergencyRead
    {
        List,
        Record,
        History,
        CorrectionRequests
    }
}
