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
        public const string OnlyRecordDoctorSigns = "Only the doctor named on the record can sign it";
        public const string OnlyAuthorDeletes = "Only the doctor who wrote the draft can delete it";
        public const string NurseOnlyVitalsAndNotes = "A nurse can change only vital signs and notes";
        public const string NurseOnlyOwnDepartment = "A nurse can write only records of visits in her department";
        public const string NurseOnlyOwnDepartmentStay = "A nurse can write only records of stays in her department";
        public const string DoctorOnlyOwnDepartmentStay = "Only a doctor of the patient's current department can write a record on the admission";
        public const string OnlyStarterOrDoctorDeletes = "Only the nurse who started the draft or the record's doctor can delete it";
        public const string NotLinkedToDoctor = "This account is not linked to a doctor profile";
        public const string NotLinkedToNurse = "This account is not linked to a nurse profile";
        public const string VisitHasDraft = "This visit already has a draft medical record";
        public const string StayHasDraft = "The doctor already has a draft medical record for this admission";
        public const string StayCancelled = "A medical record cannot be written on a cancelled admission";
        public const string OneSourceRequired = "A medical record needs exactly one source: an appointment or an admission";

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
            var teamPatients = _context.PatientIdsOf(team);
            var query = Visible(includeDrafts: true)
                .Where(m => teamPatients.Contains(m.PatientId));
            if (patientId.HasValue) query = query.Where(m => m.PatientId == patientId.Value);
            return await Project(query.OrderByDescending(m => m.CreatedAt)).ToListAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<MedicalRecordDto>> GetOfPatientForStaffAsync(int patientId,
            CancellationToken cancellationToken = default) =>
            await Project(Visible(includeDrafts: true).Where(m => m.PatientId == patientId).OrderByDescending(m => m.CreatedAt))
                .ToListAsync(cancellationToken);

        public async Task<IReadOnlyList<MedicalRecordDto>> GetSignedOfPatientAsync(int patientId,
            CancellationToken cancellationToken = default) =>
            (await Project(Visible(includeDrafts: false).Where(m => m.PatientId == patientId).OrderByDescending(m => m.CreatedAt))
                .ToListAsync(cancellationToken)).Select(WithoutNurse).ToList();

        public async Task<int?> GetPatientIdAsync(int id, bool staffView, CancellationToken cancellationToken = default)
        {
            // Staff see drafts and the history of deleted drafts (Q-135); a patient only their signed records (R-101).
            var records = staffView
                ? _context.MedicalRecords.AsNoTracking()
                : Visible(includeDrafts: false);
            return await records.Where(m => m.Id == id).Select(m => (int?)m.PatientId).FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<MedicalRecordDto?> GetByIdAsync(int id, bool includeDrafts = true, CancellationToken cancellationToken = default)
        {
            var record = await Project(Visible(includeDrafts).Where(m => m.Id == id)).FirstOrDefaultAsync(cancellationToken);
            // Without drafts is the patient's view: the vital signs, not the nurse who wrote them (Q-161).
            return includeDrafts || record == null ? record : WithoutNurse(record);
        }

        /// <summary>The patient's view of a signed record: a nurse who edited last is not named (Q-161, R-101).</summary>
        private static MedicalRecordDto WithoutNurse(MedicalRecordDto record)
        {
            // An addendum by a nurse is shown as the role "Nurse", without her name or id (Q-165, R-148).
            foreach (var addendum in record.Addenda.Where(a => a.AuthorNurseId != null))
            {
                addendum.AuthorNurseId = null;
                addendum.AuthorName = null;
            }
            if (record.LastEditedByNurseId == null) return record;
            record.LastEditedByNurseId = null;
            record.LastEditedByName = null;
            record.LastEditedByRole = null;
            return record;
        }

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
                    r.Revision, r.Diagnosis, r.Treatment, r.Notes,
                    r.SystolicMmHg, r.DiastolicMmHg, r.PulseBpm, r.TemperatureC, r.SpO2Percent, r.WeightKg,
                    r.ChangedFields, r.EditedByDoctorId, r.EditedByNurseId,
                    EditedByDoctorName = r.EditedByDoctor == null ? null : r.EditedByDoctor.FirstName + " " + r.EditedByDoctor.LastName,
                    // Stryker disable once Conditional : equivalent; the nurse's name is read only for a version without a doctor, which has a nurse (CK_MedicalRecordRevisions_OneEditor)
                    EditedByNurseName = r.EditedByNurse == null ? null : r.EditedByNurse.FirstName + " " + r.EditedByNurse.LastName,
                    r.EditedByUserName, r.EditedAt
                })
                .ToListAsync(cancellationToken);

            return revisions.Select(r => new MedicalRecordRevisionDto
            {
                Revision = r.Revision,
                Diagnosis = r.Diagnosis,
                Treatment = r.Treatment,
                Notes = r.Notes,
                SystolicMmHg = r.SystolicMmHg,
                DiastolicMmHg = r.DiastolicMmHg,
                PulseBpm = r.PulseBpm,
                TemperatureC = r.TemperatureC,
                SpO2Percent = r.SpO2Percent,
                WeightKg = r.WeightKg,
                ChangedFields = r.ChangedFields.Length == 0 ? Array.Empty<string>() : r.ChangedFields.Split(','),
                EditedByDoctorId = r.EditedByDoctorId,
                EditedByDoctorName = r.EditedByDoctorName,
                EditedByNurseId = r.EditedByNurseId,
                // Exactly one editor per version (CK_MedicalRecordRevisions_OneEditor, Q-162).
                EditedByName = r.EditedByDoctorId != null ? r.EditedByDoctorName : r.EditedByNurseName,
                EditedByRole = r.EditedByDoctorId != null ? Roles.Doctor : Roles.Nurse,
                EditedByUserName = r.EditedByUserName,
                EditedAt = r.EditedAt
            }).ToList();
        }

        public async Task<ServiceResult<RecordEditor>> GetCurrentEditorAsync(CareTeam? team, CancellationToken cancellationToken = default)
        {
            var subject = _currentUser.Subject;
            if (_currentUser.IsInRole(Roles.Doctor))
            {
                // Stryker disable once Conditional : equivalent; KeycloakId is required, so no account matches a null subject
                var doctorId = subject == null ? null : await _context.Doctors.AsNoTracking()
                    .Where(d => d.User != null && d.User.KeycloakId == subject)
                    .Select(d => (int?)d.Id).FirstOrDefaultAsync(cancellationToken);
                return doctorId is { } doctor
                    ? ServiceResult<RecordEditor>.Ok(RecordEditor.Doctor(doctor))
                    : ServiceResult<RecordEditor>.Forbidden(NotLinkedToDoctor);
            }
            // Stryker disable once Conditional : equivalent; KeycloakId is required, so no account matches a null subject
            var nurseId = subject == null ? null : await _context.Nurses.AsNoTracking()
                .Where(n => n.User != null && n.User.KeycloakId == subject)
                .Select(n => (int?)n.Id).FirstOrDefaultAsync(cancellationToken);
            return nurseId is { } nurse
                ? ServiceResult<RecordEditor>.Ok(RecordEditor.Nurse(nurse, team?.DepartmentIds ?? Array.Empty<int>()))
                : ServiceResult<RecordEditor>.Forbidden(NotLinkedToNurse);
        }

        public Task<ServiceResult<MedicalRecordDto>> CreateAsync(MedicalRecordCreateDto dto, int doctorId,
            CancellationToken cancellationToken = default) =>
            CreateAsync(dto, RecordEditor.Doctor(doctorId), cancellationToken);

        public async Task<ServiceResult<MedicalRecordDto>> CreateAsync(MedicalRecordCreateDto dto, RecordEditor editor,
            CancellationToken cancellationToken = default)
        {
            var patient = await _context.Patients.AsNoTracking().Where(p => p.Id == dto.PatientId)
                .Select(p => new { p.ArchivedAt }).FirstOrDefaultAsync(cancellationToken);
            if (patient == null)
                return ServiceResult<MedicalRecordDto>.Invalid($"Patient with ID {dto.PatientId} not found");
            // No new record for an archived patient; existing records can still be amended (Q-095 J).
            if (patient.ArchivedAt != null) return ServiceResult<MedicalRecordDto>.Conflict(PatientRules.Archived);
            var now = _time.GetUtcNow().UtcDateTime;
            // Exactly one source, a visit or a stay (Q-131, Q-179); the API's model validation refuses both and neither first.
            if (dto.AppointmentId.HasValue == dto.AdmissionId.HasValue)
                return ServiceResult<MedicalRecordDto>.Invalid(OneSourceRequired);
            var (source, refused) = dto.AppointmentId is { } appointmentId
                ? await VisitSourceAsync(appointmentId, dto, editor, now, cancellationToken)
                : await StaySourceAsync(dto.AdmissionId!.Value, dto, editor, cancellationToken);
            if (refused != null) return refused;

            // Every new record starts as a draft; only signing makes it final (Q-131, R-100). Its source names its doctor,
            // also when a nurse starts it (Q-158, Q-179).
            var record = new MedicalRecord
            {
                PatientId = dto.PatientId,
                DoctorId = source!.DoctorId,
                AppointmentId = dto.AppointmentId,
                AdmissionId = dto.AdmissionId,
                StayDepartmentId = source.StayDepartmentId,
                Diagnosis = dto.Diagnosis,
                Treatment = dto.Treatment,
                Notes = dto.Notes,
                Status = MedicalRecordStatus.Draft,
                CreatedAt = now
            };
            CopyVitals(dto, record);
            // Revision 1 is the record as created; it is saved in the same transaction as the record.
            record.Revisions.Add(NewRevision(1, record, Array.Empty<string>(), editor, now));
            _context.MedicalRecords.Add(record);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.MedicalRecordCreated, nameof(MedicalRecord), record.Id,
                new { record.PatientId, record.DoctorId, CreatedByNurseId = editor.NurseId }, cancellationToken: cancellationToken);

            return ServiceResult<MedicalRecordDto>.Ok((await GetByIdAsync(record.Id, cancellationToken: cancellationToken))!);
        }

        /// <summary>What a new record takes from its visit or stay: its doctor, and a stay's department.</summary>
        private sealed record RecordSource(int DoctorId, int? StayDepartmentId);

        /// <summary>The visit a new record documents, or the refusal.</summary>
        private async Task<(RecordSource? Source, ServiceResult<MedicalRecordDto>? Refused)> VisitSourceAsync(int appointmentId,
            MedicalRecordCreateDto dto, RecordEditor editor, DateTime now, CancellationToken cancellationToken)
        {
            // The appointment's row is locked first, so a status change or a second draft at the same moment waits for
            // this record, or this record sees that change (A-006, AppointmentLocking, R-122).
            var appointment = await _context.FindAppointmentForUpdateAsync(appointmentId, cancellationToken);

            if (editor.NurseId.HasValue)
            {
                // A nurse writes for a visit of this patient with any doctor (400 otherwise)...
                if (appointment == null || appointment.PatientId != dto.PatientId)
                    return (null, ServiceResult<MedicalRecordDto>.Invalid($"Appointment with ID {appointmentId} not found for this patient"));
                // ...only in her departments (Q-158, R-144)...
                if (!InDepartments(appointment.DepartmentId, editor))
                    return (null, ServiceResult<MedicalRecordDto>.Forbidden(NurseOnlyOwnDepartment));
                // ...and never a diagnosis or a treatment (Q-159, R-140).
                if (dto.Diagnosis != null || dto.Treatment != null)
                    return (null, ServiceResult<MedicalRecordDto>.Forbidden(NurseOnlyVitalsAndNotes));
            }
            // A doctor attaches a record only to an appointment of this patient with this doctor (400)...
            else if (appointment == null || appointment.PatientId != dto.PatientId || appointment.DoctorId != editor.DoctorId)
                return (null, ServiceResult<MedicalRecordDto>.Invalid(
                    $"Appointment with ID {appointmentId} not found for this patient and doctor"));

            // ...and only to a visit that can have taken place: started, not cancelled, not missed (R-053, 409).
            if (appointment.ScheduledAt > now
                || appointment.Status is AppointmentStatus.Cancelled or AppointmentStatus.NoShow)
                return (null, ServiceResult<MedicalRecordDto>.Conflict(
                    "A medical record can only be attached to an appointment that has started and was not cancelled or missed"));

            // One live draft per visit (Q-158, R-122); the unique index IX_MedicalRecords_AppointmentId_LiveDraft backs it.
            if (await _context.MedicalRecords.AnyAsync(m => m.AppointmentId == appointmentId
                    && m.Status == MedicalRecordStatus.Draft && m.DeletedAt == null, cancellationToken))
                return (null, ServiceResult<MedicalRecordDto>.Conflict(VisitHasDraft));

            return (new RecordSource(appointment.DoctorId, null), null);
        }

        /// <summary>
        /// The stay a new record is written on, or the refusal: every doctor of the patient's current department writes their own
        /// record, and a nurse of it starts one for the doctor responsible now (Q-179). It may start after the discharge too.
        /// </summary>
        private async Task<(RecordSource? Source, ServiceResult<MedicalRecordDto>? Refused)> StaySourceAsync(int admissionId,
            MedicalRecordCreateDto dto, RecordEditor editor, CancellationToken cancellationToken)
        {
            // The stay's row is locked first, so a cancellation or a second draft at the same moment waits for this record, or
            // this record sees it (R-161).
            var admission = await _context.FindAdmissionForUpdateAsync(admissionId, cancellationToken);
            if (admission == null || admission.PatientId != dto.PatientId)
                return (null, ServiceResult<MedicalRecordDto>.Invalid($"Admission with ID {admissionId} not found for this patient"));

            if (editor.NurseId.HasValue)
            {
                if (!InDepartments(admission.DepartmentId, editor))
                    return (null, ServiceResult<MedicalRecordDto>.Forbidden(NurseOnlyOwnDepartmentStay));
                if (dto.Diagnosis != null || dto.Treatment != null)
                    return (null, ServiceResult<MedicalRecordDto>.Forbidden(NurseOnlyVitalsAndNotes));
            }
            else if (!await _context.Doctors.AnyAsync(d => d.Id == editor.DoctorId && d.DepartmentId == admission.DepartmentId,
                         cancellationToken))
                return (null, ServiceResult<MedicalRecordDto>.Forbidden(DoctorOnlyOwnDepartmentStay));

            if (admission.Status == AdmissionStatus.Cancelled)
                return (null, ServiceResult<MedicalRecordDto>.Conflict(StayCancelled));

            // One live draft per stay and doctor; the unique index IX_MedicalRecords_AdmissionId_DoctorId_LiveDraft backs it.
            var doctorId = editor.DoctorId ?? admission.ResponsibleDoctorId;
            if (await _context.MedicalRecords.AnyAsync(m => m.AdmissionId == admissionId && m.DoctorId == doctorId
                    && m.Status == MedicalRecordStatus.Draft && m.DeletedAt == null, cancellationToken))
                return (null, ServiceResult<MedicalRecordDto>.Conflict(StayHasDraft));

            return (new RecordSource(doctorId, admission.DepartmentId), null);
        }

        public Task<ServiceResult<MedicalRecordDto>> UpdateAsync(int id, MedicalRecordUpdateDto dto, int doctorId,
            CancellationToken cancellationToken = default) =>
            UpdateAsync(id, dto, RecordEditor.Doctor(doctorId), cancellationToken);

        public async Task<ServiceResult<MedicalRecordDto>> UpdateAsync(int id, MedicalRecordUpdateDto dto, RecordEditor editor,
            CancellationToken cancellationToken = default)
        {
            var record = await _context.FindMedicalRecordForUpdateAsync(id, cancellationToken);
            if (record == null || record.DeletedAt != null) return NotFound(id);
            // A signed record never changes (R-100).
            if (record.Status == MedicalRecordStatus.Signed) return ServiceResult<MedicalRecordDto>.Conflict(SignedCannotChange);
            // A nurse writes only drafts of visits and stays in her departments (R-144, R-159).
            if (editor.NurseId.HasValue && !await _context.IsInDepartmentsOfAsync(record, editor, cancellationToken))
                return ServiceResult<MedicalRecordDto>.Forbidden(OutsideDepartments(record));

            var lastRevision = await CurrentRevisionAsync(id, cancellationToken);
            // Only the revision the editor saw may be overwritten (R-056).
            if (dto.Revision != lastRevision) return ServiceResult<MedicalRecordDto>.Conflict(StaleRevision);

            // A nurse never writes, changes or clears the doctor's diagnosis or treatment; the same values sent back are
            // accepted, so a full-body save works (Q-159, R-140, R-141).
            if (editor.NurseId.HasValue && (record.Diagnosis != dto.Diagnosis || record.Treatment != dto.Treatment))
                return ServiceResult<MedicalRecordDto>.Forbidden(NurseOnlyVitalsAndNotes);

            var changedFields = ChangedFields(record, dto);
            // Nothing changed: no new revision, no audit entry.
            if (changedFields.Count == 0) return ServiceResult<MedicalRecordDto>.Ok((await GetByIdAsync(id, cancellationToken: cancellationToken))!);

            var now = _time.GetUtcNow().UtcDateTime;
            record.Diagnosis = dto.Diagnosis;
            record.Treatment = dto.Treatment;
            record.Notes = dto.Notes;
            CopyVitals(dto, record);
            record.UpdatedAt = now;
            // Exactly one latest editor, a doctor or a nurse (Q-162).
            record.LastEditedByDoctorId = editor.DoctorId;
            record.LastEditedByNurseId = editor.NurseId;

            // The new version is saved in the same transaction as the change, so an edit cannot exist
            // without its trail. A concurrent edit that takes the same number fails on the unique index.
            _context.MedicalRecordRevisions.Add(NewRevision(lastRevision + 1, record, changedFields, editor, now));
            await _context.SaveChangesAsync(cancellationToken);

            // The audit log records which fields changed and who changed them, never the clinical content or a vital sign.
            await _audit.LogAsync(AuditActions.MedicalRecordUpdated, nameof(MedicalRecord), record.Id,
                new
                {
                    record.PatientId, Revision = lastRevision + 1, ChangedFields = changedFields,
                    EditedByDoctorId = editor.DoctorId, EditedByNurseId = editor.NurseId
                },
                cancellationToken: cancellationToken);

            return ServiceResult<MedicalRecordDto>.Ok((await GetByIdAsync(id, cancellationToken: cancellationToken))!);
        }

        /// <summary>The names of the fields <paramref name="dto"/> changes, in a fixed order.</summary>
        private static List<string> ChangedFields(MedicalRecord record, MedicalRecordUpdateDto dto)
        {
            var changed = new List<string>();
            if (record.Diagnosis != dto.Diagnosis) changed.Add(nameof(record.Diagnosis));
            if (record.Treatment != dto.Treatment) changed.Add(nameof(record.Treatment));
            if (record.Notes != dto.Notes) changed.Add(nameof(record.Notes));
            if (record.SystolicMmHg != dto.SystolicMmHg) changed.Add(nameof(record.SystolicMmHg));
            if (record.DiastolicMmHg != dto.DiastolicMmHg) changed.Add(nameof(record.DiastolicMmHg));
            if (record.PulseBpm != dto.PulseBpm) changed.Add(nameof(record.PulseBpm));
            if (record.TemperatureC != dto.TemperatureC) changed.Add(nameof(record.TemperatureC));
            if (record.SpO2Percent != dto.SpO2Percent) changed.Add(nameof(record.SpO2Percent));
            if (record.WeightKg != dto.WeightKg) changed.Add(nameof(record.WeightKg));
            return changed;
        }

        private static void CopyVitals(MedicalRecordVitalsDto dto, MedicalRecord record)
        {
            record.SystolicMmHg = dto.SystolicMmHg;
            record.DiastolicMmHg = dto.DiastolicMmHg;
            record.PulseBpm = dto.PulseBpm;
            record.TemperatureC = dto.TemperatureC;
            record.SpO2Percent = dto.SpO2Percent;
            record.WeightKg = dto.WeightKg;
        }

        private static bool InDepartments(int? departmentId, RecordEditor editor) =>
            departmentId is { } department && editor.DepartmentIds.Contains(department);

        /// <summary>The refusal of a nurse who works in another department than the record's.</summary>
        internal static string OutsideDepartments(MedicalRecord record) =>
            record.AdmissionId == null ? NurseOnlyOwnDepartment : NurseOnlyOwnDepartmentStay;

        public async Task<ServiceResult<MedicalRecordDto>> SignAsync(int id, MedicalRecordSignDto dto, int doctorId,
            CancellationToken cancellationToken = default)
        {
            var record = await _context.FindMedicalRecordForUpdateAsync(id, cancellationToken);
            if (record == null || record.DeletedAt != null) return NotFound(id);
            if (record.Status == MedicalRecordStatus.Signed) return ServiceResult<MedicalRecordDto>.Conflict(AlreadySigned);

            // The doctor named on a stay's record signs it, whoever is responsible for the stay now (Q-179, R-159).
            if (record.AdmissionId != null)
            {
                if (record.DoctorId != doctorId) return ServiceResult<MedicalRecordDto>.Forbidden(OnlyRecordDoctorSigns);
            }
            // Only the doctor of the visit the record documents signs it (point 3 of the plan, R-100).
            else if (await AppointmentDoctorIdAsync(record, cancellationToken) != doctorId)
                return ServiceResult<MedicalRecordDto>.Forbidden(OnlyAppointmentDoctorSigns);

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

        public Task<ServiceResult<bool>> DeleteDraftAsync(int id, int doctorId, CancellationToken cancellationToken = default) =>
            DeleteDraftAsync(id, RecordEditor.Doctor(doctorId), cancellationToken);

        public async Task<ServiceResult<bool>> DeleteDraftAsync(int id, RecordEditor editor, CancellationToken cancellationToken = default)
        {
            var record = await _context.FindMedicalRecordForUpdateAsync(id, cancellationToken);
            if (record == null || record.DeletedAt != null)
                return ServiceResult<bool>.NotFound($"Medical record with ID {id} not found");
            if (record.Status == MedicalRecordStatus.Signed) return ServiceResult<bool>.Conflict(SignedCannotBeDeleted);
            if (editor.NurseId is { } nurseId)
            {
                // The nurse who started the draft, while its visit or stay is in her departments.
                var startedByHer = await _context.MedicalRecordRevisions.AnyAsync(
                    r => r.MedicalRecordId == id && r.Revision == 1 && r.EditedByNurseId == nurseId, cancellationToken);
                if (!startedByHer || !await _context.IsInDepartmentsOfAsync(record, editor, cancellationToken))
                    return ServiceResult<bool>.Forbidden(OnlyStarterOrDoctorDeletes);
            }
            else if (record.DoctorId != editor.DoctorId) return ServiceResult<bool>.Forbidden(OnlyAuthorDeletes);

            // Hidden, not erased: the draft and its revisions stay for staff (Q-135, R-105).
            record.DeletedAt = _time.GetUtcNow().UtcDateTime;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.MedicalRecordDraftDeleted, nameof(MedicalRecord), record.Id,
                new { record.PatientId, DeletedByDoctorId = editor.DoctorId, DeletedByNurseId = editor.NurseId },
                cancellationToken: cancellationToken);
            return ServiceResult<bool>.Ok(true);
        }

        private async Task<int?> AppointmentDoctorIdAsync(MedicalRecord record, CancellationToken cancellationToken) =>
            await _context.Appointments.AsNoTracking()
                .Where(a => a.Id == record.AppointmentId)
                .Select(a => (int?)a.DoctorId)
                .FirstOrDefaultAsync(cancellationToken);

        private static ServiceResult<MedicalRecordDto> NotFound(int id) =>
            ServiceResult<MedicalRecordDto>.NotFound($"Medical record with ID {id} not found");

        /// <summary>The record's current revision; 1 for a record that was never edited.</summary>
        private async Task<int> CurrentRevisionAsync(int id, CancellationToken cancellationToken) =>
            await _context.MedicalRecordRevisions
                .Where(r => r.MedicalRecordId == id)
                .MaxAsync(r => (int?)r.Revision, cancellationToken) ?? 1;

        private MedicalRecordRevision NewRevision(int revision, MedicalRecord record, IEnumerable<string> changedFields,
            RecordEditor editor, DateTime at) => new()
            {
                MedicalRecordId = record.Id,
                Revision = revision,
                Diagnosis = record.Diagnosis,
                Treatment = record.Treatment,
                Notes = record.Notes,
                SystolicMmHg = record.SystolicMmHg,
                DiastolicMmHg = record.DiastolicMmHg,
                PulseBpm = record.PulseBpm,
                TemperatureC = record.TemperatureC,
                SpO2Percent = record.SpO2Percent,
                WeightKg = record.WeightKg,
                ChangedFields = string.Join(',', changedFields),
                EditedByDoctorId = editor.DoctorId,
                EditedByNurseId = editor.NurseId,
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
                AdmissionId = m.AdmissionId,
                Diagnosis = m.Diagnosis,
                Treatment = m.Treatment,
                Notes = m.Notes,
                SystolicMmHg = m.SystolicMmHg,
                DiastolicMmHg = m.DiastolicMmHg,
                PulseBpm = m.PulseBpm,
                TemperatureC = m.TemperatureC,
                SpO2Percent = m.SpO2Percent,
                WeightKg = m.WeightKg,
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
                LastEditedByNurseId = m.LastEditedByNurseId,
                LastEditedByName = m.LastEditedByDoctor != null
                    ? m.LastEditedByDoctor.FirstName + " " + m.LastEditedByDoctor.LastName
                    : m.LastEditedByNurse != null ? m.LastEditedByNurse.FirstName + " " + m.LastEditedByNurse.LastName : null,
                LastEditedByRole = m.LastEditedByDoctorId != null ? Roles.Doctor
                    : m.LastEditedByNurseId != null ? Roles.Nurse : null,
                Revision = m.Revisions.Max(r => (int?)r.Revision) ?? 1,
                // Oldest first, after the signed content they correct (Q-163, R-146).
                Addenda = m.Addenda.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => new MedicalRecordAddendumDto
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
                    CreatedAt = a.CreatedAt,
                    // Stryker disable once Conditional : equivalent in a query; EF propagates the null of a missing request to its id
                    CorrectionRequestId = a.CorrectionRequest == null ? null : a.CorrectionRequest.Id
                }).ToList()
            });
    }
}
