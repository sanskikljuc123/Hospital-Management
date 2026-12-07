using Domain.Dtos;
using Services.Common;

namespace Services.PatientService
{
    public interface IPatientService
    {
        /// <summary>
        /// Active patients, or with <paramref name="archived"/> only archived ones (Admin only, otherwise Denied); by
        /// last name, then first name.
        /// </summary>
        Task<ServiceResult<IReadOnlyList<PatientDto>>> GetAllAsync(bool archived = false, CancellationToken cancellationToken = default);
        Task<PatientDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
        Task<ServiceResult<PatientDto>> CreateAsync(PatientCreationDto dto, CancellationToken cancellationToken = default);
        Task<ServiceResult<PatientDto>> UpdateAsync(int id, PatientCreationDto dto, CancellationToken cancellationToken = default);
        /// <summary>
        /// Archives the patient instead of deleting them (Q-094): NotFound for a missing or archived patient, Conflict
        /// while a future Scheduled or Confirmed appointment exists.
        /// </summary>
        Task<ServiceResult<PatientDto>> ArchiveAsync(int id, CancellationToken cancellationToken = default);
        /// <summary>Restores an archived patient (Q-095 A): NotFound for a missing patient, Conflict for an active one.</summary>
        Task<ServiceResult<PatientDto>> RestoreAsync(int id, CancellationToken cancellationToken = default);
    }
}
