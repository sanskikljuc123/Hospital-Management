using Domain.Dtos;
using Services.CareTeamService;
using Services.Common;

namespace Services.MedicalRecordService
{
    public interface IMedicalRecordService
    {
        /// <summary>
        /// The records that are not deleted, drafts included, newest first, of the patients in <paramref name="team"/>
        /// (Q-140); <paramref name="patientId"/> narrows the list to one of them.
        /// </summary>
        Task<IReadOnlyList<MedicalRecordDto>> GetForCareTeamAsync(CareTeam team, int? patientId = null,
            CancellationToken cancellationToken = default);
        /// <summary>A patient's own signed records, newest first (R-101).</summary>
        Task<IReadOnlyList<MedicalRecordDto>> GetSignedOfPatientAsync(int patientId, CancellationToken cancellationToken = default);
        /// <summary>
        /// The patient a record belongs to, so the access policy can decide before anything else (Q-140 4). With
        /// <paramref name="staffView"/> drafts and deleted drafts count; without it only signed records do, so a patient's
        /// own draft looks like an unknown id (R-101). Null when there is no such record.
        /// </summary>
        Task<int?> GetPatientIdAsync(int id, bool staffView, CancellationToken cancellationToken = default);
        /// <summary>The record, or null when it does not exist, was deleted, or is a draft and drafts are excluded.</summary>
        Task<MedicalRecordDto?> GetByIdAsync(int id, bool includeDrafts = true, CancellationToken cancellationToken = default);
        /// <param name="doctorId">The author: the doctor linked to the caller, never a value from the request.</param>
        Task<ServiceResult<MedicalRecordDto>> CreateAsync(MedicalRecordCreateDto dto, int doctorId, CancellationToken cancellationToken = default);
        /// <param name="doctorId">The editor: the doctor linked to the caller, never a value from the request.</param>
        Task<ServiceResult<MedicalRecordDto>> UpdateAsync(int id, MedicalRecordUpdateDto dto, int doctorId, CancellationToken cancellationToken = default);
        /// <summary>Signs a draft at the revision the doctor saw; a signed record never changes (R-100, Q-136).</summary>
        /// <param name="doctorId">The signer: the doctor linked to the caller; must be the doctor of the record's appointment.</param>
        Task<ServiceResult<MedicalRecordDto>> SignAsync(int id, MedicalRecordSignDto dto, int doctorId, CancellationToken cancellationToken = default);
        /// <summary>Hides a draft written by <paramref name="doctorId"/>; its history is kept (Q-135).</summary>
        Task<ServiceResult<bool>> DeleteDraftAsync(int id, int doctorId, CancellationToken cancellationToken = default);
        /// <summary>
        /// All versions of the record, oldest first, also of a deleted draft (Q-135); null when the record does not exist.
        /// </summary>
        Task<IReadOnlyList<MedicalRecordRevisionDto>?> GetHistoryAsync(int id, CancellationToken cancellationToken = default);
    }
}
