using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.Common;

namespace Services.NurseService
{
    public class NurseService : INurseService
    {
        /// <summary>The longest assignment to another department (Q-139 4, Q-140 5).</summary>
        public static readonly TimeSpan MaxAssignment = TimeSpan.FromDays(14);

        public const string EndWithoutTimeZone = "endsAt must include a time zone: end it with Z (UTC) or an offset such as +01:00";
        public const string EndNotInFuture = "An assignment must end in the future";
        public const string EndTooLate = "An assignment ends at most 14 days after it starts";
        public const string OwnDepartment = "The nurse already works in this department";
        public const string AlreadyAssigned = "The nurse already has an active assignment; end it before making a new one";
        public const string NoActiveAssignment = "The nurse has no active assignment";
        // Fixed texts without the value (R-017), also used for the unique indexes (DbUpdateExceptionHandler, R-127).
        public const string DuplicateEmail = "A nurse with this email already exists.";
        public const string DuplicateEmployeeNumber = "A nurse with this employee number already exists.";
        public const string LinkedEmail = "The email of a nurse who is linked to an account cannot be changed. Remove the link first.";

        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;
        private readonly ICurrentUserContext _currentUser;
        private readonly TimeProvider _time;

        public NurseService(ApplicationDbContext context, IAuditService audit, ICurrentUserContext currentUser, TimeProvider time)
        {
            _context = context;
            _audit = audit;
            _currentUser = currentUser;
            _time = time;
        }

        private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

        public async Task<IReadOnlyList<NurseDto>> GetAllAsync(CancellationToken cancellationToken = default) =>
            await Project(_context.Nurses.AsNoTracking().OrderBy(n => n.LastName).ThenBy(n => n.FirstName), UtcNow)
                .ToListAsync(cancellationToken);

        public async Task<NurseDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            await Project(_context.Nurses.AsNoTracking().Where(n => n.Id == id), UtcNow).FirstOrDefaultAsync(cancellationToken);

        public async Task<ServiceResult<NurseDto>> CreateAsync(NurseSaveDto dto, CancellationToken cancellationToken = default)
        {
            var error = await ValidateDepartmentAsync<NurseDto>(dto.DepartmentId, cancellationToken);
            if (error != null) return error;
            var duplicate = await DuplicateAsync(0, NormaliseEmail(dto.Email), dto.EmployeeNumber!.Trim(), cancellationToken);
            if (duplicate != null) return ServiceResult<NurseDto>.Conflict(duplicate);

            var nurse = new Nurse();
            Apply(nurse, dto);
            _context.Nurses.Add(nurse);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.NurseCreated, nameof(Nurse), nurse.Id, new { nurse.DepartmentId },
                cancellationToken: cancellationToken);
            return ServiceResult<NurseDto>.Ok((await GetByIdAsync(nurse.Id, cancellationToken))!);
        }

        public async Task<ServiceResult<NurseDto>> UpdateAsync(int id, NurseSaveDto dto, CancellationToken cancellationToken = default)
        {
            // Locked, so the link at sign-in waits for an email change and then sees it (R-128).
            var nurse = await _context.FindNurseForUpdateAsync(id, cancellationToken);
            if (nurse == null) return ServiceResult<NurseDto>.NotFound(NurseNotFound(id));
            var error = await ValidateDepartmentAsync<NurseDto>(dto.DepartmentId, cancellationToken);
            if (error != null) return error;

            var email = NormaliseEmail(dto.Email);
            var number = dto.EmployeeNumber!.Trim();
            // The email decided which account was linked: it stays until the link is removed (Q-146 4). An older linked
            // profile without one gets it only after the link is removed too (Q-146 6).
            if (nurse.UserId.HasValue && email != nurse.Email) return ServiceResult<NurseDto>.Conflict(LinkedEmail);
            var duplicate = await DuplicateAsync(id, email, number, cancellationToken);
            if (duplicate != null) return ServiceResult<NurseDto>.Conflict(duplicate);

            var changedFields = ChangedFields(nurse, dto, email, number);
            Apply(nurse, dto);
            await _context.SaveChangesAsync(cancellationToken);

            // Which fields changed, never their values (R-013, R-017).
            await _audit.LogAsync(AuditActions.NurseUpdated, nameof(Nurse), nurse.Id,
                new { nurse.DepartmentId, ChangedFields = changedFields }, cancellationToken: cancellationToken);
            return ServiceResult<NurseDto>.Ok((await GetByIdAsync(id, cancellationToken))!);
        }

        public async Task<ServiceResult<NurseAssignmentDto>> AssignAsync(int nurseId, NurseAssignmentCreateDto dto,
            CancellationToken cancellationToken = default)
        {
            // Locked, so a second assignment at the same moment waits and then sees this one (R-109).
            var nurse = await _context.FindNurseForUpdateAsync(nurseId, cancellationToken);
            if (nurse == null) return ServiceResult<NurseAssignmentDto>.NotFound(NurseNotFound(nurseId));

            // Model validation refuses a missing end or department first.
            var requestedEnd = dto.EndsAt!.Value;
            if (requestedEnd.Kind == DateTimeKind.Unspecified) return ServiceResult<NurseAssignmentDto>.Invalid(EndWithoutTimeZone);
            var endsAt = requestedEnd.ToUniversalTime();
            var now = UtcNow;
            if (endsAt <= now) return ServiceResult<NurseAssignmentDto>.Invalid(EndNotInFuture);
            // Exactly 14 × 24 hours is the longest allowed (Q-140 5).
            if (endsAt > now + MaxAssignment) return ServiceResult<NurseAssignmentDto>.Invalid(EndTooLate);

            var departmentId = dto.DepartmentId!.Value;
            var departmentError = await ValidateDepartmentAsync<NurseAssignmentDto>(departmentId, cancellationToken);
            if (departmentError != null) return departmentError;
            if (nurse.DepartmentId == departmentId) return ServiceResult<NurseAssignmentDto>.Invalid(OwnDepartment);

            // One active assignment per nurse: no chaining past 14 days without a new decision (Q-140 5).
            if (await ActiveAssignments(nurseId, now).AnyAsync(cancellationToken))
                return ServiceResult<NurseAssignmentDto>.Conflict(AlreadyAssigned);

            var assignment = new NurseAssignment
            {
                NurseId = nurseId,
                DepartmentId = departmentId,
                StartsAt = now,
                EndsAt = endsAt,
                CreatedBy = _currentUser.Subject
            };
            _context.NurseAssignments.Add(assignment);
            await _context.SaveChangesAsync(cancellationToken);

            // Who was assigned where until when; never a patient or clinical content.
            await _audit.LogAsync(AuditActions.NurseAssigned, nameof(Nurse), nurseId,
                new { NurseId = nurseId, DepartmentId = departmentId, EndsAt = endsAt }, cancellationToken: cancellationToken);
            return ServiceResult<NurseAssignmentDto>.Ok(ToDto(assignment));
        }

        public async Task<ServiceResult<bool>> EndAssignmentAsync(int nurseId, CancellationToken cancellationToken = default)
        {
            var nurse = await _context.FindNurseForUpdateAsync(nurseId, cancellationToken);
            if (nurse == null) return ServiceResult<bool>.NotFound(NurseNotFound(nurseId));

            var now = UtcNow;
            var assignment = await ActiveAssignments(nurseId, now).FirstOrDefaultAsync(cancellationToken);
            if (assignment == null) return ServiceResult<bool>.NotFound(NoActiveAssignment);

            // From this instant the assignment counts no more (it is active only before its end).
            assignment.EndsAt = now;
            assignment.EndedEarlyAt = now;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.NurseAssignmentEnded, nameof(Nurse), nurseId,
                new { NurseId = nurseId, assignment.DepartmentId }, cancellationToken: cancellationToken);
            return ServiceResult<bool>.Ok(true);
        }

        /// <summary>Active from its first instant until just before its end, as the care team counts it.</summary>
        private IQueryable<NurseAssignment> ActiveAssignments(int nurseId, DateTime now) =>
            _context.NurseAssignments.Where(a => a.NurseId == nurseId && a.StartsAt <= now && now < a.EndsAt);

        private async Task<ServiceResult<T>?> ValidateDepartmentAsync<T>(int? departmentId, CancellationToken cancellationToken) =>
            departmentId is { } id && !await _context.Departments.AnyAsync(d => d.Id == id, cancellationToken)
                ? ServiceResult<T>.Invalid($"Department with ID {departmentId} not found")
                : null;

        private static void Apply(Nurse nurse, NurseSaveDto dto)
        {
            // Model validation has refused missing or blank names, emails and employee numbers.
            nurse.FirstName = dto.FirstName!.Trim();
            nurse.LastName = dto.LastName!.Trim();
            nurse.DepartmentId = dto.DepartmentId;
            nurse.Email = NormaliseEmail(dto.Email);
            nurse.EmployeeNumber = dto.EmployeeNumber!.Trim();
        }

        /// <summary>Trimmed and in lower case, as the account's email is compared at sign-in (Q-146 1).</summary>
        private static string NormaliseEmail(string? email) => email!.Trim().ToLowerInvariant();

        /// <summary>Another profile with this email or employee number, as the unique indexes would see it (R-127).</summary>
        private async Task<string?> DuplicateAsync(int exceptId, string email, string number, CancellationToken cancellationToken)
        {
            if (await _context.Nurses.AnyAsync(n => n.Id != exceptId && n.Email == email, cancellationToken)) return DuplicateEmail;
            if (await _context.Nurses.AnyAsync(n => n.Id != exceptId && n.EmployeeNumber == number, cancellationToken))
                return DuplicateEmployeeNumber;
            return null;
        }

        private static List<string> ChangedFields(Nurse nurse, NurseSaveDto dto, string email, string number)
        {
            var fields = new List<string>();
            if (nurse.FirstName != dto.FirstName!.Trim()) fields.Add(nameof(Nurse.FirstName));
            if (nurse.LastName != dto.LastName!.Trim()) fields.Add(nameof(Nurse.LastName));
            if (nurse.DepartmentId != dto.DepartmentId) fields.Add(nameof(Nurse.DepartmentId));
            if (nurse.Email != email) fields.Add(nameof(Nurse.Email));
            if (nurse.EmployeeNumber != number) fields.Add(nameof(Nurse.EmployeeNumber));
            return fields;
        }

        private static string NurseNotFound(int id) => $"Nurse with ID {id} not found";

        private static NurseAssignmentDto ToDto(NurseAssignment a) => new()
        {
            Id = a.Id, NurseId = a.NurseId, DepartmentId = a.DepartmentId, StartsAt = a.StartsAt, EndsAt = a.EndsAt
        };

        private static IQueryable<NurseDto> Project(IQueryable<Nurse> query, DateTime now) =>
            query.Select(n => new NurseDto
            {
                Id = n.Id,
                FirstName = n.FirstName,
                LastName = n.LastName,
                DepartmentId = n.DepartmentId,
                AssignedDepartmentId = n.Assignments.Where(a => a.StartsAt <= now && now < a.EndsAt)
                    .Select(a => a.DepartmentId).FirstOrDefault(),
                AssignmentEndsAt = n.Assignments.Where(a => a.StartsAt <= now && now < a.EndsAt)
                    .Select(a => (DateTime?)a.EndsAt).FirstOrDefault(),
                Email = n.Email,
                EmployeeNumber = n.EmployeeNumber,
                // Stryker disable once Conditional : equivalent in a query; EF propagates the null of a missing account to the user name
                LinkedUserName = n.User != null ? n.User.UserName : null
            });
    }
}
