using System.Data.Common;
using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Services.AuditService;
using Services.CareTeamService;
using Services.Common;

namespace Services.UserService
{
    public class UserService : IUserService
    {
        private static readonly TimeSpan SyncCacheDuration = TimeSpan.FromMinutes(5);

        private readonly ApplicationDbContext _context;
        private readonly ICurrentUserContext _currentUser;
        private readonly IAuditService _audit;
        private readonly IMemoryCache _cache;
        private readonly ICareTeamService _careTeams;
        private readonly TimeProvider _time;

        public UserService(ApplicationDbContext context, ICurrentUserContext currentUser, IAuditService audit, IMemoryCache cache,
            ICareTeamService careTeams, TimeProvider time)
        {
            _context = context;
            _currentUser = currentUser;
            _audit = audit;
            _cache = cache;
            _careTeams = careTeams;
            _time = time;
        }

        private static string CacheKey(string subject) => $"user-sync:{subject}";

        public async Task<bool> SyncCurrentUserAsync(CancellationToken cancellationToken = default)
        {
            var subject = _currentUser.Subject;
            if (string.IsNullOrEmpty(subject)) return true; // nothing to mirror (e.g. anonymous endpoint)

            // Avoid a database round trip on every request: once a session has been synced,
            // trust that for a few minutes. Deactivation evicts the entry on this instance.
            var session = _currentUser.SessionId ?? string.Empty;
            if (_cache.TryGetValue(CacheKey(subject), out string? syncedSession) && syncedSession == session)
                return true;

            // Not tracked, so the locked read below sees what a concurrent request has saved (R-164).
            var known = await _context.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.KeycloakId == subject, cancellationToken);
            var user = known == null ? await TryCreateProfileAsync(subject, cancellationToken) : null;
            if (user == null)
            {
                // Known already, or created first by a concurrent request of the same user.
                // Stryker disable once NullCoalescing : the query finds the id of the same profile; known only saves the round trip
                var id = known?.Id ?? await _context.Users.Where(u => u.KeycloakId == subject).Select(u => u.Id).FirstAsync(cancellationToken);
                user = await RecordSignInAsync(id, cancellationToken);
                if (!user.IsActive) return false;
            }

            // Every first request of a new session tries the link, also one that waited while another recorded the login,
            // so its own answer already shows the link (Q-105): the row lock lets only one of them link. After the commit
            // above: an admin's link locks the profile row before the user row, so holding both here could deadlock.
            if (known == null || known.LastSessionId != _currentUser.SessionId)
            {
                await TryAutoLinkPatientAsync(user, cancellationToken);
                await TryAutoLinkNurseAsync(user, cancellationToken);
                await TryAutoLinkDoctorAsync(user, cancellationToken);
            }

            return await CacheIfStillActiveAsync(user.Id, subject, session, cancellationToken);
        }

        /// <summary>
        /// Trusts the session for the next minutes, unless the account was deactivated since the sync read it (R-007).
        /// Written while the row is locked: a deactivation either waits and then evicts the entry, or is seen here.
        /// </summary>
        private async Task<bool> CacheIfStillActiveAsync(int id, string subject, string session, CancellationToken cancellationToken)
        {
            // Stryker disable once Boolean : equivalent; the work below always sets the value or throws
            var active = false;
            await _context.InOwnTransactionAsync(async () =>
            {
                // Stryker disable once Statement : the in-memory database of the unit tests has no row locks; covered by AccountStateTests (B-0871)
                await _context.FindUserForUpdateAsync(id, cancellationToken);
                // Read again: the user tracked by this request keeps the values from before the lock.
                active = await _context.Users.Where(u => u.Id == id).Select(u => u.IsActive).SingleAsync(cancellationToken);
                if (active) _cache.Set(CacheKey(subject), session, SyncCacheDuration);
            }, cancellationToken);
            return active;
        }

        /// <summary>
        /// Creates the profile of a first sign-in; it and its two audit entries are saved together or not at all (R-164).
        /// Null when a concurrent request of the same user created the profile first.
        /// </summary>
        private async Task<User?> TryCreateProfileAsync(string subject, CancellationToken cancellationToken)
        {
            var user = new User { KeycloakId = subject, CreatedAt = DateTime.UtcNow };
            CopyFromToken(user);
            StartSession(user);
            _context.Users.Add(user);
            var profileSaved = false;
            try
            {
                await _context.InOwnTransactionAsync(async () =>
                {
                    await _context.SaveChangesAsync(cancellationToken);
                    profileSaved = true;
                    await _audit.LogAsync(AuditActions.UserProvisioned, nameof(User), user.Id,
                        new { user.UserName, user.Role }, cancellationToken: cancellationToken);
                    await LogLoginAsync(user, cancellationToken);
                }, cancellationToken);
                return user;
            }
            catch (DbUpdateException) when (!profileSaved)
            {
                _context.Entry(user).State = EntityState.Detached;
                return null;
            }
        }

        /// <summary>
        /// Copies the token to an existing profile and records the login of a new session. The row is locked, so only one
        /// of the first requests of a session records it, and the session is saved with its audit entry or not at all
        /// (R-164). A deactivated profile is returned unchanged.
        /// </summary>
        private async Task<User> RecordSignInAsync(int id, CancellationToken cancellationToken)
        {
            User user = null!;
            await _context.InOwnTransactionAsync(async () =>
            {
                user = (await _context.FindUserForUpdateAsync(id, cancellationToken))!; // users are never deleted
                if (!user.IsActive) return;

                CopyFromToken(user);
                var isLogin = user.LastSessionId != _currentUser.SessionId;
                if (isLogin) StartSession(user);
                await _context.SaveChangesAsync(cancellationToken);
                if (isLogin) await LogLoginAsync(user, cancellationToken);
            }, cancellationToken);
            return user;
        }

        private void CopyFromToken(User user)
        {
            user.UserName = _currentUser.UserName ?? user.KeycloakId;
            user.Email = _currentUser.Email;
            user.FirstName = _currentUser.FirstName;
            user.LastName = _currentUser.LastName;
            user.Role = Roles.All.FirstOrDefault(_currentUser.IsInRole);
        }

        private void StartSession(User user)
        {
            user.LastLoginAt = DateTime.UtcNow;
            user.LastSessionId = _currentUser.SessionId;
        }

        private Task LogLoginAsync(User user, CancellationToken cancellationToken) =>
            _audit.LogAsync(AuditActions.UserLogin, nameof(User), user.Id,
                new { user.Role, SessionId = _currentUser.SessionId }, cancellationToken: cancellationToken);

        /// <summary>
        /// Links a patient account to its patient record at sign-in (RISK_REGISTER Q-105): only a token with the Patient
        /// role and no other hospital role, a verified email, no patient link yet, no link removed by an admin
        /// (<see cref="User.PatientAutoLinkBlocked"/>), and an active, unlinked patient with the same email. The patient
        /// row is locked and checked again, as in <see cref="LinkAsync"/> (Q-085). If the link cannot be saved, the
        /// request goes on unlinked and the next sign-in tries again; nothing is audited (R-093).
        /// </summary>
        private async Task TryAutoLinkPatientAsync(User user, CancellationToken cancellationToken)
        {
            if (user.PatientAutoLinkBlocked || !_currentUser.EmailVerified) return;
            if (!_currentUser.IsInRole(Roles.Patient)
                || Roles.All.Any(role => role != Roles.Patient && _currentUser.IsInRole(role))) return;
            if (string.IsNullOrWhiteSpace(user.Email)) return;
            if (await _context.Patients.AnyAsync(p => p.UserId == user.Id, cancellationToken)) return;

            // Patient emails are stored trimmed and in lower case, and are unique (Q-053): at most one candidate.
            var email = user.Email.Trim().ToLowerInvariant();
            var candidateId = await _context.Patients
                .Where(p => p.Email == email)
                .Select(p => (int?)p.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidateId is not int patientId) return;

            try
            {
                await _context.InOwnTransactionAsync(async () =>
                {
                    // Checked on the locked row: an archived or already linked patient gets no new link (Q-095 E, F-01.4),
                    // and neither does one whose email changed since the query above (Q-085).
                    var patient = await _context.FindPatientForUpdateAsync(patientId, cancellationToken);
                    if (patient is not { UserId: null, ArchivedAt: null }) return;
                    if (!SameEmail(user.Email, patient.Email)) return;
                    patient.UserId = user.Id;
                    await _context.SaveChangesAsync(cancellationToken);
                    await _audit.LogAsync(AuditActions.UserAutoLinked, nameof(User), user.Id,
                        new { PatientId = patient.Id }, cancellationToken: cancellationToken);
                }, cancellationToken);
            }
            catch (DbUpdateException)
            {
                ForgetFailedAutoLink();
            }
            catch (DbException)
            {
                ForgetFailedAutoLink(); // e.g. the row lock could not be taken
            }
        }

        /// <summary>
        /// Links a nurse account to the nurse profile an administrator created with its email (Q-146): only a token with
        /// the Nurse role and no other hospital role, a verified email, an account with no doctor, nurse or patient link,
        /// no nurse link removed by an admin (<see cref="User.NurseAutoLinkBlocked"/>), and an unlinked profile with the
        /// same email. The profile row is locked and checked again (R-128). If the link cannot be saved, the request goes
        /// on unlinked, nothing is audited and the next sign-in tries again.
        /// </summary>
        private async Task TryAutoLinkNurseAsync(User user, CancellationToken cancellationToken)
        {
            if (user.NurseAutoLinkBlocked || !_currentUser.EmailVerified) return;
            if (!_currentUser.IsInRole(Roles.Nurse)
                || Roles.All.Any(role => role != Roles.Nurse && _currentUser.IsInRole(role))) return;
            if (string.IsNullOrWhiteSpace(user.Email)) return;
            if (await _context.Doctors.AnyAsync(d => d.UserId == user.Id, cancellationToken)
                || await _context.Nurses.AnyAsync(n => n.UserId == user.Id, cancellationToken)
                || await _context.Patients.AnyAsync(p => p.UserId == user.Id, cancellationToken)) return;

            // Nurse emails are stored trimmed and in lower case, and are unique (Q-146 1): at most one candidate.
            var nurseEmail = user.Email.Trim().ToLowerInvariant();
            var candidateId = await _context.Nurses
                .Where(n => n.Email == nurseEmail)
                .Select(n => (int?)n.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidateId is not int nurseId) return;

            try
            {
                await _context.InOwnTransactionAsync(async () =>
                {
                    // Checked on the locked row: a profile linked or given another email since the query above gets no
                    // link (R-128).
                    var nurse = await _context.FindNurseForUpdateAsync(nurseId, cancellationToken);
                    if (nurse is not { UserId: null }) return;
                    // Stryker disable once Statement : the query above chose this row by the same email; only a concurrent email edit on PostgreSQL makes them differ (R-128, race not unit-testable)
                    if (!SameEmail(user.Email, nurse.Email)) return;
                    nurse.UserId = user.Id;
                    await _context.SaveChangesAsync(cancellationToken);
                    await _audit.LogAsync(AuditActions.UserAutoLinked, nameof(User), user.Id,
                        new { NurseId = nurse.Id }, cancellationToken: cancellationToken);
                }, cancellationToken);
            }
            catch (DbUpdateException)
            {
                ForgetFailedAutoLink();
            }
            catch (DbException)
            {
                ForgetFailedAutoLink(); // e.g. the row lock could not be taken
            }
        }

        /// <summary>
        /// Links a doctor account to the doctor profile an administrator created with its email (Q-147), as for nurses:
        /// only a token with the Doctor role and no other hospital role, a verified email, an account with no doctor or
        /// nurse link (a patient link is allowed: a doctor may be a patient too), no doctor link removed by an admin
        /// (<see cref="User.DoctorAutoLinkBlocked"/>), and an unlinked profile with the same email. The profile row is
        /// locked and checked again (R-134). If the link cannot be saved, the request goes on unlinked, nothing is audited
        /// and the next sign-in tries again.
        /// </summary>
        private async Task TryAutoLinkDoctorAsync(User user, CancellationToken cancellationToken)
        {
            if (user.DoctorAutoLinkBlocked || !_currentUser.EmailVerified) return;
            if (!_currentUser.IsInRole(Roles.Doctor)
                || Roles.All.Any(role => role != Roles.Doctor && _currentUser.IsInRole(role))) return;
            if (string.IsNullOrWhiteSpace(user.Email)) return;
            if (await _context.Doctors.AnyAsync(d => d.UserId == user.Id, cancellationToken)
                || await _context.Nurses.AnyAsync(n => n.UserId == user.Id, cancellationToken)) return;

            // Doctor emails are stored trimmed and in lower case, and are unique (Q-147): at most one candidate.
            var doctorEmail = user.Email.Trim().ToLowerInvariant();
            var candidateId = await _context.Doctors
                .Where(d => d.Email == doctorEmail)
                .Select(d => (int?)d.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidateId is not int doctorId) return;

            try
            {
                await _context.InOwnTransactionAsync(async () =>
                {
                    // Checked on the locked row: a profile linked or given another email since the query above gets no
                    // link (R-134).
                    var doctor = await _context.FindDoctorForUpdateAsync(doctorId, cancellationToken);
                    if (doctor is not { UserId: null }) return;
                    // Stryker disable once Statement : the query above chose this row by the same email; only a concurrent email edit on PostgreSQL makes them differ (R-134, race not unit-testable)
                    if (!SameEmail(user.Email, doctor.Email)) return;
                    doctor.UserId = user.Id;
                    await _context.SaveChangesAsync(cancellationToken);
                    await _audit.LogAsync(AuditActions.UserAutoLinked, nameof(User), user.Id,
                        new { DoctorId = doctor.Id }, cancellationToken: cancellationToken);
                }, cancellationToken);
            }
            catch (DbUpdateException)
            {
                ForgetFailedAutoLink();
            }
            catch (DbException)
            {
                ForgetFailedAutoLink(); // e.g. the row lock could not be taken
            }
        }

        /// <summary>
        /// The transaction is rolled back when disposed; the unsaved link and its audit entry are forgotten too, so no
        /// later save of this request stores them (R-093).
        /// </summary>
        private void ForgetFailedAutoLink() => _context.ChangeTracker.Clear();

        public async Task<CurrentUserDto?> GetCurrentAsync(CancellationToken cancellationToken = default)
        {
            var subject = _currentUser.Subject;
            if (subject == null) return null;
            var user = await Query<CurrentUserDto>().FirstOrDefaultAsync(u => u.KeycloakId == subject, cancellationToken);
            if (user == null) return null;
            // The departments every rule of the API uses for the caller, so the pages offer what the API accepts (Q-204).
            var team = await _careTeams.GetCurrentAsync(cancellationToken);
            user.DepartmentIds = team?.DepartmentIds ?? Array.Empty<int>();
            return user;
        }

        public async Task<int?> GetCurrentPatientIdAsync(CancellationToken cancellationToken = default)
        {
            var subject = _currentUser.Subject;
            if (subject == null) return null;
            return await _context.Patients
                .Where(p => p.User != null && p.User.KeycloakId == subject)
                .Select(p => (int?)p.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<int?> GetCurrentDoctorIdAsync(CancellationToken cancellationToken = default)
        {
            var subject = _currentUser.Subject;
            if (subject == null) return null;
            return await _context.Doctors
                .Where(d => d.User != null && d.User.KeycloakId == subject)
                .Select(d => (int?)d.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<UserDto>> GetAllAsync(CancellationToken cancellationToken = default) =>
            await Query().OrderBy(u => u.UserName).ToListAsync(cancellationToken);

        public async Task<UserDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            await Query().FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

        public async Task<ServiceResult<UserStatusResultDto>> SetActiveAsync(int id, bool isActive, CancellationToken cancellationToken = default)
        {
            var user = await _context.Users.FindAsync(new object[] { id }, cancellationToken);
            if (user == null) return ServiceResult<UserStatusResultDto>.NotFound($"User with ID {id} not found");
            if (!isActive && user.KeycloakId == _currentUser.Subject)
                return ServiceResult<UserStatusResultDto>.Invalid("You cannot deactivate your own account");

            if (user.IsActive != isActive)
            {
                user.IsActive = isActive;
                await _context.SaveChangesAsync(cancellationToken);
                _cache.Remove(CacheKey(user.KeycloakId));
                await _audit.LogAsync(isActive ? AuditActions.UserActivated : AuditActions.UserDeactivated,
                    nameof(User), user.Id, new { user.UserName }, cancellationToken: cancellationToken);
            }

            var answer = await Query<UserStatusResultDto>().FirstAsync(u => u.Id == id, cancellationToken);
            // Counted after the save: it waits for a booking in progress, which is then counted (R-174).
            answer.FutureAppointments = await FutureAppointmentsAsync(answer.DoctorId, cancellationToken);
            return ServiceResult<UserStatusResultDto>.Ok(answer);
        }

        /// <summary>Appointments of this doctor that are Scheduled or Confirmed and have not started (R-055).</summary>
        private async Task<int> FutureAppointmentsAsync(int? doctorId, CancellationToken cancellationToken)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            return await _context.Appointments.CountAsync(a => a.DoctorId == doctorId && a.ScheduledAt > now
                && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed), cancellationToken);
        }

        public async Task<ServiceResult<UserDto>> LinkAsync(int id, UserLinkDto link, CancellationToken cancellationToken = default)
        {
            var user = await _context.Users.FindAsync(new object[] { id }, cancellationToken);
            if (user == null)
                return ServiceResult<UserDto>.NotFound($"User with ID {id} not found");

            // Without its account a departed doctor would take appointments again (Q-219, R-173).
            if (!user.IsActive && link.DoctorId != await _context.Doctors.Where(d => d.UserId == id).Select(d => (int?)d.Id)
                    .FirstOrDefaultAsync(cancellationToken))
                return ServiceResult<UserDto>.Conflict(DeactivatedDoctorLink);

            // As for nurses (Q-147 3, 4): locked, so an email change of the profile waits for the link (R-134).
            Doctor? doctor = null;
            if (link.DoctorId.HasValue)
            {
                doctor = await _context.FindDoctorForUpdateAsync(link.DoctorId.Value, cancellationToken);
                if (doctor == null) return ServiceResult<UserDto>.Invalid($"Doctor with ID {link.DoctorId} not found");
                if (doctor.UserId.HasValue && doctor.UserId != id)
                    return ServiceResult<UserDto>.Conflict($"Doctor with ID {link.DoctorId} is already linked to another user");
                // A link the account already has is kept as it is, also one made before these rules (Q-147 4); a new one
                // needs a doctor's account, by the role of its last sign-in, with the profile's email.
                if (doctor.UserId != id)
                {
                    if (user.Role != Roles.Doctor)
                        return ServiceResult<UserDto>.Conflict(DoctorRoleRequired);
                    if (!SameEmail(user.Email, doctor.Email))
                        return ServiceResult<UserDto>.Conflict(DoctorEmailMismatch);
                }
            }

            // As for doctors (Q-139 1): the profile exists and belongs to no other account. As for patients, the account's
            // email must be the profile's (Q-146); locked, so an email change of the profile waits for the link (R-128).
            Nurse? nurse = null;
            if (link.NurseId.HasValue)
            {
                nurse = await _context.FindNurseForUpdateAsync(link.NurseId.Value, cancellationToken);
                if (nurse == null) return ServiceResult<UserDto>.Invalid($"Nurse with ID {link.NurseId} not found");
                if (nurse.UserId.HasValue && nurse.UserId != id)
                    return ServiceResult<UserDto>.Conflict($"Nurse with ID {link.NurseId} is already linked to another user");
                // Only a nurse's account takes a nurse profile (Q-146, product owner 2026-12-15): the role of its last sign-in.
                if (user.Role != Roles.Nurse)
                    return ServiceResult<UserDto>.Conflict(NurseRoleRequired);
                if (!SameEmail(user.Email, nurse.Email))
                    return ServiceResult<UserDto>.Conflict(NurseEmailMismatch);
            }

            Patient? patient = null;
            if (link.PatientId.HasValue)
            {
                // Locked, so a change of this patient's email waits for the link and then sees it (Q-085).
                patient = await _context.FindPatientForUpdateAsync(link.PatientId.Value, cancellationToken);
                if (patient == null) return ServiceResult<UserDto>.Invalid($"Patient with ID {link.PatientId} not found");
                if (patient.UserId.HasValue && patient.UserId != id)
                    return ServiceResult<UserDto>.Conflict($"Patient with ID {link.PatientId} is already linked to another user");
                // An archived patient keeps an existing link but gets no new one (Q-095 E).
                if (patient.ArchivedAt != null && patient.UserId != id)
                    return ServiceResult<UserDto>.Conflict(PatientRules.Archived);
                // R-008: the account must belong to the patient, judged by the email both carry (Q-065 … Q-069). An
                // account without an email is refused too; the answer names neither email (R-017).
                if (!SameEmail(user.Email, patient.Email))
                    return ServiceResult<UserDto>.Conflict(EmailMismatch);
            }

            // Each user owns at most one doctor, one nurse and one patient record: drop the old links first.
            // Saved separately so the unique indexes never see two rows for the same user.
            var hadDoctorLink = false;
            foreach (var d in await _context.Doctors.Where(d => d.UserId == id).ToListAsync(cancellationToken))
            {
                d.UserId = null;
                hadDoctorLink = true;
            }
            var hadNurseLink = false;
            foreach (var n in await _context.Nurses.Where(n => n.UserId == id).ToListAsync(cancellationToken))
            {
                n.UserId = null;
                hadNurseLink = true;
            }
            var hadPatientLink = false;
            foreach (var p in await _context.Patients.Where(p => p.UserId == id).ToListAsync(cancellationToken))
            {
                p.UserId = null;
                hadPatientLink = true;
            }

            // A removed patient link stays removed: no link at sign-in until an admin links a patient again (Q-105).
            if (patient != null) user.PatientAutoLinkBlocked = false;
            else if (hadPatientLink) user.PatientAutoLinkBlocked = true;
            // The same for a nurse link (Q-146 3, R-126).
            if (nurse != null) user.NurseAutoLinkBlocked = false;
            else if (hadNurseLink) user.NurseAutoLinkBlocked = true;
            // And for a doctor link (Q-147 3, R-131).
            if (doctor != null) user.DoctorAutoLinkBlocked = false;
            else if (hadDoctorLink) user.DoctorAutoLinkBlocked = true;

            // Inside a write request the request transaction already covers both saves (TransactionalWriteFilter);
            // only open one when called on its own.
            // Stryker disable once Conditional,Equality : the in-memory database of the unit tests ignores transactions; the only caller runs inside TransactionalWriteFilter, covered by UserLinkTests
            await using var ownTransaction = _context.Database.CurrentTransaction == null
                ? await _context.Database.BeginTransactionAsync(cancellationToken)
                : null;
            // Stryker disable once Statement : the first save frees the unique UserId index before the second; only PostgreSQL enforces that index, unit tests cannot see it
            await _context.SaveChangesAsync(cancellationToken);
            if (doctor != null) doctor.UserId = id;
            if (nurse != null) nurse.UserId = id;
            if (patient != null) patient.UserId = id;
            await _context.SaveChangesAsync(cancellationToken);
            // Stryker disable once Equality,Statement : no own transaction inside a request (TransactionalWriteFilter); the in-memory database ignores it
            if (ownTransaction != null) await ownTransaction.CommitAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.UserLinked, nameof(User), id,
                new { link.DoctorId, link.PatientId, link.NurseId }, cancellationToken: cancellationToken);

            return ServiceResult<UserDto>.Ok((await GetByIdAsync(id, cancellationToken))!);
        }

        /// <summary>The 409 detail of a refused patient link (Q-066).</summary>
        public const string EmailMismatch = "The account's email does not match the patient's email.";

        /// <summary>The 409 detail of a refused nurse link (Q-146).</summary>
        public const string NurseEmailMismatch = "The account's email does not match the nurse's email.";
        public const string NurseRoleRequired = "Only an account with the Nurse role can be linked to a nurse.";

        /// <summary>The 409 details of a refused doctor link (Q-147).</summary>
        public const string DoctorEmailMismatch = "The account's email does not match the doctor's email.";
        public const string DoctorRoleRequired = "Only an account with the Doctor role can be linked to a doctor.";

        /// <summary>The 409 detail when the doctor link of a deactivated account would change (Q-219).</summary>
        public const string DeactivatedDoctorLink = "Reactivate the account before changing its doctor link.";

        /// <summary>
        /// Both emails trimmed and in lower case, as patient emails are stored (Q-053). An account without an email never
        /// matches (Q-067); a patient always has one (required since Q-053), and a missing one would not match either.
        /// </summary>
        private static bool SameEmail(string? accountEmail, string? patientEmail) =>
            !string.IsNullOrWhiteSpace(accountEmail)
            && string.Equals(accountEmail.Trim().ToLowerInvariant(), patientEmail?.Trim().ToLowerInvariant(), StringComparison.Ordinal);

        private IQueryable<UserDto> Query() => Query<UserDto>();

        private IQueryable<TUser> Query<TUser>() where TUser : UserDto, new() =>
            _context.Users.AsNoTracking().Select(u => new TUser
            {
                Id = u.Id,
                KeycloakId = u.KeycloakId,
                UserName = u.UserName,
                Email = u.Email,
                FirstName = u.FirstName,
                LastName = u.LastName,
                Role = u.Role,
                IsActive = u.IsActive,
                CreatedAt = u.CreatedAt,
                LastLoginAt = u.LastLoginAt,
                DoctorId = _context.Doctors.Where(d => d.UserId == u.Id).Select(d => (int?)d.Id).FirstOrDefault(),
                PatientId = _context.Patients.Where(p => p.UserId == u.Id).Select(p => (int?)p.Id).FirstOrDefault(),
                NurseId = _context.Nurses.Where(n => n.UserId == u.Id).Select(n => (int?)n.Id).FirstOrDefault()
            });
    }
}
