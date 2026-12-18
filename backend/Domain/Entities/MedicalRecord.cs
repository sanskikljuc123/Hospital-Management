namespace Domain.Entities
{
    /// <summary>
    /// A record is written as a draft and signed by the doctor of its appointment. A signed record never changes
    /// and is never deleted (RISK_REGISTER R-100, Q-131).
    /// </summary>
    public enum MedicalRecordStatus
    {
        Draft,
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "Signed means signed by a doctor, not a signed number; it is the status the API, the UI and the stored rows use")]
        Signed
    }

    public class MedicalRecord
    {
        public int Id { get; set; }
        public int PatientId { get; set; }
        public Patient? Patient { get; set; }
        public int DoctorId { get; set; }
        public Doctor? Doctor { get; set; }
        /// <summary>Required for every new record (Q-131); null only on records written before that rule.</summary>
        public int? AppointmentId { get; set; }
        public Appointment? Appointment { get; set; }
        /// <summary>Required to sign; a draft may have none yet.</summary>
        public string? Diagnosis { get; set; }
        public string? Treatment { get; set; }
        public string? Notes { get; set; }
        /// <summary>Vital signs, each optional (Q-160); written by the nurse or the doctor while the record is a draft.</summary>
        public int? SystolicMmHg { get; set; }
        public int? DiastolicMmHg { get; set; }
        public int? PulseBpm { get; set; }
        public decimal? TemperatureC { get; set; }
        public int? SpO2Percent { get; set; }
        public decimal? WeightKg { get; set; }
        public MedicalRecordStatus Status { get; set; } = MedicalRecordStatus.Draft;
        /// <summary>The doctor who signed the record; null while it is a draft.</summary>
        public int? SignedByDoctorId { get; set; }
        public Doctor? SignedByDoctor { get; set; }
        public DateTime? SignedAt { get; set; }
        /// <summary>
        /// Set when the author deletes the draft. The record is then hidden everywhere, but kept with its history
        /// for staff (Q-135, R-105). A signed record is never deleted.
        /// </summary>
        public DateTime? DeletedAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        /// <summary>
        /// The doctor or the nurse who made the latest change, exactly one of them; both null until the record is first
        /// edited (Q-162).
        /// </summary>
        public int? LastEditedByDoctorId { get; set; }
        public Doctor? LastEditedByDoctor { get; set; }
        public int? LastEditedByNurseId { get; set; }
        public Nurse? LastEditedByNurse { get; set; }
        public ICollection<MedicalRecordRevision> Revisions { get; set; } = new List<MedicalRecordRevision>();
    }

    /// <summary>
    /// One version of a medical record's clinical content. Revision 1 is the record as created;
    /// every edit that changes something adds the next revision. Revisions are never changed or deleted.
    /// </summary>
    public class MedicalRecordRevision
    {
        public long Id { get; set; }
        public int MedicalRecordId { get; set; }
        public MedicalRecord? MedicalRecord { get; set; }
        public int Revision { get; set; }
        public string? Diagnosis { get; set; }
        public string? Treatment { get; set; }
        public string? Notes { get; set; }
        public int? SystolicMmHg { get; set; }
        public int? DiastolicMmHg { get; set; }
        public int? PulseBpm { get; set; }
        public decimal? TemperatureC { get; set; }
        public int? SpO2Percent { get; set; }
        public decimal? WeightKg { get; set; }
        /// <summary>Comma-separated field names changed from the previous revision; empty for revision 1.</summary>
        public string ChangedFields { get; set; } = string.Empty;
        /// <summary>The editor is a doctor or a nurse, exactly one of them (Q-162, CK_MedicalRecordRevisions_OneEditor).</summary>
        public int? EditedByDoctorId { get; set; }
        public Doctor? EditedByDoctor { get; set; }
        public int? EditedByNurseId { get; set; }
        public Nurse? EditedByNurse { get; set; }
        /// <summary>Keycloak user name of the caller at the time of the change.</summary>
        public string? EditedByUserName { get; set; }
        public DateTime EditedAt { get; set; }
    }
}
