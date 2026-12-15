using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.CareTeamService;
using Services.Common;

namespace Services.MedicalRecordService
{
    public class MedicalRecordService : IMedicalRecordService
    {
        public const string SignedCannotChange = "A signed medical record cannot be changed; corrections are added as an addendum";
        public const string SignedCannotBeDeleted = "A signed medical record cannot be deleted";
        public const string AlreadySigned = "This medical record is already signed";
        public const string StaleRevision = "Someone else saved this medical record in the meantime. Reload it and try again.";
        public const string DiagnosisRequiredToSign = "A diagnosis is required to sign the medical record";
        public const string OnlyAppointmentDoctorSigns = "Only the doctor of the record's appointment can sign it";
        public const string OnlyAuthorDeletes = "Only the doctor who wrote the draft can delete it";

        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;
        private readonly ICurrentUserContext _currentUser;
        private readonly TimeProvider _time;

        public MedicalRecordService(ApplicationDbContext context, IAuditService audit, ICurrentUserContext currentUser,
            TimeProvider time)
        {
            _context = context;
            _audit = audit;
            _currentUser = currentUser;
            _time = time;
        }

        public async Task<IReadOnlyList<MedicalRecordDto>> GetForCareTeamAsync(CareTeam team, int? patientId = null,
            CancellationToken cancellationToken = default)
        {
            // Records of the team's patients only, drafts included (Q-140); a filter only narrows that set.
            var teamAppointments = _context.Appointments.Where(team.CountingAppointments());
            var query = Visible(includeDrafts: true)
                .Where(m => teamAppointments.Any(a => a.PatientId == m.PatientId));
            if (patientId.HasValue) query = query.Where(m => m.PatientId == patientId.Value);
            return await Project(query.OrderByDescending(m => m.CreatedAt)).ToListAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<MedicalRecordDto>> GetSignedOfPatientAsync(int patientId,
            CancellationToken cancellationToken = default) =>
            await Project(Visible(includeDrafts: false).Where(m => m.PatientId == patientId).OrderByDescending(m => m.CreatedAt))
                .ToListAsync(cancellationToken);

        public async Task<int?> GetPatientIdAsync(int id, bool staffView, CancellationToken cancellationToken = default)
        {
            // Staff see drafts and the history of deleted drafts (Q-135); a patient only their signed records (R-101).
            var records = staffView
                ? _context.MedicalRecords.AsNoTracking()
                : Visible(includeDrafts: false);
            return await records.Where(m => m.Id == id).Select(m => (int?)m.PatientId).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<MedicalRecordDto?> GetByIdAsync(int id, bool includeDrafts = true, CancellationToken cancellationToken = default) =>
            await Project(Visible(includeDrafts).Where(m => m.Id == id)).FirstOrDefaultAsync(cancellationToken);

        /// <summary>Records that are not deleted; without drafts when <paramref name="includeDrafts"/> is false.</summary>
        private IQueryable<MedicalRecord> Visible(bool includeDrafts)
        {
            var query = _context.MedicalRecords.AsNoTracking().Where(m => m.DeletedAt == null);
            return includeDrafts ? query : query.Where(m => m.Status == MedicalRecordStatus.Signed);
        }

        public async Task<IReadOnlyList<MedicalRecordRevisionDto>?> GetHistoryAsync(int id, CancellationToken cancellationToken = default)
        {
            if (!await _context.MedicalRecords.AnyAsync(m => m.Id == id, cancellationToken)) return null;

            var revisions = await _context.MedicalRecordRevisions.AsNoTracking()
                .Where(r => r.MedicalRecordId == id)
                .OrderBy(r => r.Revision)
                .Select(r => new
                {
                    r.Revision, r.Diagnosis, r.Treatment, r.Notes, r.ChangedFields, r.EditedByDoctorId,
                    EditedByDoctorName = r.EditedByDoctor!.FirstName + " " + r.EditedByDoctor.LastName,
                    r.EditedByUserName, r.EditedAt
                })
                .ToListAsync(cancellationToken);

            return revisions.Select(r => new MedicalRecordRevisionDto
            {
                Revision = r.Revision,
                Diagnosis = r.Diagnosis,
                Treatment = r.Treatment,
                Notes = r.Notes,
                ChangedFields = r.ChangedFields.Length == 0 ? Array.Empty<string>() : r.ChangedFields.Split(','),
                EditedByDoctorId = r.EditedByDoctorId,
                EditedByDoctorName = r.EditedByDoctorName,
                EditedByUserName = r.EditedByUserName,
                EditedAt = r.EditedAt
            }).ToList();
        }

        public async Task<ServiceResult<MedicalRecordDto>> CreateAsync(MedicalRecordCreateDto dto, int doctorId, CancellationToken cancellationToken = default)
        {
            var patient = await _context.Patients.AsNoTracking().Where(p => p.Id == dto.PatientId)
                .Select(p => new { p.ArchivedAt }).FirstOrDefaultAsync(cancellationToken);
            if (patient == null)
                return ServiceResult<MedicalRecordDto>.Invalid($"Patient with ID {dto.PatientId} not found");
            // No new record for an archived patient; existing records can still be amended (Q-095 J).
            if (patient.ArchivedAt != null) return ServiceResult<MedicalRecordDto>.Conflict(PatientRules.Archived);
            var now = _time.GetUtcNow().UtcDateTime;
            // Every new record documents a visit (Q-131); the API's model validation refuses a missing one first.
            if (dto.AppointmentId is not { } appointmentId)
                return ServiceResult<MedicalRecordDto>.Invalid("An appointment is required for a new medical record");

            // The appointment's row is locked first, so a status change at the same moment waits for this
            // record, or this record sees that change (A-006, AppointmentLocking).
            var appointment = await _context.FindAppointmentForUpdateAsync(appointmentId, cancellationToken);

            // A record can only be attached to an appointment of this patient with this doctor (400)...
            if (appointment == null || appointment.PatientId != dto.PatientId || appointment.DoctorId != doctorId)
                return ServiceResult<MedicalRecordDto>.Invalid(
                    $"Appointment with ID {appointmentId} not found for this patient and doctor");

            // ...and only to a visit that can have taken place: started, not cancelled, not missed (R-053, 409).
            if (appointment.ScheduledAt > now
                || appointment.Status is AppointmentStatus.Cancelled or AppointmentStatus.NoShow)
                return ServiceResult<MedicalRecordDto>.Conflict(
                    "A medical record can only be attached to an appointment that has started and was not cancelled or missed");

            // Every new record starts as a draft; only signing makes it final (Q-131, R-100).
            var record = new MedicalRecord
            {
                PatientId = dto.PatientId,
                DoctorId = doctorId,
                AppointmentId = appointmentId,
                Diagnosis = dto.Diagnosis,
                Treatment = dto.Treatment,
                Notes = dto.Notes,
                Status = MedicalRecordStatus.Draft,
                CreatedAt = now
            };
            // Revision 1 is the record as created; it is saved in the same transaction as the record.
            record.Revisions.Add(NewRevision(1, record, Array.Empty<string>(), doctorId, now));
            _context.MedicalRecords.Add(record);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.MedicalRecordCreated, nameof(MedicalRecord), record.Id,
                new { record.PatientId, record.DoctorId }, cancellationToken: cancellationToken);

            return ServiceResult<MedicalRecordDto>.Ok((await GetByIdAsync(record.Id, cancellationToken: cancellationToken))!);
        }

        public async Task<ServiceResult<MedicalRecordDto>> UpdateAsync(int id, MedicalRecordUpdateDto dto, int doctorId,
            CancellationToken cancellationToken = default)
        {
            var record = await _context.FindMedicalRecordForUpdateAsync(id, cancellationToken);
            if (record == null || record.DeletedAt != null) return NotFound(id);
            // A signed record never changes (R-100).
            if (record.Status == MedicalRecordStatus.Signed) return ServiceResult<MedicalRecordDto>.Conflict(SignedCannotChange);

            var lastRevision = await CurrentRevisionAsync(id, cancellationToken);
            // Only the revision the editor saw may be overwritten (R-056).
            if (dto.Revision != lastRevision) return ServiceResult<MedicalRecordDto>.Conflict(StaleRevision);

            var changedFields = new List<string>();
            if (record.Diagnosis != dto.Diagnosis) changedFields.Add(nameof(record.Diagnosis));
            if (record.Treatment != dto.Treatment) changedFields.Add(nameof(record.Treatment));
            if (record.Notes != dto.Notes) changedFields.Add(nameof(record.Notes));
            // Nothing changed: no new revision, no audit entry.
            if (changedFields.Count == 0) return ServiceResult<MedicalRecordDto>.Ok((await GetByIdAsync(id, cancellationToken: cancellationToken))!);

            var now = _time.GetUtcNow().UtcDateTime;
            record.Diagnosis = dto.Diagnosis;
            record.Treatment = dto.Treatment;
            record.Notes = dto.Notes;
            record.UpdatedAt = now;
            record.LastEditedByDoctorId = doctorId;

            // The new version is saved in the same transaction as the change, so an edit cannot exist
            // without its trail. A concurrent edit that takes the same number fails on the unique index.
            _context.MedicalRecordRevisions.Add(NewRevision(lastRevision + 1, record, changedFields, doctorId, now));
            await _context.SaveChangesAsync(cancellationToken);

            // The audit log records which fields changed, never the clinical content itself.
            await _audit.LogAsync(AuditActions.MedicalRecordUpdated, nameof(MedicalRecord), record.Id,
                new { record.PatientId, Revision = lastRevision + 1, ChangedFields = changedFields, EditedByDoctorId = doctorId },
                cancellationToken: cancellationToken);

            return ServiceResult<MedicalRecordDto>.Ok((await GetByIdAsync(id, cancellationToken: cancellationToken))!);
        }

        public async Task<ServiceResult<MedicalRecordDto>> SignAsync(int id, MedicalRecordSignDto dto, int doctorId,
            CancellationToken cancellationToken = default)
        {
            var record = await _context.FindMedicalRecordForUpdateAsync(id, cancellationToken);
            if (record == null || record.DeletedAt != null) return NotFound(id);
            if (record.Status == MedicalRecordStatus.Signed) return ServiceResult<MedicalRecordDto>.Conflict(AlreadySigned);

            // Only the doctor of the visit the record documents signs it (point 3 of the plan, R-100).
            var appointmentDoctorId = await _context.Appointments.AsNoTracking()
                .Where(a => a.Id == record.AppointmentId)
                .Select(a => (int?)a.DoctorId)
                .FirstOrDefaultAsync(cancellationToken);
            if (appointmentDoctorId != doctorId) return ServiceResult<MedicalRecordDto>.Forbidden(OnlyAppointmentDoctorSigns);

            // The doctor signs exactly the version they saw (Q-136).
            if (dto.Revision != await CurrentRevisionAsync(id, cancellationToken))
                return ServiceResult<MedicalRecordDto>.Conflict(StaleRevision);
            if (string.IsNullOrWhiteSpace(record.Diagnosis))
                return ServiceResult<MedicalRecordDto>.Invalid(DiagnosisRequiredToSign);

            var now = _time.GetUtcNow().UtcDateTime;
            record.Status = MedicalRecordStatus.Signed;
            record.SignedByDoctorId = doctorId;
            record.SignedAt = now;
            await _context.SaveChangesAsync(cancellationToken);

            // Who signed which revision, never the clinical content.
            await _audit.LogAsync(AuditActions.MedicalRecordSigned, nameof(MedicalRecord), record.Id,
                new { record.PatientId, Revision = dto.Revision, SignedByDoctorId = doctorId }, cancellationToken: cancellationToken);

            return ServiceResult<MedicalRecordDto>.Ok((await GetByIdAsync(id, cancellationToken: cancellationToken))!);
        }

        public async Task<ServiceResult<bool>> DeleteDraftAsync(int id, int doctorId, CancellationToken cancellationToken = default)
        {
            var record = await _context.FindMedicalRecordForUpdateAsync(id, cancellationToken);
            if (record == null || record.DeletedAt != null)
                return ServiceResult<bool>.NotFound($"Medical record with ID {id} not found");
            if (record.Status == MedicalRecordStatus.Signed) return ServiceResult<bool>.Conflict(SignedCannotBeDeleted);
            if (record.DoctorId != doctorId) return ServiceResult<bool>.Forbidden(OnlyAuthorDeletes);

            // Hidden, not erased: the draft and its revisions stay for staff (Q-135, R-105).
            record.DeletedAt = _time.GetUtcNow().UtcDateTime;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.MedicalRecordDraftDeleted, nameof(MedicalRecord), record.Id,
                new { record.PatientId, DeletedByDoctorId = doctorId }, cancellationToken: cancellationToken);
            return ServiceResult<bool>.Ok(true);
        }

        private static ServiceResult<MedicalRecordDto> NotFound(int id) =>
            ServiceResult<MedicalRecordDto>.NotFound($"Medical record with ID {id} not found");

        /// <summary>The record's current revision; 1 for a record that was never edited.</summary>
        private async Task<int> CurrentRevisionAsync(int id, CancellationToken cancellationToken) =>
            await _context.MedicalRecordRevisions
                .Where(r => r.MedicalRecordId == id)
                .MaxAsync(r => (int?)r.Revision, cancellationToken) ?? 1;

        private MedicalRecordRevision NewRevision(int revision, MedicalRecord record, IEnumerable<string> changedFields,
            int doctorId, DateTime at) => new()
            {
                MedicalRecordId = record.Id,
                Revision = revision,
                Diagnosis = record.Diagnosis,
                Treatment = record.Treatment,
                Notes = record.Notes,
                ChangedFields = string.Join(',', changedFields),
                EditedByDoctorId = doctorId,
                EditedByUserName = _currentUser.UserName,
                EditedAt = at
            };

        private static IQueryable<MedicalRecordDto> Project(IQueryable<MedicalRecord> query) =>
            query.Select(m => new MedicalRecordDto
            {
                Id = m.Id,
                PatientId = m.PatientId,
                PatientName = m.Patient!.FirstName + " " + m.Patient.LastName,
                DoctorId = m.DoctorId,
                DoctorName = m.Doctor!.FirstName + " " + m.Doctor.LastName,
                AppointmentId = m.AppointmentId,
                Diagnosis = m.Diagnosis,
                Treatment = m.Treatment,
                Notes = m.Notes,
                Status = m.Status,
                SignedByDoctorId = m.SignedByDoctorId,
                SignedByDoctorName = m.SignedByDoctor == null
                    ? null
                    : m.SignedByDoctor.FirstName + " " + m.SignedByDoctor.LastName,
                SignedAt = m.SignedAt,
                CreatedAt = m.CreatedAt,
                UpdatedAt = m.UpdatedAt,
                LastEditedByDoctorId = m.LastEditedByDoctorId,
                LastEditedByDoctorName = m.LastEditedByDoctor == null
                    ? null
                    : m.LastEditedByDoctor.FirstName + " " + m.LastEditedByDoctor.LastName,
                Revision = m.Revisions.Max(r => (int?)r.Revision) ?? 1
            });
    }
}
