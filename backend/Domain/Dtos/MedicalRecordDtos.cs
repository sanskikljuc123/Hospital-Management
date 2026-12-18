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

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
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
        /// <summary>Every new record documents a visit (Q-131).</summary>
        [Required]
        public int? AppointmentId { get; set; }
        /// <summary>Optional while the record is a draft; required to sign it.</summary>
        [MaxLength(2000)]
        public string? Diagnosis { get; set; }
        [MaxLength(4000)]
        public string? Treatment { get; set; }
        [MaxLength(4000)]
        public string? Notes { get; set; }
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
        public int? AppointmentId { get; set; }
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
}
