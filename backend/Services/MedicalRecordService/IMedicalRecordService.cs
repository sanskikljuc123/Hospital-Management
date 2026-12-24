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
        /// <summary>
        /// One patient's records as staff see them, drafts included, newest first: for a holder of an emergency access only,
        /// whose access the controller has checked (Q-170).
        /// </summary>
        Task<IReadOnlyList<MedicalRecordDto>> GetOfPatientForStaffAsync(int patientId, CancellationToken cancellationToken = default);
        /// <summary>A patient's own signed records, newest first (R-101).</summary>
        Task<IReadOnlyList<MedicalRecordDto>> GetSignedOfPatientAsync(int patientId, CancellationToken cancellationToken = default);
        /// <summary>
        /// The patient a record belongs to, so the access policy can decide before anything else (Q-140 4). With
        /// <paramref name="staffView"/> drafts and deleted drafts count; without it only signed records do, so a patient's
        /// own draft looks like an unknown id (R-101). Null when there is no such record.
        /// </summary>
        Task<int?> GetPatientIdAsync(int id, bool staffView, CancellationToken cancellationToken = default);
        /// <summary>
        /// The record, or null when it does not exist, was deleted, or is a draft and drafts are excluded. Without drafts is
        /// the patient's view, which never names a nurse (Q-161).
        /// </summary>
        Task<MedicalRecordDto?> GetByIdAsync(int id, bool includeDrafts = true, CancellationToken cancellationToken = default);
        /// <summary>
        /// The doctor or the nurse linked to the caller, never a value from the request; a nurse with the departments of
        /// <paramref name="team"/>. Forbidden with the reason when the account is not linked to a profile of its role; the
        /// doctor role decides if an account ever had both (Q-115).
        /// </summary>
        Task<ServiceResult<RecordEditor>> GetCurrentEditorAsync(CareTeam? team, CancellationToken cancellationToken = default);
        /// <summary>
        /// A new draft for a visit or on a stay, exactly one of them (Q-131, Q-179). A doctor writes only for their own visits; a nurse for visits of her
        /// departments, and the record's doctor is then the visit's doctor (Q-158). A visit has at most one live draft (R-122).
        /// On a stay every doctor of its department writes their own record, and a nurse of it starts one for the doctor responsible
        /// now; each doctor has at most one live draft there (R-159, R-161).
        /// </summary>
        Task<ServiceResult<MedicalRecordDto>> CreateAsync(MedicalRecordCreateDto dto, RecordEditor editor, CancellationToken cancellationToken = default);
        /// <summary>A doctor's draft; the same as <see cref="CreateAsync(MedicalRecordCreateDto, RecordEditor, CancellationToken)"/>.</summary>
        Task<ServiceResult<MedicalRecordDto>> CreateAsync(MedicalRecordCreateDto dto, int doctorId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Saves a draft at the revision the editor saw (R-056). A nurse changes only the vital signs and the notes, and
        /// only on drafts of visits and stays of her departments (Q-159, R-140, R-144, R-159).
        /// </summary>
        Task<ServiceResult<MedicalRecordDto>> UpdateAsync(int id, MedicalRecordUpdateDto dto, RecordEditor editor, CancellationToken cancellationToken = default);
        /// <summary>A doctor's save; the same as <see cref="UpdateAsync(int, MedicalRecordUpdateDto, RecordEditor, CancellationToken)"/>.</summary>
        Task<ServiceResult<MedicalRecordDto>> UpdateAsync(int id, MedicalRecordUpdateDto dto, int doctorId, CancellationToken cancellationToken = default);
        /// <summary>Signs a draft at the revision the doctor saw; a signed record never changes (R-100, Q-136).</summary>
        /// <param name="doctorId">The signer: the doctor linked to the caller; must be the doctor of the record's appointment, or the one named on a stay's record.</param>
        Task<ServiceResult<MedicalRecordDto>> SignAsync(int id, MedicalRecordSignDto dto, int doctorId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Hides a draft; its history is kept (Q-135). The record's doctor deletes it, and so does the nurse who started it
        /// while the visit or the stay's record is in her departments.
        /// </summary>
        Task<ServiceResult<bool>> DeleteDraftAsync(int id, RecordEditor editor, CancellationToken cancellationToken = default);
        /// <summary>A doctor's delete; the same as <see cref="DeleteDraftAsync(int, RecordEditor, CancellationToken)"/>.</summary>
        Task<ServiceResult<bool>> DeleteDraftAsync(int id, int doctorId, CancellationToken cancellationToken = default);
        /// <summary>
        /// All versions of the record, oldest first, also of a deleted draft (Q-135); null when the record does not exist.
        /// </summary>
        Task<IReadOnlyList<MedicalRecordRevisionDto>?> GetHistoryAsync(int id, CancellationToken cancellationToken = default);
    }
}
