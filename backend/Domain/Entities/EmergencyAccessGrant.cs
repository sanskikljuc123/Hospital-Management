using System.Text.Json.Serialization;

namespace Domain.Entities
{
    /// <summary>Why a doctor or nurse outside the care team opens a patient's records (Q-171).</summary>
    public enum EmergencyAccessReason
    {
        PatientInEmergencyDepartment,
        PatientUnconscious,
        UrgentConsultation,
        /// <summary>Needs a description of 10 to 200 characters other than spaces (Q-171).</summary>
        Other
    }

    /// <summary>
    /// Emergency access ("break the glass", Q-170 … Q-173): a linked doctor or nurse outside a patient's care team reads
    /// that patient's records for exactly 24 hours, read only, with a reason. It counts from <see cref="StartsAt"/> until
    /// just before <see cref="EndsAt"/>; ending it early moves <see cref="EndsAt"/> to that moment. Rows are kept after
    /// the end, so the history stays; there is no extension, a new access needs a new reason. After
    /// an administrator ended it, the same person waits 24 hours for a new one to the same patient (Q-215).
    /// </summary>
    public class EmergencyAccessGrant
    {
        public int Id { get; set; }
        /// <summary>The holder's login account; only the holder reads with this access.</summary>
        public int HolderUserId { get; set; }
        [JsonIgnore]
        public virtual User? Holder { get; set; }
        /// <summary>The holder's doctor profile; exactly one of <see cref="DoctorId"/> and <see cref="NurseId"/> is set.</summary>
        public int? DoctorId { get; set; }
        [JsonIgnore]
        public virtual Doctor? Doctor { get; set; }
        public int? NurseId { get; set; }
        [JsonIgnore]
        public virtual Nurse? Nurse { get; set; }
        public int PatientId { get; set; }
        [JsonIgnore]
        public virtual Patient? Patient { get; set; }
        public EmergencyAccessReason Reason { get; set; }
        /// <summary>The description given with <see cref="EmergencyAccessReason.Other"/>; null for a listed reason.</summary>
        public string? ReasonText { get; set; }
        public DateTime StartsAt { get; set; }
        public DateTime EndsAt { get; set; }
        /// <summary>When the holder or an administrator ended the access before its 24 hours.</summary>
        public DateTime? EndedEarlyAt { get; set; }
        /// <summary>Keycloak subject of whoever ended it early.</summary>
        public string? EndedBy { get; set; }
    }
}
