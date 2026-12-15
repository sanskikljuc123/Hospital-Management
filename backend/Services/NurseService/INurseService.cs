using Domain.Dtos;
using Services.Common;

namespace Services.NurseService
{
    /// <summary>Nurse profiles and their temporary assignments (Q-139, Q-140). Administrators only.</summary>
    public interface INurseService
    {
        Task<IReadOnlyList<NurseDto>> GetAllAsync(CancellationToken cancellationToken = default);
        Task<NurseDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
        Task<ServiceResult<NurseDto>> CreateAsync(NurseSaveDto dto, CancellationToken cancellationToken = default);
        Task<ServiceResult<NurseDto>> UpdateAsync(int id, NurseSaveDto dto, CancellationToken cancellationToken = default);
        /// <summary>Assigns the nurse to another department from now until the given end (Q-140 5).</summary>
        Task<ServiceResult<NurseAssignmentDto>> AssignAsync(int nurseId, NurseAssignmentCreateDto dto, CancellationToken cancellationToken = default);
        /// <summary>Ends the nurse's active assignment now.</summary>
        Task<ServiceResult<bool>> EndAssignmentAsync(int nurseId, CancellationToken cancellationToken = default);
    }
}
