namespace Domain.Entities
{
    /// <summary>Why a patient was admitted: a fixed list without clinical content, so every staff member may see it (Q-181).</summary>
    public enum AdmissionType
    {
        Planned,
        Emergency,
        FromAnotherHospital
    }

    /// <summary>
    /// The state of a stay. A planned arrival is an appointment, not a state here. Cancelled is final; an administrator
    /// may reopen a mistaken discharge (Q-180).
    /// </summary>
    public enum AdmissionStatus
    {
        Admitted,
        Discharged,
        Cancelled
    }

    /// <summary>
    /// A patient's stay in a hospital department (Q-177 … Q-185). A patient has at most one open stay, and two stays never
    /// cover the same time unless one was cancelled (Q-182). Rows are never deleted.
    /// </summary>
    public class Admission
    {
        public int Id { get; set; }
        public int PatientId { get; set; }
        public Patient? Patient { get; set; }
        /// <summary>
        /// The department the patient lies in. It stays when the responsible doctor moves to another department. No foreign
        /// key, as for an appointment (Q-140 3): a closed stay keeps the number of a deleted department.
        /// </summary>
        public int DepartmentId { get; set; }
        public int ResponsibleDoctorId { get; set; }
        public Doctor? ResponsibleDoctor { get; set; }
        public AdmissionType Type { get; set; }
        public AdmissionStatus Status { get; set; } = AdmissionStatus.Admitted;
        public DateTime AdmittedAt { get; set; }
        /// <summary>Set exactly while the stay is discharged (CK_Admissions_DischargedHasTime).</summary>
        public DateTime? DischargedAt { get; set; }
        /// <summary>Who admitted the patient: a doctor or a nurse, exactly one of them (CK_Admissions_OneAdmitter).</summary>
        public int? AdmittedByDoctorId { get; set; }
        public Doctor? AdmittedByDoctor { get; set; }
        public int? AdmittedByNurseId { get; set; }
        public Nurse? AdmittedByNurse { get; set; }
        /// <summary>When the admission was entered; <see cref="AdmittedAt"/> may be up to 24 hours earlier (Q-180).</summary>
        public DateTime CreatedAt { get; set; }
        /// <summary>The medical records written on the stay, deleted drafts included (Q-179).</summary>
        public ICollection<MedicalRecord> Records { get; set; } = new List<MedicalRecord>();
    }
}
