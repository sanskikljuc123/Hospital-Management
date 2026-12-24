namespace Domain.Entities
{
    /// <summary>
    /// A record is written as a draft and signed by the doctor of its appointment, or by the doctor named on a record of a
    /// stay (Q-179). A signed record never changes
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
        /// <summary>
        /// The visit the record documents. A new record has exactly one source, a visit or a stay (Q-131, Q-179); only records
        /// written before that rule have neither.
        /// </summary>
        public int? AppointmentId { get; set; }
        public Appointment? Appointment { get; set; }
        /// <summary>The stay the record was written on; null for a visit's record.</summary>
        public int? AdmissionId { get; set; }
        public Admission? Admission { get; set; }
        /// <summary>
        /// The patient's department when a stay's record was started: a nurse writes on it by this department, also after the
        /// patient moves (Q-179, R-159). Null for a visit's record, whose appointment names the department. Without a foreign
        /// key, like the stay's own (Q-140 3).
        /// </summary>
        public int? StayDepartmentId { get; set; }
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
        /// <summary>Corrections added after signing, oldest first; the signed content itself never changes (Q-163, R-146).</summary>
        public ICollection<MedicalRecordAddendum> Addenda { get; set; } = new List<MedicalRecordAddendum>();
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

    /// <summary>
    /// A correction of a signed record (Q-163): free text and the field it corrects, written by a doctor of the care team
    /// or, for vital signs and notes, a nurse of the visit's department. Never changed or deleted; a mistake in it is
    /// fixed by another addendum (R-146).
    /// </summary>
    public class MedicalRecordAddendum
    {
        public int Id { get; set; }
        public int MedicalRecordId { get; set; }
        public MedicalRecord? MedicalRecord { get; set; }
        /// <summary>The field it corrects, by the record's property name (<see cref="AddendumFields"/>).</summary>
        public string Field { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        /// <summary>The author is a doctor or a nurse, exactly one of them (CK_MedicalRecordAddenda_OneAuthor).</summary>
        public int? AuthorDoctorId { get; set; }
        public Doctor? AuthorDoctor { get; set; }
        public int? AuthorNurseId { get; set; }
        public Nurse? AuthorNurse { get; set; }
        public string? AuthorUserName { get; set; }
        public DateTime CreatedAt { get; set; }
        /// <summary>The patient's request this addendum answered, if any.</summary>
        public CorrectionRequest? CorrectionRequest { get; set; }
    }

    /// <summary>The fields an addendum can correct (Q-163); a nurse only <see cref="Nurse"/> (Q-159).</summary>
    public static class AddendumFields
    {
        public static readonly IReadOnlyList<string> Doctor = new[]
        {
            nameof(MedicalRecord.Diagnosis), nameof(MedicalRecord.Treatment), nameof(MedicalRecord.Notes),
            nameof(MedicalRecord.SystolicMmHg), nameof(MedicalRecord.DiastolicMmHg), nameof(MedicalRecord.PulseBpm),
            nameof(MedicalRecord.TemperatureC), nameof(MedicalRecord.SpO2Percent), nameof(MedicalRecord.WeightKg)
        };

        public static readonly IReadOnlyList<string> Nurse = Doctor
            .Where(f => f is not (nameof(MedicalRecord.Diagnosis) or nameof(MedicalRecord.Treatment))).ToArray();
    }

    /// <summary>The state of a patient's correction request (Q-164); every state but Open is final.</summary>
    public enum CorrectionRequestStatus
    {
        Open,
        Accepted,
        Refused,
        Withdrawn
    }

    /// <summary>
    /// A patient's request to correct one of their signed records (Q-133, Q-164). A doctor of the care team accepts it,
    /// writing the addendum that answers it, or refuses it with a reason; the patient may withdraw it while it is open.
    /// </summary>
    public class CorrectionRequest
    {
        public int Id { get; set; }
        public int MedicalRecordId { get; set; }
        public MedicalRecord? MedicalRecord { get; set; }
        /// <summary>The record's patient, kept on the request so a patient's requests are found without the record.</summary>
        public int PatientId { get; set; }
        public Patient? Patient { get; set; }
        public string Text { get; set; } = string.Empty;
        public CorrectionRequestStatus Status { get; set; } = CorrectionRequestStatus.Open;
        public DateTime CreatedAt { get; set; }
        /// <summary>The doctor who accepted or refused it; null while open and when withdrawn.</summary>
        public int? DecidedByDoctorId { get; set; }
        public Doctor? DecidedByDoctor { get; set; }
        /// <summary>When it was accepted, refused or withdrawn.</summary>
        public DateTime? DecidedAt { get; set; }
        /// <summary>Set exactly when refused (CK_CorrectionRequests_RefusedHasReason).</summary>
        public string? RefusalReason { get; set; }
        /// <summary>The addendum that answered it; set exactly when accepted (CK_CorrectionRequests_AcceptedHasAddendum).</summary>
        public int? AddendumId { get; set; }
        public MedicalRecordAddendum? Addendum { get; set; }
    }
}
