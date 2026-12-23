using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.Common;

namespace Services.PatientService
{
    public class PatientServiceImp : IPatientService
    {
        /// <summary>
        /// One patient per email (RISK_REGISTER Q-053, Q-056). Generic on purpose: no id, name or email (R-017). The
        /// unique index's refusal gets the same text (DbUpdateExceptionHandler).
        /// </summary>
        public const string DuplicateEmail = "A patient with this email is already registered.";

        /// <summary>The 409 detail when the email of a patient linked to an account is changed (Q-074, Q-079).</summary>
        public const string LinkedEmail = "The email of a patient who is linked to an account cannot be changed. Remove the link first.";

        private readonly ApplicationDbContext _context;
        private readonly ICurrentUserContext _currentUser;
        private readonly IAuditService _audit;
        private readonly TimeProvider _time;

        public PatientServiceImp(ApplicationDbContext context, ICurrentUserContext currentUser, IAuditService audit,
            TimeProvider time)
        {
            _context = context;
            _currentUser = currentUser;
            _audit = audit;
            _time = time;
        }

        private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

        public async Task<ServiceResult<IReadOnlyList<PatientDto>>> GetAllAsync(bool archived = false,
            CancellationToken cancellationToken = default)
        {
            // Only an administrator lists archived patients (Q-095 C); the refusal says nothing.
            if (archived && !_currentUser.IsInRole(Roles.Admin)) return ServiceResult<IReadOnlyList<PatientDto>>.Denied();
            return ServiceResult<IReadOnlyList<PatientDto>>.Ok(await Project(_context.Patients.AsNoTracking()
                    .Where(p => (p.ArchivedAt != null) == archived)
                    .OrderBy(p => p.LastName).ThenBy(p => p.FirstName).ThenBy(p => p.Id))
                .ToListAsync(cancellationToken));
        }

        public async Task<PatientDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            await Project(_context.Patients.AsNoTracking().Where(p => p.Id == id)).FirstOrDefaultAsync(cancellationToken);

        public async Task<ServiceResult<PatientDto>> CreateAsync(PatientCreationDto dto, CancellationToken cancellationToken = default)
        {
            var invalid = Validate(dto);
            if (invalid != null) return ServiceResult<PatientDto>.Invalid(invalid);
            if (!await _context.Services.AnyAsync(s => s.Id == dto.ServiceId, cancellationToken))
                return ServiceResult<PatientDto>.Invalid($"Service with ID {dto.ServiceId} not found");
            // An archived patient's email stays taken: the Admin restores that patient instead (Q-094).
            var email = NormaliseEmail(dto.Email);
            if (await _context.Patients.AnyAsync(p => p.Email == email, cancellationToken))
                return ServiceResult<PatientDto>.Conflict(DuplicateEmail);

            var patient = new Patient();
            Apply(patient, dto);
            _context.Patients.Add(patient);
            await _context.SaveChangesAsync(cancellationToken);

            // Ids only: the audit log never holds personal data.
            await _audit.LogAsync(AuditActions.PatientCreated, nameof(Patient), patient.Id,
                new { patient.ServiceId }, cancellationToken: cancellationToken);
            return ServiceResult<PatientDto>.Ok((await GetByIdAsync(patient.Id, cancellationToken))!);
        }

        public async Task<ServiceResult<PatientDto>> UpdateAsync(int id, PatientCreationDto dto, CancellationToken cancellationToken = default)
        {
            // The first read of the row locks it, so a link of this patient waits for this change (Q-085, R-008).
            var patient = await _context.FindPatientForUpdateAsync(id, cancellationToken);
            if (patient == null) return ServiceResult<PatientDto>.NotFound($"Patient with ID {id} not found");
            // An archived patient is read, not changed, until an Admin restores them (Q-095 C).
            if (patient.ArchivedAt != null) return ServiceResult<PatientDto>.Conflict(PatientRules.Archived);
            var invalid = Validate(dto);
            if (invalid != null) return ServiceResult<PatientDto>.Invalid(invalid);
            if (!await _context.Services.AnyAsync(s => s.Id == dto.ServiceId, cancellationToken))
                return ServiceResult<PatientDto>.Invalid($"Service with ID {dto.ServiceId} not found");
            var email = NormaliseEmail(dto.Email);
            if (email != patient.Email)
            {
                // R-082: only an administrator changes a patient's email (Q-073, Q-081); the refusal says nothing, so
                // a nurse learns neither about a link nor about another patient's email.
                if (!_currentUser.IsInRole(Roles.Admin)) return ServiceResult<PatientDto>.Denied();
                // R-008: a linked patient keeps the email the link was checked against until the link is removed (Q-074).
                if (patient.UserId.HasValue) return ServiceResult<PatientDto>.Conflict(LinkedEmail);
            }
            if (await _context.Patients.AnyAsync(p => p.Id != id && p.Email == email, cancellationToken))
                return ServiceResult<PatientDto>.Conflict(DuplicateEmail);

            var changedFields = ChangedFields(patient, dto);
            Apply(patient, dto);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.PatientUpdated, nameof(Patient), patient.Id,
                new { ChangedFields = changedFields }, cancellationToken: cancellationToken);
            return ServiceResult<PatientDto>.Ok((await GetByIdAsync(id, cancellationToken))!);
        }

        public async Task<ServiceResult<PatientDto>> ArchiveAsync(int id, CancellationToken cancellationToken = default)
        {
            // Locked first, so a booking of this patient at the same moment waits and then sees the archive (Q-096, R-084).
            var patient = await _context.FindPatientForUpdateAsync(id, cancellationToken);
            // An archived patient answers as a missing one (Q-095 B).
            if (patient == null || patient.ArchivedAt != null)
                return ServiceResult<PatientDto>.NotFound($"Patient with ID {id} not found");
            var now = UtcNow;
            if (await _context.Appointments.AnyAsync(a => a.PatientId == id && a.ScheduledAt > now
                    && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed), cancellationToken))
                return ServiceResult<PatientDto>.Conflict(PatientRules.FutureAppointments);
            if (await _context.Admissions.AnyAsync(a => a.PatientId == id && a.Status == AdmissionStatus.Admitted, cancellationToken))
                return ServiceResult<PatientDto>.Conflict(PatientRules.OpenAdmission);

            patient.ArchivedAt = now;
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.PatientArchived, nameof(Patient), id, cancellationToken: cancellationToken);
            return ServiceResult<PatientDto>.Ok((await GetByIdAsync(id, cancellationToken))!);
        }

        public async Task<ServiceResult<PatientDto>> RestoreAsync(int id, CancellationToken cancellationToken = default)
        {
            var patient = await _context.FindPatientForUpdateAsync(id, cancellationToken);
            if (patient == null) return ServiceResult<PatientDto>.NotFound($"Patient with ID {id} not found");
            if (patient.ArchivedAt == null) return ServiceResult<PatientDto>.Conflict(PatientRules.NotArchived);

            patient.ArchivedAt = null;
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.PatientRestored, nameof(Patient), id, cancellationToken: cancellationToken);
            return ServiceResult<PatientDto>.Ok((await GetByIdAsync(id, cancellationToken))!);
        }

        /// <summary>
        /// The rules the request attributes cannot check (Q-094, Q-095 F, G): names counted after trimming, and the date
        /// of birth against today's UTC date from <see cref="TimeProvider"/>, so tests can fix the clock.
        /// </summary>
        private string? Validate(PatientCreationDto dto)
        {
            foreach (var (field, value) in new[] { ("FirstName", dto.FirstName), ("LastName", dto.LastName) })
            {
                var trimmed = value?.Trim() ?? "";
                if (trimmed.Length == 0) return $"{field} is required";
                if (trimmed.Length > PatientRules.MaxNameLength)
                    return $"{field} must be at most {PatientRules.MaxNameLength} characters";
            }
            if (dto.DateOfBirth is not { } dateOfBirth) return "DateOfBirth is required";
            var today = DateOnly.FromDateTime(UtcNow);
            if (dateOfBirth > today) return "DateOfBirth cannot be in the future";
            if (dateOfBirth < today.AddYears(-PatientRules.MaxAgeYears))
                return $"DateOfBirth cannot be more than {PatientRules.MaxAgeYears} years ago";
            return PhoneNumber.IsValid(dto.Phone) ? null : PhoneNumber.Message;
        }

        private static void Apply(Patient patient, PatientCreationDto dto)
        {
            patient.FirstName = dto.FirstName!.Trim();
            patient.LastName = dto.LastName!.Trim();
            patient.DateOfBirth = dto.DateOfBirth!.Value;
            patient.Phone = dto.Phone!;
            patient.Email = NormaliseEmail(dto.Email);
            patient.ServiceId = dto.ServiceId;
        }

        /// <summary>The names of the changed fields, never their values (Q-095 I).</summary>
        private static string[] ChangedFields(Patient patient, PatientCreationDto dto)
        {
            var fields = new List<string>();
            if (patient.FirstName != dto.FirstName!.Trim()) fields.Add(nameof(Patient.FirstName));
            if (patient.LastName != dto.LastName!.Trim()) fields.Add(nameof(Patient.LastName));
            if (patient.DateOfBirth != dto.DateOfBirth!.Value) fields.Add(nameof(Patient.DateOfBirth));
            if (patient.Phone != dto.Phone) fields.Add(nameof(Patient.Phone));
            if (patient.Email != NormaliseEmail(dto.Email)) fields.Add(nameof(Patient.Email));
            if (patient.ServiceId != dto.ServiceId) fields.Add(nameof(Patient.ServiceId));
            return fields.ToArray();
        }

        /// <summary>
        /// Stored and compared without surrounding spaces and in lower case, independent of the server's culture
        /// (Q-053). The DTO requires the email, so it is never null here.
        /// </summary>
        private static string NormaliseEmail(string? email) => email!.Trim().ToLowerInvariant();

        private static IQueryable<PatientDto> Project(IQueryable<Patient> query) =>
            query.Select(p => new PatientDto
            {
                Id = p.Id,
                FirstName = p.FirstName,
                LastName = p.LastName,
                DateOfBirth = p.DateOfBirth,
                Phone = p.Phone,
                Email = p.Email,
                ServiceId = p.ServiceId,
                ServiceName = p.Service!.Name,
                ArchivedAt = p.ArchivedAt
            });
    }
}
