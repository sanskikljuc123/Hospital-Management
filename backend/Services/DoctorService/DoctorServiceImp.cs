using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.Common;

namespace Services.DoctorService
{
    public class DoctorServiceImp : IDoctorService
    {
        public const string LinkedEmail = "The email of a doctor who is linked to an account cannot be changed. Remove the link first.";

        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;

        public DoctorServiceImp(ApplicationDbContext context, IAuditService audit)
        {
            _context = context;
            _audit = audit;
        }

        public async Task<IReadOnlyList<DoctorDto>> GetAllAsync(CancellationToken cancellationToken = default) =>
            await Project(_context.Doctors.AsNoTracking().OrderBy(d => d.LastName).ThenBy(d => d.FirstName))
                .ToListAsync(cancellationToken);

        public async Task<DoctorDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            await Project(_context.Doctors.AsNoTracking().Where(d => d.Id == id)).FirstOrDefaultAsync(cancellationToken);

        public async Task<ServiceResult<DoctorDto>> CreateAsync(DoctorCreationDto dto, CancellationToken cancellationToken = default)
        {
            var error = await ValidateReferencesAsync(dto, cancellationToken);
            if (error != null) return error;
            var duplicate = await StaffRegister.DuplicateAsync(_context, null, null, StaffRegister.NormaliseEmail(dto.Email),
                dto.EmployeeNumber!.Trim(), cancellationToken);
            if (duplicate != null) return ServiceResult<DoctorDto>.Conflict(duplicate);

            // Stryker disable once Initializer : equivalent; Doctor.DoctorServices already starts as an empty list
            var doctor = new Doctor { DoctorServices = new List<Domain.Entities.DoctorService>() };
            Apply(doctor, dto);
            _context.Doctors.Add(doctor);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.DoctorCreated, nameof(Doctor), doctor.Id,
                new { doctor.DepartmentId, ServiceIds = dto.ServiceIds.Distinct().ToArray() }, cancellationToken: cancellationToken);
            return ServiceResult<DoctorDto>.Ok((await GetByIdAsync(doctor.Id, cancellationToken))!);
        }

        public async Task<ServiceResult<DoctorDto>> UpdateAsync(int id, DoctorCreationDto dto, CancellationToken cancellationToken = default)
        {
            // Locked, so the link at sign-in waits for an email change and then sees it (R-134).
            var doctor = await _context.FindDoctorForUpdateAsync(id, cancellationToken);
            if (doctor == null) return ServiceResult<DoctorDto>.NotFound($"Doctor with ID {id} not found");
            await _context.Entry(doctor).Collection(d => d.DoctorServices).LoadAsync(cancellationToken);
            var error = await ValidateReferencesAsync(dto, cancellationToken);
            if (error != null) return error;

            var email = StaffRegister.NormaliseEmail(dto.Email);
            var number = dto.EmployeeNumber!.Trim();
            if (doctor.UserId.HasValue && email != doctor.Email && !await MayTakeTheAccountsEmailAsync(doctor, email, cancellationToken))
                return ServiceResult<DoctorDto>.Conflict(LinkedEmail);
            var duplicate = await StaffRegister.DuplicateAsync(_context, id, null, email, number, cancellationToken);
            if (duplicate != null) return ServiceResult<DoctorDto>.Conflict(duplicate);

            var changedFields = ChangedFields(doctor, dto, email, number);
            _context.DoctorServices.RemoveRange(doctor.DoctorServices);
            doctor.DoctorServices.Clear();
            Apply(doctor, dto);
            await _context.SaveChangesAsync(cancellationToken);

            // Which fields changed, never their values (R-013, R-017).
            await _audit.LogAsync(AuditActions.DoctorUpdated, nameof(Doctor), doctor.Id,
                new { doctor.DepartmentId, ServiceIds = dto.ServiceIds.Distinct().ToArray(), ChangedFields = changedFields },
                cancellationToken: cancellationToken);
            return ServiceResult<DoctorDto>.Ok((await GetByIdAsync(id, cancellationToken))!);
        }

        public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
        {
            var doctor = await _context.Doctors.FindAsync(new object[] { id }, cancellationToken);
            if (doctor == null) return false;

            _context.Doctors.Remove(doctor);
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.DoctorDeleted, nameof(Doctor), id, cancellationToken: cancellationToken);
            return true;
        }

        /// <summary>Unknown department or service ids are refused instead of being silently dropped.</summary>
        private async Task<ServiceResult<DoctorDto>?> ValidateReferencesAsync(DoctorCreationDto dto, CancellationToken cancellationToken)
        {
            if (dto.DepartmentId.HasValue && !await _context.Departments.AnyAsync(d => d.Id == dto.DepartmentId.Value, cancellationToken))
                return ServiceResult<DoctorDto>.Invalid($"Department with ID {dto.DepartmentId} not found");

            var serviceIds = dto.ServiceIds.Distinct().ToArray();
            var known = await _context.Services.CountAsync(s => serviceIds.Contains(s.Id), cancellationToken);
            return known == serviceIds.Length
                ? null
                : ServiceResult<DoctorDto>.Invalid("One or more service IDs do not exist");
        }

        /// <summary>
        /// The email decided which account was linked: it stays until the link is removed (Q-147 3). A doctor linked
        /// before the field existed and still without an email may take its account's email only (Q-147 2).
        /// </summary>
        private async Task<bool> MayTakeTheAccountsEmailAsync(Doctor doctor, string email, CancellationToken cancellationToken)
        {
            if (doctor.Email != null) return false;
            var accountEmail = await _context.Users.Where(u => u.Id == doctor.UserId).Select(u => u.Email)
                .FirstOrDefaultAsync(cancellationToken);
            return accountEmail != null && StaffRegister.NormaliseEmail(accountEmail) == email;
        }

        private static List<string> ChangedFields(Doctor doctor, DoctorCreationDto dto, string email, string number)
        {
            var fields = new List<string>();
            if (doctor.FirstName != dto.FirstName) fields.Add(nameof(Doctor.FirstName));
            if (doctor.LastName != dto.LastName) fields.Add(nameof(Doctor.LastName));
            if (doctor.Birthday != dto.Birthday) fields.Add(nameof(Doctor.Birthday));
            if (doctor.Address != dto.Address) fields.Add(nameof(Doctor.Address));
            if (doctor.Email != email) fields.Add(nameof(Doctor.Email));
            if (doctor.EmployeeNumber != number) fields.Add(nameof(Doctor.EmployeeNumber));
            return fields;
        }

        private static void Apply(Doctor doctor, DoctorCreationDto dto)
        {
            doctor.FirstName = dto.FirstName;
            doctor.LastName = dto.LastName;
            doctor.Birthday = dto.Birthday;
            doctor.Address = dto.Address;
            doctor.DepartmentId = dto.DepartmentId;
            // Model validation has refused a missing or blank email and employee number.
            doctor.Email = StaffRegister.NormaliseEmail(dto.Email);
            doctor.EmployeeNumber = dto.EmployeeNumber!.Trim();
            foreach (var serviceId in dto.ServiceIds.Distinct())
                doctor.DoctorServices.Add(new Domain.Entities.DoctorService { Doctor = doctor, ServiceId = serviceId });
        }

        private static IQueryable<DoctorDto> Project(IQueryable<Doctor> query) =>
            query.Select(d => new DoctorDto
            {
                Id = d.Id,
                FirstName = d.FirstName,
                LastName = d.LastName,
                Birthday = d.Birthday,
                Address = d.Address,
                DepartmentId = d.DepartmentId,
                ServiceIds = d.DoctorServices.Select(ds => ds.ServiceId).ToArray(),
                AcceptsAppointments = d.User == null || d.User.IsActive,
                // Administrators only: the controller leaves them out for every other role (Q-147 1).
                Email = d.Email,
                EmployeeNumber = d.EmployeeNumber,
                // Stryker disable once Conditional : equivalent in a query; EF propagates the null of a missing account to the user name
                LinkedUserName = d.User != null ? d.User.UserName : null
            });
    }
}
