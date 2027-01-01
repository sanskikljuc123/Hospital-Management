using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.CareTeamService;
using Services.Common;

namespace Services.EmergencyAccessService
{
    public class EmergencyAccessService : IEmergencyAccessService
    {
        public const string OtherNeedsText = "With the reason Other, describe it in 10 to 200 characters other than spaces";
        public const string TextOnlyWithOther = "A description is given only with the reason Other";
        public const string InCareTeam = "This patient is already in your care team";
        public const string AlreadyHeld = "You already have emergency access to this patient";
        public const string LimitReached = "You already have 3 active emergency accesses";
        public const string EndedByAdministrator =
            "An administrator ended your emergency access to this patient. You can open a new one 24 hours after it was ended.";
        public const string AlreadyEnded = "This emergency access has already ended";

        /// <summary>Exactly 24 hours, no extension (Q-170).</summary>
        public static readonly TimeSpan Duration = TimeSpan.FromHours(24);
        /// <summary>At most this many active accesses per person (Q-173).</summary>
        public const int MaxActive = 3;
        private const int MinTextCharacters = 10;
        private const int MaxTextCharacters = 200;

        private readonly ApplicationDbContext _context;
        private readonly ICurrentUserContext _caller;
        private readonly IAuditService _audit;
        private readonly ICareTeamService _careTeams;
        private readonly TimeProvider _time;

        public EmergencyAccessService(ApplicationDbContext context, ICurrentUserContext caller, IAuditService audit,
            ICareTeamService careTeams, TimeProvider time)
        {
            _context = context;
            _caller = caller;
            _audit = audit;
            _careTeams = careTeams;
            _time = time;
        }

        private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

        public async Task<ServiceResult<EmergencyAccessGrantDto>> GrantAsync(EmergencyAccessCreateDto dto,
            CancellationToken cancellationToken = default)
        {
            // The holder is found by the profile of their role, not by their care team: a nurse without a department may
            // open access too (Q-170). The profile's row is locked, so two grants at the same moment are counted one after
            // the other (R-155).
            var holder = await LockHolderAsync(cancellationToken);
            if (holder.Refusal != null) return ServiceResult<EmergencyAccessGrantDto>.Forbidden(holder.Refusal);

            // Model validation has refused a missing patient or reason.
            var reason = dto.Reason!.Value;
            var reasonError = ReasonError(reason, dto.ReasonText);
            if (reasonError != null) return ServiceResult<EmergencyAccessGrantDto>.Invalid(reasonError);

            var patientId = dto.PatientId!.Value;
            var patient = await _context.Patients.AsNoTracking().Where(p => p.Id == patientId)
                .Select(p => new { p.ArchivedAt }).FirstOrDefaultAsync(cancellationToken);
            if (patient == null) return ServiceResult<EmergencyAccessGrantDto>.NotFound($"Patient with ID {patientId} not found");
            if (patient.ArchivedAt != null) return ServiceResult<EmergencyAccessGrantDto>.Conflict(PatientRules.Archived);

            // The team reads without emergency access; it is not counted as one (Q-170).
            var team = await _careTeams.GetCurrentAsync(cancellationToken);
            if (team != null && await _careTeams.IncludesPatientAsync(team, patientId, cancellationToken))
                return ServiceResult<EmergencyAccessGrantDto>.Conflict(InCareTeam);

            // Whole microseconds, as PostgreSQL stores them: the answer shows the end that is stored.
            var now = UtcNow;
            now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
            var active = Active(holder.UserId, now);
            if (await active.AnyAsync(g => g.PatientId == patientId, cancellationToken))
                return ServiceResult<EmergencyAccessGrantDto>.Conflict(AlreadyHeld);
            // After the check above, never before it: an end that commits between the two is then still seen here (R-155).
            if (await EndedByAnotherSince(holder, patientId, now - Duration).AnyAsync(cancellationToken))
                return ServiceResult<EmergencyAccessGrantDto>.Conflict(EndedByAdministrator);
            if (await active.CountAsync(cancellationToken) >= MaxActive)
                return ServiceResult<EmergencyAccessGrantDto>.Conflict(LimitReached);

            var grant = new EmergencyAccessGrant
            {
                HolderUserId = holder.UserId,
                DoctorId = holder.DoctorId,
                NurseId = holder.NurseId,
                PatientId = patientId,
                Reason = reason,
                ReasonText = dto.ReasonText,
                StartsAt = now,
                EndsAt = now + Duration
            };
            _context.EmergencyAccessGrants.Add(grant);
            await _context.SaveChangesAsync(cancellationToken);

            // Who opened which patient, why and until when; never clinical content (Q-172).
            await _audit.LogAsync(AuditActions.EmergencyAccessGranted, nameof(Patient), patientId,
                new { GrantId = grant.Id, Reason = reason.ToString(), grant.ReasonText, grant.EndsAt },
                cancellationToken: cancellationToken);
            return ServiceResult<EmergencyAccessGrantDto>.Ok(ToDto(grant));
        }

        public async Task<EmergencyAccessGrantDto?> GetActiveGrantAsync(int patientId, CancellationToken cancellationToken = default)
        {
            var subject = _caller.Subject;
            // Stryker disable once Conditional : equivalent; KeycloakId is required, so no account matches a null subject
            if (subject == null) return null;
            var now = UtcNow;
            return await _context.EmergencyAccessGrants.AsNoTracking()
                .Where(g => g.PatientId == patientId && g.Holder!.KeycloakId == subject && g.StartsAt <= now && now < g.EndsAt)
                // Only while the holder's account is still linked to the profile that opened it (Q-170, 2026-12-22).
                .Where(g => g.DoctorId != null ? g.Doctor!.UserId == g.HolderUserId : g.Nurse!.UserId == g.HolderUserId)
                .Select(g => new EmergencyAccessGrantDto { Id = g.Id, PatientId = g.PatientId, StartsAt = g.StartsAt, EndsAt = g.EndsAt })
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<int?> GetActiveGrantIdAsync(int patientId, CancellationToken cancellationToken = default) =>
            (await GetActiveGrantAsync(patientId, cancellationToken))?.Id;

        public async Task<ServiceResult<bool>> EndAsync(int grantId, CancellationToken cancellationToken = default)
        {
            // Locked, so the holder and an administrator ending it at the same moment end it once.
            var grant = await _context.FindEmergencyAccessForUpdateAsync(grantId, cancellationToken);
            if (grant == null) return ServiceResult<bool>.Denied();

            var subject = _caller.Subject;
            // Rule mutant accepted: operand removed `subject != null` : KeycloakId is required, so no account matches a null subject
            var byHolder = subject != null && await _context.Users.AnyAsync(
                u => u.Id == grant.HolderUserId && u.KeycloakId == subject, cancellationToken);
            // Anyone else learns nothing, not even that the access exists (R-156).
            if (!byHolder && !_caller.IsInRole(Roles.Admin)) return ServiceResult<bool>.Denied();

            var now = UtcNow;
            if (!IsActive(grant, now)) return ServiceResult<bool>.Conflict(AlreadyEnded);

            // From this instant the access counts no more (it is active only before its end).
            grant.EndsAt = now;
            grant.EndedEarlyAt = now;
            grant.EndedBy = subject;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.EmergencyAccessEnded, nameof(Patient), grant.PatientId,
                new { GrantId = grant.Id, EndedByAdmin = !byHolder }, cancellationToken: cancellationToken);
            // Stryker disable once Boolean : equivalent; the controller reads only the status (EmergencyAccessController answers 204), never the value
            return ServiceResult<bool>.Ok(true);
        }

        public Task AuditReadAsync(int grantId, int patientId, EmergencyRead read, int? recordId,
            CancellationToken cancellationToken = default) =>
            // Which read, never what it returned (Q-172).
            _audit.LogAsync(AuditActions.EmergencyAccessRead, nameof(Patient), patientId,
                new { GrantId = grantId, Read = read.ToString(), RecordId = recordId }, cancellationToken: cancellationToken);

        /// <summary>The error of a reason and its description, or null when they are valid (Q-171).</summary>
        public static string? ReasonError(EmergencyAccessReason reason, string? text)
        {
            if (reason != EmergencyAccessReason.Other) return text == null ? null : TextOnlyWithOther;
            var characters = text?.Count(c => !char.IsWhiteSpace(c)) ?? 0;
            return characters < MinTextCharacters || characters > MaxTextCharacters ? OtherNeedsText : null;
        }

        /// <summary>Active from its first instant until just before its end.</summary>
        private static bool IsActive(EmergencyAccessGrant grant, DateTime now) => grant.StartsAt <= now && now < grant.EndsAt;

        private IQueryable<EmergencyAccessGrant> Active(int holderUserId, DateTime now) =>
            _context.EmergencyAccessGrants.Where(g => g.HolderUserId == holderUserId && g.StartsAt <= now && now < g.EndsAt);

        /// <summary>
        /// The person's accesses to this patient that an administrator, not their holder, ended after this moment (Q-215).
        /// The same account or the same profile is the same person, so linking the profile to a new account lifts nothing.
        /// </summary>
        private IQueryable<EmergencyAccessGrant> EndedByAnotherSince(
            (int UserId, int? DoctorId, int? NurseId, string? Refusal) holder, int patientId, DateTime since)
        {
            var (userId, doctorId, nurseId, _) = holder;
            return _context.EmergencyAccessGrants.Where(g => g.PatientId == patientId && g.EndedEarlyAt > since
                && g.EndedBy != g.Holder!.KeycloakId
                && (g.HolderUserId == userId || (g.DoctorId == doctorId && g.NurseId == nurseId)));
        }

        /// <summary>
        /// The caller's account and doctor or nurse profile, the profile's row locked; a refusal with the reason when the
        /// account is not linked to a profile of its role.
        /// </summary>
        private async Task<(int UserId, int? DoctorId, int? NurseId, string? Refusal)> LockHolderAsync(CancellationToken cancellationToken)
        {
            var subject = _caller.Subject;
            if (_caller.IsInRole(Roles.Doctor))
            {
                // Stryker disable once Conditional : equivalent; KeycloakId is required, so no account matches a null subject
                var doctor = subject == null ? null : await _context.Doctors.AsNoTracking()
                    .Where(d => d.User != null && d.User.KeycloakId == subject)
                    .Select(d => new { d.Id, UserId = d.UserId!.Value }).FirstOrDefaultAsync(cancellationToken);
                if (doctor == null) return (0, null, null, MedicalRecordService.MedicalRecordService.NotLinkedToDoctor);
                // Stryker disable once Statement : only a race shows the lock; EmergencyAccessLimitTests.Grant_TwoAtOnceWhileTwoAreActive_ExactlyOneIsAccepted_ThreeStayActive (Doctor) fails without it on PostgreSQL
                await _context.FindDoctorForUpdateAsync(doctor.Id, cancellationToken);
                return (doctor.UserId, doctor.Id, null, null);
            }
            // Stryker disable once Conditional : equivalent; KeycloakId is required, so no account matches a null subject
            var nurse = subject == null ? null : await _context.Nurses.AsNoTracking()
                .Where(n => n.User != null && n.User.KeycloakId == subject)
                .Select(n => new { n.Id, UserId = n.UserId!.Value }).FirstOrDefaultAsync(cancellationToken);
            if (nurse == null) return (0, null, null, MedicalRecordService.MedicalRecordService.NotLinkedToNurse);
            // Stryker disable once Statement : only a race shows the lock; EmergencyAccessLimitTests.Grant_TwoAtOnceWhileTwoAreActive_ExactlyOneIsAccepted_ThreeStayActive (Nurse) fails without it on PostgreSQL
            await _context.FindNurseForUpdateAsync(nurse.Id, cancellationToken);
            return (nurse.UserId, null, nurse.Id, null);
        }

        private static EmergencyAccessGrantDto ToDto(EmergencyAccessGrant g) => new()
        {
            Id = g.Id, PatientId = g.PatientId, StartsAt = g.StartsAt, EndsAt = g.EndsAt
        };
    }
}
