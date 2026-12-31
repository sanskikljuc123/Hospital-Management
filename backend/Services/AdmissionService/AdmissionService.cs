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
        public const string DischargeBeforeTransfer = "The discharge must be after the last transfer";
        public const string OnlyDepartmentDoctorTransfers = "Only a doctor of the patient's current department can transfer the patient";
        public const string AlreadyInDepartment = "The patient is already in this department";
        public const string DoctorNotOfNewDepartment = "The responsible doctor must work in the new department";
        public const string TransferredWithoutTimeZone = "transferredAt must include a time zone: end it with Z (UTC) or an offset such as +01:00";
        public const string TransferOutsideLast24Hours = "The transfer time must be within the last 24 hours";
        public const string TransferTooEarly = "The transfer must be after the admission and the last transfer";
        public const string TransferNotBeforeDischarge = "The transfer must be before the discharge";
        public const string TransferBeforeLastEntry =
            "The transfer must be after the last change of the responsible doctor and the last medical record of the stay";
        public const string OnlyDepartmentDoctorChangesDoctor =
            "Only a doctor of the patient's current department can change the responsible doctor";
        public const string AlreadyResponsible = "This doctor is already responsible for the patient";
        public const string NotOpen = "This admission is already discharged or cancelled";
        public const string OnlyDepartmentDoctorOrAdmitterCancels =
            "Only a doctor of the current department or the nurse who admitted the patient can cancel the admission";
        public const string HasRecord = "The admission has a medical record and cannot be cancelled";
        public const string NotDischarged = "Only a discharged admission can be reopened";
        public const string NotLatestStay = "The patient has a later stay; only the latest discharge can be reopened";
        public const string TransferOfCancelledStay = "The transfer of a cancelled admission cannot be corrected";
        public const string NotInDepartment = "The patient is not in this department";
        public const string NoTransfer = "The admission has no transfer to correct";
        public const string DepartmentGone = "The department of this admission no longer exists";

        /// <summary>How far back an admission (Q-180) or a transfer of an open stay (Q-188) may be entered.</summary>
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
            if (!await WorksInAsync(doctorId, departmentId, cancellationToken))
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

        public async Task<ServiceResult<AdmissionDto>> TransferAsync(int id, AdmissionTransferDto dto,
            CancellationToken cancellationToken = default)
        {
            var (admission, refused) = await StayOfDoctorAsync(id, OnlyDepartmentDoctorTransfers, missedTransfer: dto.TransferredAt != null, cancellationToken);
            if (admission == null) return refused!;

            // The new department's row is locked after the stay's, so a delete of it waits and then sees the open stay; one that came first is seen here (R-160).
            var departmentId = dto.DepartmentId!.Value;
            if (departmentId == admission.DepartmentId) return ServiceResult<AdmissionDto>.Invalid(AlreadyInDepartment);
            if (await _context.FindDepartmentForUpdateAsync(departmentId, cancellationToken) == null)
                return ServiceResult<AdmissionDto>.Invalid($"Department with ID {departmentId} not found");
            // A transfer missed until after the discharge is entered on the closed stay, which stays closed (Q-209). The patient's
            // row is locked last, as in an admission, so an archive at the same moment waits or is seen here.
            var discharged = admission.Status == AdmissionStatus.Discharged;
            // Rule mutant accepted: operand removed `discharged` : a patient with an open stay cannot be archived (PatientServiceImp.ArchiveAsync), so the check never refuses an open stay
            if (discharged && (await _context.FindPatientForUpdateAsync(admission.PatientId, cancellationToken))!.ArchivedAt != null)
                return ServiceResult<AdmissionDto>.Conflict(PatientRules.Archived);
            var doctorId = dto.ResponsibleDoctorId!.Value;
            if (!await WorksInAsync(doctorId, departmentId, cancellationToken))
                return ServiceResult<AdmissionDto>.Invalid(DoctorNotOfNewDepartment);

            var now = UtcNow;
            if (dto.TransferredAt is { Kind: DateTimeKind.Unspecified }) return ServiceResult<AdmissionDto>.Invalid(TransferredWithoutTimeZone);
            var transferredAt = dto.TransferredAt is { } sent ? WholeMicroseconds(sent.ToUniversalTime()) : now;
            // The discharge limits a missed transfer, however long ago it was (Q-210).
            if (discharged)
            {
                if (transferredAt >= admission.DischargedAt) return ServiceResult<AdmissionDto>.Invalid(TransferNotBeforeDischarge);
            }
            else if (transferredAt > now || transferredAt < now - LateEntry) return ServiceResult<AdmissionDto>.Invalid(TransferOutsideLast24Hours);
            if (transferredAt <= admission.AdmittedAt || transferredAt <= await LastTransferAsync(id, cancellationToken))
                return ServiceResult<AdmissionDto>.Invalid(TransferTooEarly);
            // What was done since shows the patient still here (Q-197). A deleted draft does not count, and nothing does after the
            // discharge: a discharge letter would refuse every missed transfer (Q-211).
            if (!discharged && (await _context.AdmissionChanges.AnyAsync(c => c.AdmissionId == id && c.ChangedAt >= transferredAt && c.CorrectedAt == null, cancellationToken)
                || await _context.MedicalRecords.AnyAsync(m => m.AdmissionId == id && m.DeletedAt == null && m.CreatedAt >= transferredAt, cancellationToken)))
                return ServiceResult<AdmissionDto>.Invalid(TransferBeforeLastEntry);

            var change = ChangeTo(admission, departmentId, doctorId, transferredAt);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.AdmissionTransferred, nameof(Admission), admission.Id,
                new { admission.PatientId, change.FromDepartmentId, admission.DepartmentId, admission.ResponsibleDoctorId, TransferredAt = transferredAt },
                cancellationToken: cancellationToken);
            return await SavedAsync(admission.Id, cancellationToken);
        }

        public async Task<ServiceResult<AdmissionDto>> ChangeResponsibleDoctorAsync(int id, AdmissionResponsibleDoctorDto dto,
            CancellationToken cancellationToken = default)
        {
            var (admission, refused) = await StayOfDoctorAsync(id, OnlyDepartmentDoctorChangesDoctor, missedTransfer: false, cancellationToken);
            if (admission == null) return refused!;

            var doctorId = dto.ResponsibleDoctorId!.Value;
            if (doctorId == admission.ResponsibleDoctorId) return ServiceResult<AdmissionDto>.Invalid(AlreadyResponsible);
            if (!await WorksInAsync(doctorId, admission.DepartmentId, cancellationToken))
                return ServiceResult<AdmissionDto>.Invalid(DoctorNotOfDepartment);

            var change = ChangeTo(admission, admission.DepartmentId, doctorId, UtcNow);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.AdmissionResponsibleDoctorChanged, nameof(Admission), admission.Id,
                new { admission.PatientId, admission.DepartmentId, change.FromDoctorId, admission.ResponsibleDoctorId },
                cancellationToken: cancellationToken);
            return await SavedAsync(admission.Id, cancellationToken);
        }

        public async Task<ServiceResult<AdmissionDto>> DischargeAsync(int id, AdmissionDischargeDto dto,
            CancellationToken cancellationToken = default)
        {
            var (admission, refused) = await StayOfDoctorAsync(id, OnlyDepartmentDoctorDischarges, missedTransfer: false, cancellationToken);
            if (admission == null) return refused!;

            var now = UtcNow;
            if (dto.DischargedAt is { Kind: DateTimeKind.Unspecified }) return ServiceResult<AdmissionDto>.Invalid(DischargedWithoutTimeZone);
            var dischargedAt = dto.DischargedAt is { } sent ? WholeMicroseconds(sent.ToUniversalTime()) : now;
            if (dischargedAt <= admission.AdmittedAt || dischargedAt > now) return ServiceResult<AdmissionDto>.Invalid(DischargeTimeInvalid);
            if (dischargedAt <= await LastTransferAsync(id, cancellationToken)) return ServiceResult<AdmissionDto>.Invalid(DischargeBeforeTransfer);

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

        public async Task<ServiceResult<AdmissionDto>> CorrectTransferAsync(int id, AdmissionTransferCorrectionDto dto,
            CancellationToken cancellationToken = default)
        {
            var admission = await _context.FindAdmissionForUpdateAsync(id, cancellationToken);
            if (admission == null) return NotFound(id);
            if (admission.Status == AdmissionStatus.Cancelled) return ServiceResult<AdmissionDto>.Conflict(TransferOfCancelledStay);
            // The request names the wrong department, so sent twice it never undoes the transfer before (R-165).
            if (dto.DepartmentId != admission.DepartmentId) return ServiceResult<AdmissionDto>.Conflict(NotInDepartment);
            // By id, the order of entry: a change of doctor may have the same time as the transfer before it.
            var transfer = await _context.AdmissionChanges
                .Where(c => c.AdmissionId == admission.Id && c.CorrectedAt == null && c.FromDepartmentId != c.ToDepartmentId)
                .OrderByDescending(c => c.Id).FirstOrDefaultAsync(cancellationToken);
            if (transfer == null) return ServiceResult<AdmissionDto>.Conflict(NoTransfer);
            // An open stay never returns to a deleted department; for a discharged one the correction only ends an access.
            if (admission.Status == AdmissionStatus.Admitted
                && await _context.FindDepartmentForUpdateAsync(transfer.FromDepartmentId, cancellationToken) == null)
                return ServiceResult<AdmissionDto>.Conflict(DepartmentGone);

            // The changes of doctor made in the wrong department are undone with the transfer to it.
            var undone = await _context.AdmissionChanges
                .Where(c => c.AdmissionId == admission.Id && c.CorrectedAt == null && c.Id >= transfer.Id).ToListAsync(cancellationToken);
            var now = UtcNow;
            foreach (var change in undone) change.CorrectedAt = now;
            var (wrongDepartmentId, wrongDoctorId) = (admission.DepartmentId, admission.ResponsibleDoctorId);
            admission.DepartmentId = transfer.FromDepartmentId;
            admission.ResponsibleDoctorId = transfer.FromDoctorId;
            await _context.SaveChangesAsync(cancellationToken);

            // The only place that shows the correction and its reason (Q-196); only administrators read the audit log.
            await _audit.LogAsync(AuditActions.AdmissionTransferCorrected, nameof(Admission), admission.Id,
                new
                {
                    admission.PatientId, FromDepartmentId = wrongDepartmentId, admission.DepartmentId, FromDoctorId = wrongDoctorId,
                    admission.ResponsibleDoctorId, TransferredAt = transfer.ChangedAt, dto.Reason
                }, cancellationToken: cancellationToken);
            return await SavedAsync(admission.Id, cancellationToken);
        }

        private static DateTime WholeMicroseconds(DateTime time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

        /// <summary>
        /// The open stay, or for a <paramref name="missedTransfer"/> also a discharged one (Q-209), its row locked, for a linked
        /// doctor of its current department; otherwise the refusal.
        /// </summary>
        private async Task<(Admission? Stay, ServiceResult<AdmissionDto>? Refused)> StayOfDoctorAsync(int id, string onlyDepartmentDoctor,
            bool missedTransfer, CancellationToken cancellationToken)
        {
            var admission = await _context.FindAdmissionForUpdateAsync(id, cancellationToken);
            if (admission == null) return (null, NotFound(id));
            var caller = await CurrentStaffAsync(cancellationToken);
            if (!caller.Success) return (null, ServiceResult<AdmissionDto>.Forbidden(caller.Error!));
            if (!IsDoctorOf(admission, caller.Value!)) return (null, ServiceResult<AdmissionDto>.Forbidden(onlyDepartmentDoctor));
            if (admission.Status != AdmissionStatus.Admitted && !(missedTransfer && admission.Status == AdmissionStatus.Discharged))
                return (null, ServiceResult<AdmissionDto>.Conflict(NotOpen));
            return (admission, null);
        }

        private Task<bool> WorksInAsync(int doctorId, int departmentId, CancellationToken cancellationToken) =>
            _context.Doctors.AnyAsync(d => d.Id == doctorId && d.DepartmentId == departmentId, cancellationToken);

        /// <summary>When the patient last moved to another department; null, which refuses no time, when they never did.</summary>
        private Task<DateTime?> LastTransferAsync(int id, CancellationToken cancellationToken) =>
            _context.AdmissionChanges.Where(c => c.AdmissionId == id && c.FromDepartmentId != c.ToDepartmentId && c.CorrectedAt == null)
                .MaxAsync(c => (DateTime?)c.ChangedAt, cancellationToken);

        /// <summary>Gives the stay its new department and doctor and keeps what it had before.</summary>
        private AdmissionChange ChangeTo(Admission admission, int departmentId, int doctorId, DateTime changedAt)
        {
            var change = new AdmissionChange
            {
                AdmissionId = admission.Id,
                FromDepartmentId = admission.DepartmentId,
                ToDepartmentId = departmentId,
                FromDoctorId = admission.ResponsibleDoctorId,
                ChangedAt = changedAt
            };
            _context.AdmissionChanges.Add(change);
            admission.DepartmentId = departmentId;
            admission.ResponsibleDoctorId = doctorId;
            return change;
        }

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
            // A linked nurse without a department and without an active assignment has no team: she works nowhere (Q-140 4).
            var team = await _careTeams.GetCurrentAsync(cancellationToken);
            return ServiceResult<Staff>.Ok(new Staff(doctorId, nurseId, team?.DepartmentIds ?? Array.Empty<int>()));
        }

        private IQueryable<Admission> Visible(bool includeCancelled) =>
            _context.Admissions.AsNoTracking().Where(a => includeCancelled || a.Status != AdmissionStatus.Cancelled);

        private IQueryable<AdmissionDto> Project(IQueryable<Admission> query)
        {
            // Compared by the linked account in the caller's role, so an account that admitted as staff and is a patient's
            // now, or an administrator's, gets no (Q-205).
            var subject = _caller.Subject;
            var asDoctor = subject != null && _caller.IsInRole(Roles.Doctor);
            var asNurse = subject != null && _caller.IsInRole(Roles.Nurse);
            return query.Select(a => new AdmissionDto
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
                DischargedAt = a.DischargedAt,
                AdmittedByMe = (asDoctor && a.AdmittedByDoctor!.User!.KeycloakId == subject)
                    || (asNurse && a.AdmittedByNurse!.User!.KeycloakId == subject),
                // A change of doctor within the department is no move, and a corrected one is not shown (Q-196).
                Transfers = a.Changes.Where(c => c.FromDepartmentId != c.ToDepartmentId && c.CorrectedAt == null).OrderBy(c => c.ChangedAt)
                    .Select(c => new AdmissionTransferredDto
                    {
                        FromDepartmentId = c.FromDepartmentId,
                        ToDepartmentId = c.ToDepartmentId,
                        TransferredAt = c.ChangedAt
                    }).ToList()
            });
        }
    }
}
