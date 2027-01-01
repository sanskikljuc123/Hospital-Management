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
    public class CorrectionService : ICorrectionService
    {
        public const string AddendumOnlyOnSigned = "An addendum can be added only to a signed medical record";
        public const string RecordHasOpenRequest = "This medical record already has an open correction request";
        public const string TooManyOpenRequests = "You already have 5 open correction requests";
        public const string AlreadyDecided = "This correction request has already been decided";
        public const string ReasonRequired = "A reason is required to refuse a correction request";
        public const string RequestNotFound = "Correction request not found";

        /// <summary>At most this many open requests per patient (Q-166, R-150).</summary>
        public const int MaxOpenPerPatient = 5;

        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;
        private readonly ICurrentUserContext _currentUser;
        private readonly TimeProvider _time;

        public CorrectionService(ApplicationDbContext context, IAuditService audit, ICurrentUserContext currentUser, TimeProvider time)
        {
            _context = context;
            _audit = audit;
            _currentUser = currentUser;
            _time = time;
        }

        public async Task<ServiceResult<MedicalRecordAddendumDto>> AddAddendumAsync(int recordId, MedicalRecordAddendumCreateDto dto,
            RecordEditor editor, CancellationToken cancellationToken = default)
        {
            // The record's row is locked, so an addendum and a signature or another addendum are serialized (R-100).
            var record = await _context.FindMedicalRecordForUpdateAsync(recordId, cancellationToken);
            if (record == null || record.DeletedAt != null)
                return ServiceResult<MedicalRecordAddendumDto>.NotFound($"Medical record with ID {recordId} not found");
            // A draft is still edited directly; an addendum corrects what was signed (Q-163).
            if (record.Status != MedicalRecordStatus.Signed)
                return ServiceResult<MedicalRecordAddendumDto>.Conflict(AddendumOnlyOnSigned);

            var refused = await CheckAuthorAsync<MedicalRecordAddendumDto>(record, dto.Field, editor, cancellationToken);
            if (refused != null) return refused;

            var addendum = NewAddendum(record.Id, dto, editor);
            _context.MedicalRecordAddenda.Add(addendum);
            await _context.SaveChangesAsync(cancellationToken);
            await LogAddendumAsync(record, addendum, correctionRequestId: null, cancellationToken);

            return ServiceResult<MedicalRecordAddendumDto>.Ok((await AddendumAsync(addendum.Id, cancellationToken))!);
        }

        /// <summary>
        /// Null when <paramref name="editor"/> may write an addendum on <paramref name="field"/>: an unknown field is 400; a
        /// nurse writes only on vital signs and notes (Q-159) and only for visits of her departments (R-144).
        /// </summary>
        private async Task<ServiceResult<T>?> CheckAuthorAsync<T>(MedicalRecord record, string? field, RecordEditor editor,
            CancellationToken cancellationToken)
        {
            // Rule mutant accepted: operand removed `field == null` : the list holds no null, so a missing field is refused by the same answer
            if (field == null || !AddendumFields.Doctor.Contains(field))
                return ServiceResult<T>.Invalid($"Unknown field '{field}'. Use one of: {string.Join(", ", AddendumFields.Doctor)}");
            if (editor.NurseId == null) return null;
            if (!AddendumFields.Nurse.Contains(field)) return ServiceResult<T>.Forbidden(MedicalRecordService.NurseOnlyVitalsAndNotes);
            return await _context.IsInDepartmentsOfAsync(record, editor, cancellationToken)
                ? null
                : ServiceResult<T>.Forbidden(MedicalRecordService.OutsideDepartments(record));
        }

        private MedicalRecordAddendum NewAddendum(int recordId, MedicalRecordAddendumCreateDto dto, RecordEditor editor) => new()
        {
            MedicalRecordId = recordId,
            Field = dto.Field!,
            Text = dto.Text!,
            AuthorDoctorId = editor.DoctorId,
            AuthorNurseId = editor.NurseId,
            AuthorUserName = _currentUser.UserName,
            CreatedAt = _time.GetUtcNow().UtcDateTime
        };

        /// <summary>Who added which field's addendum to which record, never its text (Q-167).</summary>
        private Task LogAddendumAsync(MedicalRecord record, MedicalRecordAddendum addendum, int? correctionRequestId,
            CancellationToken cancellationToken) =>
            _audit.LogAsync(AuditActions.MedicalRecordAddendumAdded, nameof(MedicalRecord), record.Id,
                new
                {
                    record.PatientId, AddendumId = addendum.Id, addendum.Field, addendum.AuthorDoctorId, addendum.AuthorNurseId,
                    CorrectionRequestId = correctionRequestId
                },
                cancellationToken: cancellationToken);

        public async Task<ServiceResult<CorrectionRequestDto>> RequestAsync(int recordId, CorrectionRequestCreateDto dto,
            CancellationToken cancellationToken = default)
        {
            // Locked, so two requests for one record at the same moment are serialized; the unique index backs it (R-149).
            // Rule mutant accepted: lock removed `FindMedicalRecordForUpdateAsync(recordId, cancellationToken)` : the unique index refuses the second request with the same answer (DbUpdateExceptionHandler)
            var record = await _context.FindMedicalRecordForUpdateAsync(recordId, cancellationToken);
            // The controller lets a patient reach only their own signed records; a draft is as unknown (R-101, R-148).
            // Rule mutant accepted: operand removed `record.DeletedAt != null` : only a draft can be deleted, and a draft is refused by the status
            if (record == null || record.DeletedAt != null || record.Status != MedicalRecordStatus.Signed)
                return ServiceResult<CorrectionRequestDto>.NotFound($"Medical record with ID {recordId} not found");

            var archived = await _context.Patients.AsNoTracking()
                .Where(p => p.Id == record.PatientId).Select(p => p.ArchivedAt != null).FirstOrDefaultAsync(cancellationToken);
            if (archived) return ServiceResult<CorrectionRequestDto>.Conflict(PatientRules.Archived);

            var open = _context.CorrectionRequests.Where(r => r.Status == CorrectionRequestStatus.Open);
            if (await open.AnyAsync(r => r.MedicalRecordId == recordId, cancellationToken))
                return ServiceResult<CorrectionRequestDto>.Conflict(RecordHasOpenRequest);
            if (await open.CountAsync(r => r.PatientId == record.PatientId, cancellationToken) >= MaxOpenPerPatient)
                return ServiceResult<CorrectionRequestDto>.Conflict(TooManyOpenRequests);

            var request = new CorrectionRequest
            {
                MedicalRecordId = recordId,
                PatientId = record.PatientId,
                Text = dto.Text!,
                Status = CorrectionRequestStatus.Open,
                CreatedAt = _time.GetUtcNow().UtcDateTime
            };
            _context.CorrectionRequests.Add(request);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.MedicalRecordCorrectionRequested, nameof(MedicalRecord), recordId,
                new { record.PatientId, CorrectionRequestId = request.Id }, cancellationToken: cancellationToken);
            return ServiceResult<CorrectionRequestDto>.Ok((await RequestDtoAsync(request.Id, cancellationToken))!);
        }

        public async Task<int?> GetRecordIdAsync(int requestId, CancellationToken cancellationToken = default) =>
            await _context.CorrectionRequests.AsNoTracking()
                .Where(r => r.Id == requestId).Select(r => (int?)r.MedicalRecordId).FirstOrDefaultAsync(cancellationToken);

        public async Task<IReadOnlyList<CorrectionRequestDto>> GetOfPatientAsync(int patientId, CancellationToken cancellationToken = default) =>
            await Project(_context.CorrectionRequests.AsNoTracking().Where(r => r.PatientId == patientId)
                    .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id))
                .ToListAsync(cancellationToken);

        public async Task<IReadOnlyList<CorrectionRequestDto>> GetOpenOfPatientAsync(int patientId,
            CancellationToken cancellationToken = default) =>
            await Project(_context.CorrectionRequests.AsNoTracking()
                    .Where(r => r.Status == CorrectionRequestStatus.Open && r.PatientId == patientId)
                    .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id))
                .ToListAsync(cancellationToken);

        public async Task<IReadOnlyList<CorrectionRequestDto>> GetOpenForCareTeamAsync(CareTeam team,
            CancellationToken cancellationToken = default)
        {
            var teamPatients = _context.PatientIdsOf(team);
            return await Project(_context.CorrectionRequests.AsNoTracking()
                    .Where(r => r.Status == CorrectionRequestStatus.Open)
                    .Where(r => teamPatients.Contains(r.PatientId))
                    .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id))
                .ToListAsync(cancellationToken);
        }

        public async Task<ServiceResult<CorrectionRequestDto>> AcceptAsync(int requestId, MedicalRecordAddendumCreateDto dto,
            int doctorId, CancellationToken cancellationToken = default)
        {
            var (request, refused) = await OpenRequestAsync(requestId, cancellationToken);
            if (refused != null) return refused;

            // Rule mutant accepted: lock removed `FindMedicalRecordForUpdateAsync(request!.MedicalRecordId, cancellationToken)` : the request is locked above, and its record is signed, so it no longer changes
            var record = await _context.FindMedicalRecordForUpdateAsync(request!.MedicalRecordId, cancellationToken);
            var editor = RecordEditor.Doctor(doctorId);
            var invalid = await CheckAuthorAsync<CorrectionRequestDto>(record!, dto.Field, editor, cancellationToken);
            if (invalid != null) return invalid;

            // The addendum and the decision are saved together: an accepted request always has its addendum (R-149).
            var addendum = NewAddendum(record!.Id, dto, editor);
            request.Addendum = addendum;
            Decide(request, CorrectionRequestStatus.Accepted, doctorId);
            await _context.SaveChangesAsync(cancellationToken);

            await LogAddendumAsync(record, addendum, request.Id, cancellationToken);
            await _audit.LogAsync(AuditActions.MedicalRecordCorrectionAccepted, nameof(MedicalRecord), record.Id,
                new { request.PatientId, CorrectionRequestId = request.Id, AddendumId = addendum.Id, DecidedByDoctorId = doctorId },
                cancellationToken: cancellationToken);
            return ServiceResult<CorrectionRequestDto>.Ok((await RequestDtoAsync(request.Id, cancellationToken))!);
        }

        public async Task<ServiceResult<CorrectionRequestDto>> RefuseAsync(int requestId, CorrectionRequestRefuseDto dto, int doctorId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(dto.Reason)) return ServiceResult<CorrectionRequestDto>.Invalid(ReasonRequired);
            var (request, refused) = await OpenRequestAsync(requestId, cancellationToken);
            if (refused != null) return refused;

            request!.RefusalReason = dto.Reason;
            Decide(request, CorrectionRequestStatus.Refused, doctorId);
            await _context.SaveChangesAsync(cancellationToken);

            // Never the reason: it may repeat clinical content (Q-167).
            await _audit.LogAsync(AuditActions.MedicalRecordCorrectionRefused, nameof(MedicalRecord), request.MedicalRecordId,
                new { request.PatientId, CorrectionRequestId = request.Id, DecidedByDoctorId = doctorId }, cancellationToken: cancellationToken);
            return ServiceResult<CorrectionRequestDto>.Ok((await RequestDtoAsync(request.Id, cancellationToken))!);
        }

        public async Task<ServiceResult<CorrectionRequestDto>> WithdrawAsync(int requestId, CancellationToken cancellationToken = default)
        {
            var (request, refused) = await OpenRequestAsync(requestId, cancellationToken);
            if (refused != null) return refused;

            request!.Status = CorrectionRequestStatus.Withdrawn;
            request.DecidedAt = _time.GetUtcNow().UtcDateTime;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.MedicalRecordCorrectionWithdrawn, nameof(MedicalRecord), request.MedicalRecordId,
                new { request.PatientId, CorrectionRequestId = request.Id }, cancellationToken: cancellationToken);
            return ServiceResult<CorrectionRequestDto>.Ok((await RequestDtoAsync(request.Id, cancellationToken))!);
        }

        /// <summary>The request, locked; 404 when unknown, 409 when it is no longer open (every decision is final, Q-164).</summary>
        private async Task<(CorrectionRequest? Request, ServiceResult<CorrectionRequestDto>? Refused)> OpenRequestAsync(int requestId,
            CancellationToken cancellationToken)
        {
            var request = await _context.FindCorrectionRequestForUpdateAsync(requestId, cancellationToken);
            if (request == null) return (null, ServiceResult<CorrectionRequestDto>.NotFound(RequestNotFound));
            return request.Status == CorrectionRequestStatus.Open
                ? (request, null)
                : (null, ServiceResult<CorrectionRequestDto>.Conflict(AlreadyDecided));
        }

        private void Decide(CorrectionRequest request, CorrectionRequestStatus status, int doctorId)
        {
            request.Status = status;
            request.DecidedByDoctorId = doctorId;
            request.DecidedAt = _time.GetUtcNow().UtcDateTime;
        }

        private async Task<MedicalRecordAddendumDto?> AddendumAsync(int id, CancellationToken cancellationToken) =>
            await _context.MedicalRecordAddenda.AsNoTracking().Where(a => a.Id == id)
                .Select(a => new MedicalRecordAddendumDto
                {
                    Id = a.Id,
                    Field = a.Field,
                    Text = a.Text,
                    AuthorDoctorId = a.AuthorDoctorId,
                    AuthorNurseId = a.AuthorNurseId,
                    AuthorName = a.AuthorDoctor != null
                        ? a.AuthorDoctor.FirstName + " " + a.AuthorDoctor.LastName
                        : a.AuthorNurse!.FirstName + " " + a.AuthorNurse.LastName,
                    AuthorRole = a.AuthorDoctorId != null ? Roles.Doctor : Roles.Nurse,
                    // A plain addendum answers no request, so CorrectionRequestId stays null.
                    CreatedAt = a.CreatedAt
                })
                .FirstOrDefaultAsync(cancellationToken);

        private async Task<CorrectionRequestDto?> RequestDtoAsync(int id, CancellationToken cancellationToken) =>
            await Project(_context.CorrectionRequests.AsNoTracking().Where(r => r.Id == id)).FirstOrDefaultAsync(cancellationToken);

        private static IQueryable<CorrectionRequestDto> Project(IQueryable<CorrectionRequest> query) =>
            query.Select(r => new CorrectionRequestDto
            {
                Id = r.Id,
                MedicalRecordId = r.MedicalRecordId,
                PatientId = r.PatientId,
                PatientName = r.Patient!.FirstName + " " + r.Patient.LastName,
                Text = r.Text,
                Status = r.Status,
                CreatedAt = r.CreatedAt,
                // Stryker disable once Conditional : equivalent; a request exists only on a signed record, which names its signing doctor
                ResponsibleDoctorName = r.MedicalRecord!.SignedByDoctor == null
                    ? null
                    : r.MedicalRecord.SignedByDoctor.FirstName + " " + r.MedicalRecord.SignedByDoctor.LastName,
                DecidedByDoctorId = r.DecidedByDoctorId,
                DecidedByDoctorName = r.DecidedByDoctor == null ? null : r.DecidedByDoctor.FirstName + " " + r.DecidedByDoctor.LastName,
                DecidedAt = r.DecidedAt,
                RefusalReason = r.RefusalReason,
                AddendumId = r.AddendumId,
                // Stryker disable once Conditional : equivalent in a query; EF propagates the null of a missing addendum to its field
                AddendumField = r.Addendum == null ? null : r.Addendum.Field,
                // Stryker disable once Conditional : as above, for the text
                AddendumText = r.Addendum == null ? null : r.Addendum.Text
            });
    }
}
