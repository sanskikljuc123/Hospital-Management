using Domain.Dtos;
using Services.CareTeamService;
using Services.Common;

namespace Services.MedicalRecordService
{
    /// <summary>
    /// Phase D of the medical-record plan: addenda on a signed record (Q-163) and a patient's correction requests (Q-164 …
    /// Q-167). The caller's access to the record's patient is checked by the controller first (R-111, R-147); this
    /// service enforces the rules.
    /// </summary>
    public interface ICorrectionService
    {
        /// <summary>
        /// Adds an addendum to a signed record. A draft gets 409; a nurse writes only on vital signs and notes, and only
        /// for visits of her departments (403 with the reason, Q-163, R-145). The signed content never changes (R-146).
        /// </summary>
        Task<ServiceResult<MedicalRecordAddendumDto>> AddAddendumAsync(int recordId, MedicalRecordAddendumCreateDto dto,
            RecordEditor editor, CancellationToken cancellationToken = default);

        /// <summary>
        /// A patient's request to correct one of their signed records: one open request per record, five open per patient,
        /// none for an archived patient (Q-166).
        /// </summary>
        Task<ServiceResult<CorrectionRequestDto>> RequestAsync(int recordId, CorrectionRequestCreateDto dto,
            CancellationToken cancellationToken = default);

        /// <summary>The record a request belongs to, so the access policy can decide first; null for an unknown id.</summary>
        Task<int?> GetRecordIdAsync(int requestId, CancellationToken cancellationToken = default);

        /// <summary>A patient's own requests, newest first, with their outcome (Q-165).</summary>
        Task<IReadOnlyList<CorrectionRequestDto>> GetOfPatientAsync(int patientId, CancellationToken cancellationToken = default);

        /// <summary>The open requests of one patient, oldest first: what an emergency access holder reads (Q-170, 2026-12-23).</summary>
        Task<IReadOnlyList<CorrectionRequestDto>> GetOpenOfPatientAsync(int patientId, CancellationToken cancellationToken = default);

        /// <summary>The open requests of the patients of <paramref name="team"/>, oldest first (Q-167).</summary>
        Task<IReadOnlyList<CorrectionRequestDto>> GetOpenForCareTeamAsync(CareTeam team, CancellationToken cancellationToken = default);

        /// <summary>Accepts an open request by writing the addendum that answers it, in one transaction (Q-164, R-149).</summary>
        Task<ServiceResult<CorrectionRequestDto>> AcceptAsync(int requestId, MedicalRecordAddendumCreateDto dto, int doctorId,
            CancellationToken cancellationToken = default);

        /// <summary>Refuses an open request; the reason is required and shown to the patient word for word (Q-133).</summary>
        Task<ServiceResult<CorrectionRequestDto>> RefuseAsync(int requestId, CorrectionRequestRefuseDto dto, int doctorId,
            CancellationToken cancellationToken = default);

        /// <summary>The patient withdraws their own open request.</summary>
        Task<ServiceResult<CorrectionRequestDto>> WithdrawAsync(int requestId, CancellationToken cancellationToken = default);
    }
}
