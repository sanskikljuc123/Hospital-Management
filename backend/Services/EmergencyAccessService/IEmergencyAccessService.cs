using Domain.Dtos;
using Services.Common;

namespace Services.EmergencyAccessService
{
    /// <summary>
    /// Emergency access (Q-170 … Q-174): a linked doctor or nurse outside a patient's care team reads that patient's records
    /// for exactly 24 hours, read only, with a reason; every grant, read and early end is audited on the patient. Whether
    /// a read is allowed is decided by the patient access policy, which asks <see cref="GetActiveGrantIdAsync"/>; no write
    /// ever asks this service (R-151).
    /// </summary>
    public interface IEmergencyAccessService
    {
        /// <summary>
        /// Opens access for the caller from now until exactly 24 hours later. Refused: an account not linked to a profile of
        /// its role (403 with the reason), a reason that is not valid (400), an unknown patient (404), an archived patient,
        /// a patient already in the caller's care team, a second access to the same patient and a fourth active access
        /// (409, Q-170, Q-173).
        /// </summary>
        Task<ServiceResult<EmergencyAccessGrantDto>> GrantAsync(EmergencyAccessCreateDto dto, CancellationToken cancellationToken = default);

        /// <summary>The caller's active access to <paramref name="patientId"/>; null when there is none.</summary>
        Task<EmergencyAccessGrantDto?> GetActiveGrantAsync(int patientId, CancellationToken cancellationToken = default);

        /// <summary>The id of the caller's active access to <paramref name="patientId"/>; null when there is none.</summary>
        Task<int?> GetActiveGrantIdAsync(int patientId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Ends an access at once, for its holder or an administrator (Q-170, Q-173). Anyone else, and an unknown id, get the
        /// same empty 403 (R-156); an access that is over gets 409.
        /// </summary>
        Task<ServiceResult<bool>> EndAsync(int grantId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Records one read under access <paramref name="grantId"/> on the patient, with ids only (Q-172). It saves at once
        /// and throws when it cannot, so the controller returns no content without its trace.
        /// </summary>
        Task AuditReadAsync(int grantId, int patientId, EmergencyRead read, int? recordId, CancellationToken cancellationToken = default);
    }
}
