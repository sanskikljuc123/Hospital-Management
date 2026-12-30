using Domain.Dtos;
using Services.Common;

namespace Services.AppointmentService
{
    public interface IAppointmentService
    {
        /// <summary>The appointments that pass every given filter, oldest first; <paramref name="open"/> keeps only those nobody closed (R-050),
        /// <paramref name="doctorInactive"/> only those of a doctor whose account is deactivated (R-055).</summary>
        Task<IReadOnlyList<AppointmentDto>> GetAllAsync(int? patientId = null, int? doctorId = null,
            DateTime? from = null, DateTime? to = null, bool open = false, bool doctorInactive = false,
            CancellationToken cancellationToken = default);
        Task<AppointmentDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
        Task<ServiceResult<AppointmentDto>> CreateAsync(AppointmentCreateDto dto, CancellationToken cancellationToken = default);
        Task<ServiceResult<AppointmentDto>> UpdateAsync(int id, AppointmentUpdateDto dto, CancellationToken cancellationToken = default);
        Task<ServiceResult<AppointmentDto>> CancelAsync(int id, CancellationToken cancellationToken = default);
        /// <summary>
        /// Corrects a final status set by mistake: NoShow ⇄ Completed, or Cancelled → Scheduled while the
        /// appointment has not started and the doctor is still free. The reason is audited.
        /// </summary>
        Task<ServiceResult<AppointmentDto>> CorrectStatusAsync(int id, AppointmentStatusCorrectionDto dto, CancellationToken cancellationToken = default);
        /// <summary>Deletes an appointment that is not completed and that no medical record refers to; 409 otherwise (Q-134, Q-215).</summary>
        Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken = default);
    }
}
