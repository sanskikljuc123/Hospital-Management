using System.ComponentModel.DataAnnotations;
using Domain.Entities;

namespace Domain.Dtos
{
    /// <summary>Body of POST /api/Admission: who is admitted, where, under which doctor and since when (Q-177, Q-180).</summary>
    public class AdmissionCreateDto
    {
        [Required]
        public int? PatientId { get; set; }
        [Required]
        public int? DepartmentId { get; set; }
        [Required]
        public int? ResponsibleDoctorId { get; set; }
        [Required]
        // A number that names no listed type is refused, not stored (Q-181): the JSON converter accepts numbers.
        [EnumDataType(typeof(AdmissionType))]
        public AdmissionType? Type { get; set; }
        /// <summary>When the patient arrived, at most 24 hours ago; now when it is left out.</summary>
        public DateTime? AdmittedAt { get; set; }
    }

    /// <summary>Body of POST /api/Admission/{id}/discharge.</summary>
    public class AdmissionDischargeDto
    {
        /// <summary>When the patient left, after the admission and not in the future; now when it is left out.</summary>
        public DateTime? DischargedAt { get; set; }
    }

    /// <summary>Body of POST /api/Admission/{id}/transfer: where the patient moves, under which doctor and since when (Q-178, Q-188).</summary>
    public class AdmissionTransferDto
    {
        [Required]
        public int? DepartmentId { get; set; }
        /// <summary>A doctor of the new department.</summary>
        [Required]
        public int? ResponsibleDoctorId { get; set; }
        /// <summary>When the patient moved, at most 24 hours ago and after the admission, the last transfer or change of doctor and the last record of the stay; now when it is left out. On a discharged stay it is required and lies after the admission and the last transfer and before the discharge (Q-209 … Q-211).</summary>
        public DateTime? TransferredAt { get; set; }
    }

    /// <summary>Body of POST /api/Admission/{id}/responsible-doctor: another doctor of the same department (Q-187).</summary>
    public class AdmissionResponsibleDoctorDto
    {
        [Required]
        public int? ResponsibleDoctorId { get; set; }
    }

    /// <summary>Admin correction of a discharge entered by mistake (POST /api/Admission/{id}/correct-discharge, Q-180).</summary>
    public class AdmissionDischargeCorrectionDto
    {
        /// <summary>Why the discharge was wrong, without clinical content; stored in the audit log only (Q-185).</summary>
        [Required, MinLength(10), MaxLength(500)]
        public string Reason { get; set; } = string.Empty;
    }

    /// <summary>Admin correction of a transfer to the wrong department (POST /api/Admission/{id}/correct-transfer, Q-196).</summary>
    public class AdmissionTransferCorrectionDto
    {
        /// <summary>The wrong department, where the patient is now.</summary>
        [Required]
        public int? DepartmentId { get; set; }
        /// <summary>Why the transfer was wrong, without clinical content; stored in the audit log only.</summary>
        [Required, MinLength(10), MaxLength(500)]
        public string Reason { get; set; } = string.Empty;
    }

    /// <summary>A stay as staff and its patient see it: no clinical content, and no name of who admitted (Q-181).</summary>
    public class AdmissionDto
    {
        public int Id { get; set; }
        public int PatientId { get; set; }
        public string? PatientName { get; set; }
        public int DepartmentId { get; set; }
        public int ResponsibleDoctorId { get; set; }
        public string? ResponsibleDoctorName { get; set; }
        public AdmissionType Type { get; set; }
        public AdmissionStatus Status { get; set; }
        public DateTime AdmittedAt { get; set; }
        public DateTime? DischargedAt { get; set; }
        /// <summary>Whether the caller admitted this patient; says nothing about anyone else, and is false for a patient (Q-205).</summary>
        public bool AdmittedByMe { get; set; }
        /// <summary>The moves between departments, the earliest first; <see cref="DepartmentId"/> is where the last one led (Q-178).</summary>
        public IReadOnlyList<AdmissionTransferredDto> Transfers { get; set; } = Array.Empty<AdmissionTransferredDto>();
    }

    /// <summary>One move of a stay to another department.</summary>
    public class AdmissionTransferredDto
    {
        public int FromDepartmentId { get; set; }
        public int ToDepartmentId { get; set; }
        public DateTime TransferredAt { get; set; }
    }
}
