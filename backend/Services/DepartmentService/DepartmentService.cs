using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.Common;

namespace Services.DepartmentService
{
    public interface IDepartmentService
    {
        Task<IReadOnlyList<DepartmentDto>> GetAllAsync(CancellationToken cancellationToken = default);
        Task<DepartmentDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default);
        Task<ServiceResult<DepartmentDto>> CreateAsync(DepartmentDto dto, CancellationToken cancellationToken = default);
        Task<ServiceResult<DepartmentDto>> UpdateAsync(int id, DepartmentDto dto, CancellationToken cancellationToken = default);
        /// <summary>
        /// 409 while a patient lies in the department (R-160) or it still has doctors, nurses, services or an active
        /// temporary assignment (R-096); closed stays and appointments keep its number.
        /// </summary>
        Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken = default);
    }

    public class DepartmentService : IDepartmentService
    {
        public const string HasOpenAdmission = "The department has an open admission and cannot be deleted";
        public const string StillUsed = "The department still has doctors, nurses or services. Move them to another department, "
            + "and end temporary assignments to it, before deleting it.";

        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;
        private readonly TimeProvider _time;

        public DepartmentService(ApplicationDbContext context, IAuditService audit, TimeProvider time)
        {
            _context = context;
            _audit = audit;
            _time = time;
        }

        public async Task<IReadOnlyList<DepartmentDto>> GetAllAsync(CancellationToken cancellationToken = default) =>
            await _context.Departments.AsNoTracking().OrderBy(d => d.Name)
                .Select(d => new DepartmentDto { Id = d.Id, Name = d.Name, Description = d.Description })
                .ToListAsync(cancellationToken);

        public async Task<DepartmentDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            await _context.Departments.AsNoTracking().Where(d => d.Id == id)
                .Select(d => new DepartmentDto { Id = d.Id, Name = d.Name, Description = d.Description })
                .FirstOrDefaultAsync(cancellationToken);

        public async Task<ServiceResult<DepartmentDto>> CreateAsync(DepartmentDto dto, CancellationToken cancellationToken = default)
        {
            if (await _context.Departments.AnyAsync(d => d.Name == dto.Name, cancellationToken))
                return ServiceResult<DepartmentDto>.Conflict($"A department named '{dto.Name}' already exists");

            var department = new Department { Name = dto.Name, Description = dto.Description };
            _context.Departments.Add(department);
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.DepartmentCreated, nameof(Department), department.Id,
                new { department.Name }, cancellationToken: cancellationToken);
            return ServiceResult<DepartmentDto>.Ok(new DepartmentDto { Id = department.Id, Name = department.Name, Description = department.Description });
        }

        public async Task<ServiceResult<DepartmentDto>> UpdateAsync(int id, DepartmentDto dto, CancellationToken cancellationToken = default)
        {
            var department = await _context.Departments.FindAsync(new object[] { id }, cancellationToken);
            if (department == null) return ServiceResult<DepartmentDto>.NotFound($"Department with ID {id} not found");
            if (await _context.Departments.AnyAsync(d => d.Name == dto.Name && d.Id != id, cancellationToken))
                return ServiceResult<DepartmentDto>.Conflict($"A department named '{dto.Name}' already exists");

            department.Name = dto.Name;
            department.Description = dto.Description;
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.DepartmentUpdated, nameof(Department), department.Id,
                new { department.Name }, cancellationToken: cancellationToken);
            return ServiceResult<DepartmentDto>.Ok(new DepartmentDto { Id = department.Id, Name = department.Name, Description = department.Description });
        }

        public async Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken = default)
        {
            // Locked first, so an admission to this department at the same moment waits and then sees it is gone (R-160).
            var department = await _context.FindDepartmentForUpdateAsync(id, cancellationToken);
            if (department == null) return ServiceResult<bool>.NotFound($"Department with ID {id} not found");
            if (await _context.Admissions.AnyAsync(a => a.DepartmentId == id && a.Status == AdmissionStatus.Admitted, cancellationToken))
                return ServiceResult<bool>.Conflict(HasOpenAdmission);
            // After the open stay: moving its doctors away first would leave nobody to discharge the patient (R-096).
            var now = _time.GetUtcNow().UtcDateTime;
            if (await _context.Doctors.AnyAsync(d => d.DepartmentId == id, cancellationToken)
                || await _context.Nurses.AnyAsync(n => n.DepartmentId == id, cancellationToken)
                || await _context.Services.AnyAsync(s => s.DepartmentId == id, cancellationToken)
                || await _context.NurseAssignments.AnyAsync(a => a.DepartmentId == id && a.EndsAt > now, cancellationToken))
                return ServiceResult<bool>.Conflict(StillUsed);

            _context.Departments.Remove(department);
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.DepartmentDeleted, nameof(Department), id, cancellationToken: cancellationToken);
            return ServiceResult<bool>.Ok(true);
        }
    }
}
