using System.ComponentModel.DataAnnotations;
using Domain.Entities;

namespace Domain.Dtos
{
    /// <summary>
    /// The vital signs a draft carries, each optional (Q-160): blood pressure in mmHg (both values or neither, the
    /// diastolic below the systolic), pulse in beats per minute, temperature in °C and weight in kg with one decimal,
    /// SpO2 in %. A value outside its range or with a second decimal is refused at its field (R-143).
    /// </summary>
    public abstract class MedicalRecordVitalsDto : IValidatableObject
    {
        [Range(50, 300)]
        public int? SystolicMmHg { get; set; }
        [Range(20, 200)]
        public int? DiastolicMmHg { get; set; }
        [Range(20, 300)]
        public int? PulseBpm { get; set; }
        [Range(30.0, 45.0)]
        public decimal? TemperatureC { get; set; }
        [Range(50, 100)]
        public int? SpO2Percent { get; set; }
        [Range(0.2, 500.0)]
        public decimal? WeightKg { get; set; }

        public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (SystolicMmHg.HasValue != DiastolicMmHg.HasValue)
                yield return new ValidationResult("Blood pressure needs both the systolic and the diastolic value",
                    new[] { SystolicMmHg.HasValue ? nameof(DiastolicMmHg) : nameof(SystolicMmHg) });
            else if (SystolicMmHg is { } systolic && DiastolicMmHg is { } diastolic && diastolic >= systolic)
                yield return new ValidationResult("The diastolic value must be below the systolic value",
                    new[] { nameof(DiastolicMmHg) });
            if (!HasAtMostOneDecimal(TemperatureC))
                yield return new ValidationResult("The temperature can have at most one decimal", new[] { nameof(TemperatureC) });
            if (!HasAtMostOneDecimal(WeightKg))
                yield return new ValidationResult("The weight can have at most one decimal", new[] { nameof(WeightKg) });
        }

        private static bool HasAtMostOneDecimal(decimal? value) =>
            value is not { } v || decimal.Round(v, 1) == v;
    }

    public class MedicalRecordCreateDto : MedicalRecordVitalsDto
    {
        [Range(1, int.MaxValue)]
        public int PatientId { get; set; }
        // No DoctorId: the author is always the doctor linked to the caller's account.
        /// <summary>The visit the record documents. Exactly one of this and <see cref="AdmissionId"/> is sent (Q-131, Q-179).</summary>
        public int? AppointmentId { get; set; }
        /// <summary>The stay the record is written on.</summary>
        public int? AdmissionId { get; set; }
        /// <summary>Optional while the record is a draft; required to sign it.</summary>
        [MaxLength(2000)]
        public string? Diagnosis { get; set; }
        [MaxLength(4000)]
        public string? Treatment { get; set; }
        [MaxLength(4000)]
        public string? Notes { get; set; }

        public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            foreach (var error in base.Validate(validationContext)) yield return error;
            if (AppointmentId.HasValue == AdmissionId.HasValue)
                yield return new ValidationResult("A medical record needs exactly one source: an appointment or an admission",
                    new[] { nameof(AppointmentId), nameof(AdmissionId) });
        }
    }

    public class MedicalRecordUpdateDto : MedicalRecordVitalsDto
    {
        /// <summary>
        /// The revision the editor saw. A draft saved by someone else in the meantime has a newer one, and the save
        /// is refused with 409 (R-056).
        /// </summary>
        [Required]
        public int? Revision { get; set; }
        [MaxLength(2000)]
        public string? Diagnosis { get; set; }
        [MaxLength(4000)]
        public string? Treatment { get; set; }
        [MaxLength(4000)]
        public string? Notes { get; set; }
    }

    /// <summary>Body of POST /api/MedicalRecord/{id}/sign: the doctor signs the revision they saw (Q-136).</summary>
    public class MedicalRecordSignDto
    {
        [Required]
        public int? Revision { get; set; }
    }

    public class MedicalRecordDto
    {
        public int Id { get; set; }
        public int PatientId { get; set; }
        public string? PatientName { get; set; }
        public int DoctorId { get; set; }
        public string? DoctorName { get; set; }
        /// <summary>The visit or the stay the record documents: one of the two, neither on the oldest records.</summary>
        public int? AppointmentId { get; set; }
        public int? AdmissionId { get; set; }
        public string? Diagnosis { get; set; }
        public string? Treatment { get; set; }
        public string? Notes { get; set; }
        public int? SystolicMmHg { get; set; }
        public int? DiastolicMmHg { get; set; }
        public int? PulseBpm { get; set; }
        public decimal? TemperatureC { get; set; }
        public int? SpO2Percent { get; set; }
        public decimal? WeightKg { get; set; }
        public MedicalRecordStatus Status { get; set; }
        public int? SignedByDoctorId { get; set; }
        public string? SignedByDoctorName { get; set; }
        public DateTime? SignedAt { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public int? LastEditedByDoctorId { get; set; }
        public string? LastEditedByDoctorName { get; set; }
        /// <summary>Set when a nurse made the latest change (Q-162); never given to a patient (Q-161).</summary>
        public int? LastEditedByNurseId { get; set; }
        /// <summary>The latest editor's name and role, "Doctor" or "Nurse"; null until the first edit, and for a patient when a nurse edited last.</summary>
        public string? LastEditedByName { get; set; }
        public string? LastEditedByRole { get; set; }
        /// <summary>Number of the current version; 1 means never edited.</summary>
        public int Revision { get; set; }
        /// <summary>Corrections added after signing, oldest first (Q-163); empty for a draft.</summary>
        public IReadOnlyList<MedicalRecordAddendumDto> Addenda { get; set; } = Array.Empty<MedicalRecordAddendumDto>();
    }

    /// <summary>One version of a medical record, as returned by GET /api/MedicalRecord/{id}/history.</summary>
    public class MedicalRecordRevisionDto
    {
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
        public IReadOnlyList<string> ChangedFields { get; set; } = Array.Empty<string>();
        /// <summary>The doctor or the nurse who made this version, exactly one of them (Q-162).</summary>
        public int? EditedByDoctorId { get; set; }
        public string? EditedByDoctorName { get; set; }
        public int? EditedByNurseId { get; set; }
        /// <summary>The editor's name and role, "Doctor" or "Nurse".</summary>
        public string? EditedByName { get; set; }
        public string? EditedByRole { get; set; }
        public string? EditedByUserName { get; set; }
        public DateTime EditedAt { get; set; }
    }

    /// <summary>
    /// Body of POST /api/MedicalRecord/{id}/addenda, and of accepting a correction request: the field the addendum
    /// corrects (a record field name, Q-163) and its text. The author comes from the caller's account.
    /// </summary>
    public class MedicalRecordAddendumCreateDto
    {
        [Required]
        [MaxLength(50)]
        public string? Field { get; set; }
        [Required]
        [MaxLength(2000)]
        public string? Text { get; set; }
    }

    /// <summary>One addendum of a signed record. For a patient a nurse is shown by role only (Q-165).</summary>
    public class MedicalRecordAddendumDto
    {
        public int Id { get; set; }
        public string Field { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public int? AuthorDoctorId { get; set; }
        public int? AuthorNurseId { get; set; }
        /// <summary>The author's name; null for a patient when the author is a nurse.</summary>
        public string? AuthorName { get; set; }
        /// <summary>"Doctor" or "Nurse".</summary>
        public string AuthorRole { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        /// <summary>The correction request this addendum answered, if any.</summary>
        public int? CorrectionRequestId { get; set; }
    }

    /// <summary>Body of POST /api/MedicalRecord/{id}/correction-requests: what the patient asks to correct.</summary>
    public class CorrectionRequestCreateDto
    {
        [Required]
        [MaxLength(2000)]
        public string? Text { get; set; }
    }

    /// <summary>Body of POST /api/MedicalRecord/correction-requests/{id}/refuse: the reason the patient will read (Q-133).</summary>
    public class CorrectionRequestRefuseDto
    {
        [Required]
        [MaxLength(2000)]
        public string? Reason { get; set; }
    }

    /// <summary>A patient's correction request with its outcome (Q-164, Q-165).</summary>
    public class CorrectionRequestDto
    {
        public int Id { get; set; }
        public int MedicalRecordId { get; set; }
        public int PatientId { get; set; }
        public string? PatientName { get; set; }
        public string Text { get; set; } = string.Empty;
        public CorrectionRequestStatus Status { get; set; }
        public DateTime CreatedAt { get; set; }
        /// <summary>The doctor who signed the record, shown as responsible for the answer (Q-164).</summary>
        public string? ResponsibleDoctorName { get; set; }
        public int? DecidedByDoctorId { get; set; }
        public string? DecidedByDoctorName { get; set; }
        public DateTime? DecidedAt { get; set; }
        /// <summary>The reason given with a refusal, word for word.</summary>
        public string? RefusalReason { get; set; }
        /// <summary>The addendum that answered an accepted request: its id, field and text; null otherwise.</summary>
        public int? AddendumId { get; set; }
        public string? AddendumField { get; set; }
        public string? AddendumText { get; set; }
    }
}
