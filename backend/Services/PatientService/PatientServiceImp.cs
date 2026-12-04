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

        public PatientServiceImp(ApplicationDbContext context, ICurrentUserContext currentUser, IAuditService audit)
        {
            _context = context;
            _currentUser = currentUser;
            _audit = audit;
        }

        public async Task<IReadOnlyList<PatientDto>> GetAllAsync(CancellationToken cancellationToken = default) =>
            await Project(_context.Patients.AsNoTracking().OrderBy(p => p.UserName)).ToListAsync(cancellationToken);

        public async Task<PatientDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            await Project(_context.Patients.AsNoTracking().Where(p => p.Id == id)).FirstOrDefaultAsync(cancellationToken);

        public async Task<ServiceResult<PatientDto>> CreateAsync(PatientCreationDto dto, CancellationToken cancellationToken = default)
        {
            if (!await _context.Services.AnyAsync(s => s.Id == dto.ServiceId, cancellationToken))
                return ServiceResult<PatientDto>.Invalid($"Service with ID {dto.ServiceId} not found");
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

        public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
        {
            var patient = await _context.Patients.FindAsync(new object[] { id }, cancellationToken);
            if (patient == null) return false;

            _context.Patients.Remove(patient);
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.PatientDeleted, nameof(Patient), id, cancellationToken: cancellationToken);
            return true;
        }

        private static void Apply(Patient patient, PatientCreationDto dto)
        {
            patient.UserName = dto.UserName;
            patient.Phone = dto.Phone;
            patient.Email = NormaliseEmail(dto.Email);
            patient.ServiceId = dto.ServiceId;
        }

        private static string[] ChangedFields(Patient patient, PatientCreationDto dto)
        {
            var fields = new List<string>();
            if (patient.UserName != dto.UserName) fields.Add(nameof(Patient.UserName));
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
                UserName = p.UserName,
                Phone = p.Phone,
                Email = p.Email,
                ServiceId = p.ServiceId,
                ServiceName = p.Service!.Name
            });
    }
}
