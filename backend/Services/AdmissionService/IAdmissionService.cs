using Domain.Dtos;
using Services.Common;

namespace Services.AdmissionService
{
    /// <summary>
    /// Stays of patients in the hospital (F-22): admit, transfer, change the responsible doctor, discharge, cancel a mistaken admission, reopen a mistaken discharge.
    /// Who may call which action by role is decided by the controller, which patient's stays a caller reads by the patient
    /// access policy; this service decides the caller's department and the state of the stay.
    /// </summary>
    public interface IAdmissionService
    {
        /// <summary>
        /// The stays, latest admission first; of one patient when <paramref name="patientId"/> is given. Cancelled ones only
        /// when <paramref name="includeCancelled"/>: a patient never sees a mistaken admission (Q-181).
        /// </summary>
        Task<IReadOnlyList<AdmissionDto>> GetAllAsync(int? patientId, bool includeCancelled, CancellationToken cancellationToken = default);

        /// <summary>One stay; null when it does not exist, or is cancelled and <paramref name="includeCancelled"/> is false.</summary>
        Task<AdmissionDto?> GetByIdAsync(int id, bool includeCancelled, CancellationToken cancellationToken = default);

        /// <summary>
        /// Admits a patient to the caller's own department (Q-177). Refused: another department or an account without a linked
        /// profile (403 with the reason), an unknown patient or department, a responsible doctor of another department or a
        /// time outside the last 24 hours (400), an archived patient, a patient with an open stay, or a start before the end
        /// of the last stay (409, Q-182).
        /// </summary>
        Task<ServiceResult<AdmissionDto>> AdmitAsync(AdmissionCreateDto dto, CancellationToken cancellationToken = default);

        /// <summary>
        /// Moves an open stay to another department under a doctor of it; only a linked doctor of the current department (Q-178).
        /// The time is within the last 24 hours, after the admission, the last transfer, the last change of doctor and
        /// the last record of the stay (400, Q-188, Q-197). With a time also on a discharged stay, which stays discharged (Q-209):
        /// any time after the admission and the last transfer and before the discharge (400, Q-210, Q-211); refused while the
        /// patient is archived (409, Q-212).
        /// </summary>
        Task<ServiceResult<AdmissionDto>> TransferAsync(int id, AdmissionTransferDto dto, CancellationToken cancellationToken = default);

        /// <summary>Makes another doctor of the current department responsible for an open stay; any linked doctor of it (Q-187).</summary>
        Task<ServiceResult<AdmissionDto>> ChangeResponsibleDoctorAsync(int id, AdmissionResponsibleDoctorDto dto,
            CancellationToken cancellationToken = default);

        /// <summary>Ends an open stay; only a linked doctor of its department (Q-177).</summary>
        Task<ServiceResult<AdmissionDto>> DischargeAsync(int id, AdmissionDischargeDto dto, CancellationToken cancellationToken = default);

        /// <summary>
        /// Undoes a mistaken admission; a doctor of its department, or the nurse who made it while the department is still one
        /// of hers (Q-180, Q-183).
        /// </summary>
        Task<ServiceResult<AdmissionDto>> CancelAsync(int id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Reopens a discharge entered by mistake, for an administrator, with a reason (Q-180, Q-185): only the patient's
        /// latest stay (Q-182), while its department exists (Q-184) and the patient is not archived.
        /// </summary>
        Task<ServiceResult<AdmissionDto>> CorrectDischargeAsync(int id, AdmissionDischargeCorrectionDto dto, CancellationToken cancellationToken = default);

        /// <summary>
        /// Undoes the last transfer of an open or discharged stay, for an administrator, with a reason (Q-196): the stay returns
        /// to the department and doctor it had, and the wrong department loses the access. The request names that department
        /// (409 when the patient is not there); an open stay does not return to a deleted department (409).
        /// </summary>
        Task<ServiceResult<AdmissionDto>> CorrectTransferAsync(int id, AdmissionTransferCorrectionDto dto, CancellationToken cancellationToken = default);
    }
}
