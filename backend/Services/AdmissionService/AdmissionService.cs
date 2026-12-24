using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.CareTeamService;
using Services.Common;

namespace Services.AdmissionService
{
    public class AdmissionService : IAdmissionService
    {
        public const string OnlyOwnDepartment = "You can admit a patient only to your own department";
        public const string DoctorNotOfDepartment = "The responsible doctor must work in the department of the admission";
        public const string OutsideLast24Hours = "The admission time must be within the last 24 hours";
        public const string AdmittedWithoutTimeZone = "admittedAt must include a time zone: end it with Z (UTC) or an offset such as +01:00";
        public const string DischargedWithoutTimeZone = "dischargedAt must include a time zone: end it with Z (UTC) or an offset such as +01:00";
        public const string HasOpenAdmission = "The patient already has an open admission";
        public const string OverlapsLastStay = "The admission must not start before the end of the patient's last stay";
        public const string OnlyDepartmentDoctorDischarges = "Only a doctor of the patient's current department can discharge the patient";
        public const string DischargeTimeInvalid = "The discharge must be after the admission and not in the future";
        public const string NotOpen = "This admission is already discharged or cancelled";
        public const string OnlyDepartmentDoctorOrAdmitterCancels =
            "Only a doctor of the current department or the nurse who admitted the patient can cancel the admission";
        public const string HasRecord = "The admission has a medical record and cannot be cancelled";
        public const string NotDischarged = "Only a discharged admission can be reopened";
        public const string NotLatestStay = "The patient has a later stay; only the latest discharge can be reopened";
        public const string DepartmentGone = "The department of this admission no longer exists";

        /// <summary>How far back an admission may be entered (Q-180).</summary>
        private static readonly TimeSpan LateEntry = TimeSpan.FromHours(24);

        private readonly ApplicationDbContext _context;
        private readonly ICurrentUserContext _caller;
        private readonly IAuditService _audit;
        private readonly ICareTeamService _careTeams;
        private readonly TimeProvider _time;

        public AdmissionService(ApplicationDbContext context, ICurrentUserContext caller, IAuditService audit,
            ICareTeamService careTeams, TimeProvider time)
        {
            _context = context;
            _caller = caller;
            _audit = audit;
            _careTeams = careTeams;
            _time = time;
        }

        /// <summary>Now, in whole microseconds as PostgreSQL stores it, so an answer shows exactly the stored time.</summary>
        private DateTime UtcNow => WholeMicroseconds(_time.GetUtcNow().UtcDateTime);

        public async Task<IReadOnlyList<AdmissionDto>> GetAllAsync(int? patientId, bool includeCancelled,
            CancellationToken cancellationToken = default)
        {
            var query = Visible(includeCancelled);
            if (patientId.HasValue) query = query.Where(a => a.PatientId == patientId);
            return await Project(query.OrderByDescending(a => a.AdmittedAt).ThenByDescending(a => a.Id)).ToListAsync(cancellationToken);
        }

        public async Task<AdmissionDto?> GetByIdAsync(int id, bool includeCancelled, CancellationToken cancellationToken = default) =>
            await Project(Visible(includeCancelled).Where(a => a.Id == id)).FirstOrDefaultAsync(cancellationToken);

        public async Task<ServiceResult<AdmissionDto>> AdmitAsync(AdmissionCreateDto dto, CancellationToken cancellationToken = default)
        {
            // Model validation has refused a missing field. The department's row is locked first, then the patient's: a
            // delete of the department, an archive and a second admission at the same moment each wait and then see this one.
            var departmentId = dto.DepartmentId!.Value;
            if (await _context.FindDepartmentForUpdateAsync(departmentId, cancellationToken) == null)
                return ServiceResult<AdmissionDto>.Invalid($"Department with ID {departmentId} not found");

            var caller = await CurrentStaffAsync(cancellationToken);
            if (!caller.Success) return ServiceResult<AdmissionDto>.Forbidden(caller.Error!);
            var staff = caller.Value!;
            if (!staff.DepartmentIds.Contains(departmentId)) return ServiceResult<AdmissionDto>.Forbidden(OnlyOwnDepartment);

            var patientId = dto.PatientId!.Value;
            var patient = await _context.FindPatientForUpdateAsync(patientId, cancellationToken);
            if (patient == null) return ServiceResult<AdmissionDto>.Invalid($"Patient with ID {patientId} not found");
            if (patient.ArchivedAt != null) return ServiceResult<AdmissionDto>.Conflict(PatientRules.Archived);

            // An unlinked doctor of the department may be responsible: the profile decides, not the account (Q-177).
            var doctorId = dto.ResponsibleDoctorId!.Value;
            if (!await _context.Doctors.AnyAsync(d => d.Id == doctorId && d.DepartmentId == departmentId, cancellationToken))
                return ServiceResult<AdmissionDto>.Invalid(DoctorNotOfDepartment);

            var now = UtcNow;
            if (dto.AdmittedAt is { Kind: DateTimeKind.Unspecified }) return ServiceResult<AdmissionDto>.Invalid(AdmittedWithoutTimeZone);
            var admittedAt = dto.AdmittedAt is { } sent ? WholeMicroseconds(sent.ToUniversalTime()) : now;
            if (admittedAt > now || admittedAt < now - LateEntry) return ServiceResult<AdmissionDto>.Invalid(OutsideLast24Hours);

            // One open stay per patient; the unique index IX_Admissions_PatientId_Open backs it.
            var stays = _context.Admissions.Where(a => a.PatientId == patientId);
            if (await stays.AnyAsync(a => a.Status == AdmissionStatus.Admitted, cancellationToken))
                return ServiceResult<AdmissionDto>.Conflict(HasOpenAdmission);
            // A cancelled stay has no discharge time, so it blocks nothing (Q-182).
            if (await stays.AnyAsync(a => a.DischargedAt > admittedAt, cancellationToken))
                return ServiceResult<AdmissionDto>.Conflict(OverlapsLastStay);

            var admission = new Admission
            {
                PatientId = patientId,
                DepartmentId = departmentId,
                ResponsibleDoctorId = doctorId,
                Type = dto.Type!.Value,
                Status = AdmissionStatus.Admitted,
                AdmittedAt = admittedAt,
                AdmittedByDoctorId = staff.DoctorId,
                AdmittedByNurseId = staff.NurseId,
                CreatedAt = now
            };
            _context.Admissions.Add(admission);
            await _context.SaveChangesAsync(cancellationToken);

            // Ids, the department and times only (Q-181); who admitted is the entry's user.
            await _audit.LogAsync(AuditActions.AdmissionCreated, nameof(Admission), admission.Id,
                new { admission.PatientId, admission.DepartmentId, admission.ResponsibleDoctorId, admission.AdmittedAt },
                cancellationToken: cancellationToken);
            return await SavedAsync(admission.Id, cancellationToken);
        }

        public async Task<ServiceResult<AdmissionDto>> DischargeAsync(int id, AdmissionDischargeDto dto,
            CancellationToken cancellationToken = default)
        {
            var admission = await _context.FindAdmissionForUpdateAsync(id, cancellationToken);
            if (admission == null) return NotFound(id);

            var caller = await CurrentStaffAsync(cancellationToken);
            if (!caller.Success) return ServiceResult<AdmissionDto>.Forbidden(caller.Error!);
            var staff = caller.Value!;
            if (!IsDoctorOf(admission, staff)) return ServiceResult<AdmissionDto>.Forbidden(OnlyDepartmentDoctorDischarges);
            if (admission.Status != AdmissionStatus.Admitted) return ServiceResult<AdmissionDto>.Conflict(NotOpen);

            var now = UtcNow;
            if (dto.DischargedAt is { Kind: DateTimeKind.Unspecified }) return ServiceResult<AdmissionDto>.Invalid(DischargedWithoutTimeZone);
            var dischargedAt = dto.DischargedAt is { } sent ? WholeMicroseconds(sent.ToUniversalTime()) : now;
            if (dischargedAt <= admission.AdmittedAt || dischargedAt > now) return ServiceResult<AdmissionDto>.Invalid(DischargeTimeInvalid);

            admission.Status = AdmissionStatus.Discharged;
            admission.DischargedAt = dischargedAt;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.AdmissionDischarged, nameof(Admission), admission.Id,
                new { admission.PatientId, admission.DepartmentId, admission.DischargedAt }, cancellationToken: cancellationToken);
            return await SavedAsync(admission.Id, cancellationToken);
        }

        public async Task<ServiceResult<AdmissionDto>> CancelAsync(int id, CancellationToken cancellationToken = default)
        {
            var admission = await _context.FindAdmissionForUpdateAsync(id, cancellationToken);
            if (admission == null) return NotFound(id);

            var caller = await CurrentStaffAsync(cancellationToken);
            if (!caller.Success) return ServiceResult<AdmissionDto>.Forbidden(caller.Error!);
            var staff = caller.Value!;
            // The nurse who admitted, only while the department is still one of hers (Q-183). A doctor of the department may
            // cancel anyway, so two missing nurses being equal gives nobody more.
            var byAdmittingNurse = admission.AdmittedByNurseId == staff.NurseId && staff.DepartmentIds.Contains(admission.DepartmentId);
            if (!IsDoctorOf(admission, staff) && !byAdmittingNurse)
                return ServiceResult<AdmissionDto>.Forbidden(OnlyDepartmentDoctorOrAdmitterCancels);
            if (admission.Status != AdmissionStatus.Admitted) return ServiceResult<AdmissionDto>.Conflict(NotOpen);

            // Any record keeps the stay, a deleted draft too (Q-180). A new record locks the stay's row, so none starts meanwhile.
            if (await _context.MedicalRecords.AnyAsync(m => m.AdmissionId == id, cancellationToken))
                return ServiceResult<AdmissionDto>.Conflict(HasRecord);

            admission.Status = AdmissionStatus.Cancelled;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.AdmissionCancelled, nameof(Admission), admission.Id,
                new { admission.PatientId, admission.DepartmentId }, cancellationToken: cancellationToken);
            return await SavedAsync(admission.Id, cancellationToken);
        }

        public async Task<ServiceResult<AdmissionDto>> CorrectDischargeAsync(int id, AdmissionDischargeCorrectionDto dto,
            CancellationToken cancellationToken = default)
        {
            var admission = await _context.FindAdmissionForUpdateAsync(id, cancellationToken);
            if (admission == null) return NotFound(id);
            if (admission.Status != AdmissionStatus.Discharged) return ServiceResult<AdmissionDto>.Conflict(NotDischarged);

            // The department before the patient, the order in which an admission locks them, so the two never deadlock.
            if (await _context.FindDepartmentForUpdateAsync(admission.DepartmentId, cancellationToken) == null)
                return ServiceResult<AdmissionDto>.Conflict(DepartmentGone);
            var patient = await _context.FindPatientForUpdateAsync(admission.PatientId, cancellationToken);
            if (patient!.ArchivedAt != null) return ServiceResult<AdmissionDto>.Conflict(PatientRules.Archived);

            var others = _context.Admissions.Where(a => a.PatientId == admission.PatientId && a.Id != admission.Id);
            if (await others.AnyAsync(a => a.Status == AdmissionStatus.Admitted, cancellationToken))
                return ServiceResult<AdmissionDto>.Conflict(HasOpenAdmission);
            if (await others.AnyAsync(a => a.DischargedAt > admission.AdmittedAt, cancellationToken))
                return ServiceResult<AdmissionDto>.Conflict(NotLatestStay);

            var previous = admission.DischargedAt;
            admission.Status = AdmissionStatus.Admitted;
            admission.DischargedAt = null;
            await _context.SaveChangesAsync(cancellationToken);

            // The only place the reason is kept (Q-185); only administrators read the audit log.
            await _audit.LogAsync(AuditActions.AdmissionDischargeCorrected, nameof(Admission), admission.Id,
                new { admission.PatientId, admission.DepartmentId, PreviousDischargedAt = previous, dto.Reason },
                cancellationToken: cancellationToken);
            return await SavedAsync(admission.Id, cancellationToken);
        }

        private static DateTime WholeMicroseconds(DateTime time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

        private static bool IsDoctorOf(Admission admission, Staff staff) =>
            staff.DoctorId != null && staff.DepartmentIds.Contains(admission.DepartmentId);

        private static ServiceResult<AdmissionDto> NotFound(int id) =>
            ServiceResult<AdmissionDto>.NotFound($"Admission with ID {id} not found");

        private async Task<ServiceResult<AdmissionDto>> SavedAsync(int id, CancellationToken cancellationToken) =>
            ServiceResult<AdmissionDto>.Ok((await GetByIdAsync(id, includeCancelled: true, cancellationToken))!);

        /// <summary>The caller's profile and the departments they work in now.</summary>
        private sealed record Staff(int? DoctorId, int? NurseId, IReadOnlyList<int> DepartmentIds);

        /// <summary>
        /// The caller by their linked profile, with the departments of their care team: a doctor's own, a nurse's own and her
        /// active assignment's (Q-140, Q-177). A profile without a department is linked, but works nowhere. An unlinked account is
        /// refused with the reason.
        /// </summary>
        private async Task<ServiceResult<Staff>> CurrentStaffAsync(CancellationToken cancellationToken)
        {
            var subject = _caller.Subject;
            int? doctorId = null, nurseId = null;
            if (_caller.IsInRole(Roles.Doctor))
            {
                doctorId = await _context.Doctors.Where(d => d.User != null && d.User.KeycloakId == subject)
                    .Select(d => (int?)d.Id).FirstOrDefaultAsync(cancellationToken);
                if (doctorId == null) return ServiceResult<Staff>.Forbidden(MedicalRecordService.MedicalRecordService.NotLinkedToDoctor);
            }
            else
            {
                nurseId = await _context.Nurses.Where(n => n.User != null && n.User.KeycloakId == subject)
                    .Select(n => (int?)n.Id).FirstOrDefaultAsync(cancellationToken);
                if (nurseId == null) return ServiceResult<Staff>.Forbidden(MedicalRecordService.MedicalRecordService.NotLinkedToNurse);
            }
            var team = await _careTeams.GetCurrentAsync(cancellationToken); // never null for a linked profile
            return ServiceResult<Staff>.Ok(new Staff(doctorId, nurseId, team!.DepartmentIds));
        }

        private IQueryable<Admission> Visible(bool includeCancelled) =>
            _context.Admissions.AsNoTracking().Where(a => includeCancelled || a.Status != AdmissionStatus.Cancelled);

        private static IQueryable<AdmissionDto> Project(IQueryable<Admission> query) =>
            query.Select(a => new AdmissionDto
            {
                Id = a.Id,
                PatientId = a.PatientId,
                PatientName = a.Patient!.FirstName + " " + a.Patient.LastName,
                DepartmentId = a.DepartmentId,
                ResponsibleDoctorId = a.ResponsibleDoctorId,
                ResponsibleDoctorName = a.ResponsibleDoctor!.FirstName + " " + a.ResponsibleDoctor.LastName,
                Type = a.Type,
                Status = a.Status,
                AdmittedAt = a.AdmittedAt,
                DischargedAt = a.DischargedAt
            });
    }
}
