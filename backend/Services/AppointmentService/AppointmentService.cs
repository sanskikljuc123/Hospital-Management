using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Services.AuditService;
using Services.Common;
using Services.Integrations;

namespace Services.AppointmentService
{
    public class AppointmentService : IAppointmentService
    {
        // Rule mutant accepted: constant +1 `const int MaxDurationMinutes = 480;` : a wider pre-filter of the slot query, whose overlap check decides alone; the longest visit itself is limited by the DTO
        private const int MaxDurationMinutes = 480;
        private const int PatientBookingMinutes = 30;
        private const int PatientUpcomingLimit = 3;
        public const string PatientDurationOnly = "A patient can book only 30-minute appointments";
        public const string PatientLimitReached =
            "You already have 3 upcoming appointments. Cancel one before booking another.";
        /// <summary>The 409 detail for a doctor whose account is deactivated; it never names the account (R-055, Q-219).</summary>
        public const string DoctorTakesNoAppointments = "This doctor takes no new appointments. Choose another doctor.";
        public const string ServiceNotOffered = "This doctor does not offer this service. Choose another service or another doctor.";
        public const string StaleVersion =
            "Someone else changed this appointment in the meantime. Reload it and try again.";

        private readonly ApplicationDbContext _context;
        private readonly ICurrentUserContext _currentUser;
        private readonly IAuditService _audit;
        private readonly INotificationService _notifications;
        private readonly TimeProvider _time;

        public AppointmentService(ApplicationDbContext context, ICurrentUserContext currentUser,
            IAuditService audit, INotificationService notifications, TimeProvider time)
        {
            _context = context;
            _currentUser = currentUser;
            _audit = audit;
            _notifications = notifications;
            _time = time;
        }

        /// <summary>The current time; from <see cref="TimeProvider"/> so tests can fix it.</summary>
        private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

        public async Task<IReadOnlyList<AppointmentDto>> GetAllAsync(int? patientId = null, int? doctorId = null,
            DateTime? from = null, DateTime? to = null, bool open = false, bool doctorInactive = false,
            CancellationToken cancellationToken = default)
        {
            var query = _context.Appointments.AsNoTracking();
            if (patientId.HasValue) query = query.Where(a => a.PatientId == patientId.Value);
            if (doctorId.HasValue) query = query.Where(a => a.DoctorId == doctorId.Value);
            if (from.HasValue) query = query.Where(a => a.ScheduledAt >= from.Value);
            if (to.HasValue) query = query.Where(a => a.ScheduledAt <= to.Value);
            if (open) query = query.Where(a => a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed);
            if (doctorInactive) query = query.Where(a => a.Doctor!.User != null && !a.Doctor.User.IsActive);

            return await Project(query.OrderBy(a => a.ScheduledAt), IsStaff()).ToListAsync(cancellationToken);
        }

        public async Task<AppointmentDto?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
            await Project(_context.Appointments.AsNoTracking().Where(a => a.Id == id), IsStaff()).FirstOrDefaultAsync(cancellationToken);

        public async Task<ServiceResult<AppointmentDto>> CreateAsync(AppointmentCreateDto dto, CancellationToken cancellationToken = default)
        {
            if (dto.ScheduledAt.Kind == DateTimeKind.Unspecified) return MissingTimeZone();
            var scheduledAt = dto.ScheduledAt.ToUniversalTime();
            if (scheduledAt <= UtcNow)
                return ServiceResult<AppointmentDto>.Invalid("An appointment must be scheduled in the future");
            // A patient booking for themselves gets the standard visit only; staff book any length (R-089).
            var patientBooking = IsPatientBookingForThemselves();
            if (patientBooking && dto.DurationMinutes != PatientBookingMinutes)
                return ServiceResult<AppointmentDto>.Invalid(PatientDurationOnly);
            // Locked, so an archive of this patient at the same moment waits and then sees the booking (Q-096, R-084).
            var patient = await _context.FindPatientForUpdateAsync(dto.PatientId, cancellationToken);
            if (patient == null)
                return ServiceResult<AppointmentDto>.Invalid($"Patient with ID {dto.PatientId} not found");
            if (patient.ArchivedAt != null) return ServiceResult<AppointmentDto>.Conflict(PatientRules.Archived);
            // Counted under the patient's lock, so two bookings at once cannot both pass (R-089).
            if (patientBooking && await UpcomingCountAsync(dto.PatientId, cancellationToken) >= PatientUpcomingLimit)
                return ServiceResult<AppointmentDto>.Conflict(PatientLimitReached);

            var error = await ValidateSlotAsync(null, dto.DoctorId, dto.ServiceId, scheduledAt, dto.DurationMinutes, cancellationToken);
            if (error != null) return error;

            var appointment = new Appointment
            {
                PatientId = dto.PatientId,
                DoctorId = dto.DoctorId,
                // The patient joins this department's care team (Q-140 3).
                DepartmentId = await DoctorDepartmentAsync(dto.DoctorId, cancellationToken),
                ServiceId = dto.ServiceId,
                ScheduledAt = scheduledAt,
                DurationMinutes = dto.DurationMinutes,
                EndsAt = scheduledAt.AddMinutes(dto.DurationMinutes),
                Status = AppointmentStatus.Scheduled,
                Reason = dto.Reason,
                CreatedAt = UtcNow,
                CreatedBy = _currentUser.Subject
            };
            _context.Appointments.Add(appointment);
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.AppointmentCreated, nameof(Appointment), appointment.Id,
                new { appointment.PatientId, appointment.DoctorId, appointment.ScheduledAt }, cancellationToken: cancellationToken);
            await _notifications.NotifyAppointmentScheduledAsync(appointment, cancellationToken);

            return ServiceResult<AppointmentDto>.Ok((await GetByIdAsync(appointment.Id, cancellationToken))!);
        }

        public async Task<ServiceResult<AppointmentDto>> UpdateAsync(int id, AppointmentUpdateDto dto, CancellationToken cancellationToken = default)
        {
            var appointment = await _context.FindAppointmentForUpdateAsync(id, cancellationToken);
            if (appointment == null) return ServiceResult<AppointmentDto>.NotFound($"Appointment with ID {id} not found");
            // Compared under the row lock: a save based on an older (or invented) version never overwrites (R-088).
            if (dto.Version != appointment.Version) return ServiceResult<AppointmentDto>.Conflict(StaleVersion);

            if (dto.ScheduledAt.Kind == DateTimeKind.Unspecified) return MissingTimeZone();
            var scheduledAt = dto.ScheduledAt.ToUniversalTime();
            var now = UtcNow;
            var rescheduled = appointment.DoctorId != dto.DoctorId
                || appointment.ServiceId != dto.ServiceId
                || appointment.ScheduledAt != scheduledAt
                || appointment.DurationMinutes != dto.DurationMinutes;
            var before = new { appointment.DoctorId, appointment.ScheduledAt, Status = appointment.Status.ToString() };

            // Completed, NoShow and Cancelled are history: only the notes can still be added to.
            if (IsFinal(appointment.Status))
            {
                if (rescheduled || dto.Status != appointment.Status || dto.Reason != appointment.Reason)
                    return ServiceResult<AppointmentDto>.Conflict(
                        $"A {appointment.Status} appointment cannot be changed; only its notes can be updated");

                appointment.Notes = dto.Notes;
                return await SaveUpdateAsync(appointment, before, cancellationToken);
            }

            // From here the appointment is Scheduled or Confirmed.
            var transitionError = ValidateTransition(appointment, dto.Status, rescheduled, now);
            if (transitionError != null) return transitionError;

            // A documented visit cannot become NoShow (R-053), the same rule as CorrectStatusAsync.
            if (dto.Status == AppointmentStatus.NoShow
                && await _context.MedicalRecords.AnyAsync(m => m.AppointmentId == id, cancellationToken))
                return ServiceResult<AppointmentDto>.Conflict(
                    "The appointment has a medical record; a documented visit cannot be marked as NoShow");

            if (rescheduled)
            {
                // A visit that has started is closed with Completed or NoShow, never moved: moving it back into
                // the future would let it be cancelled, even with a medical record attached (R-053).
                if (appointment.ScheduledAt <= now)
                    return ServiceResult<AppointmentDto>.Conflict(
                        "An appointment that has started cannot be moved; set it to Completed or NoShow");
                if (scheduledAt <= now)
                    return ServiceResult<AppointmentDto>.Invalid("An appointment must be scheduled in the future");
                var slotError = await ValidateSlotAsync(id, dto.DoctorId, dto.ServiceId, scheduledAt, dto.DurationMinutes, cancellationToken);
                if (slotError != null) return slotError;
            }
            // Nobody is told that a visit with a doctor who takes no appointments is confirmed (Q-219); one confirmed before stays.
            else if (dto.Status == AppointmentStatus.Confirmed && appointment.Status != AppointmentStatus.Confirmed
                && await IsInactiveAsync(await DoctorAccountAsync(appointment.DoctorId, cancellationToken), cancellationToken))
                return ServiceResult<AppointmentDto>.Conflict(DoctorTakesNoAppointments);

            // Given to another doctor: the appointment moves to that doctor's department; otherwise it keeps the one it
            // was booked in, even if its doctor has moved since (Q-140 3).
            if (appointment.DoctorId != dto.DoctorId)
                appointment.DepartmentId = await DoctorDepartmentAsync(dto.DoctorId, cancellationToken);
            appointment.DoctorId = dto.DoctorId;
            appointment.ServiceId = dto.ServiceId;
            appointment.ScheduledAt = scheduledAt;
            appointment.DurationMinutes = dto.DurationMinutes;
            appointment.EndsAt = scheduledAt.AddMinutes(dto.DurationMinutes);
            // A moved appointment has to be confirmed again.
            appointment.Status = rescheduled ? AppointmentStatus.Scheduled : dto.Status;
            appointment.Reason = dto.Reason;
            appointment.Notes = dto.Notes;

            return await SaveUpdateAsync(appointment, before, cancellationToken);
        }

        /// <summary>
        /// Allowed status changes for a Scheduled or Confirmed appointment:
        /// Scheduled ⇄ Confirmed at any time; Cancelled only before the start;
        /// Completed (doctor only) and NoShow only once the appointment has started.
        /// A change of time, doctor, service or duration cannot be combined with a final status.
        /// </summary>
        private ServiceResult<AppointmentDto>? ValidateTransition(Appointment appointment, AppointmentStatus target,
            bool rescheduled, DateTime now)
        {
            if (target is AppointmentStatus.Scheduled or AppointmentStatus.Confirmed) return null;

            if (rescheduled)
                return ServiceResult<AppointmentDto>.Conflict(
                    $"An appointment cannot be moved and set to {target} in the same request");

            var started = appointment.ScheduledAt <= now;
            return target switch
            {
                AppointmentStatus.Cancelled when started => ServiceResult<AppointmentDto>.Conflict(
                    "An appointment that has started cannot be cancelled; set it to Completed or NoShow"),
                AppointmentStatus.Completed when !_currentUser.IsInRole(Roles.Doctor) =>
                    ServiceResult<AppointmentDto>.Forbidden("Only a doctor can mark an appointment as Completed"),
                AppointmentStatus.Completed or AppointmentStatus.NoShow when !started =>
                    ServiceResult<AppointmentDto>.Conflict($"An appointment cannot be set to {target} before it starts"),
                _ => null
            };
        }

        public async Task<ServiceResult<AppointmentDto>> CorrectStatusAsync(int id, AppointmentStatusCorrectionDto dto,
            CancellationToken cancellationToken = default)
        {
            var appointment = await _context.FindAppointmentForUpdateAsync(id, cancellationToken);
            if (appointment == null) return ServiceResult<AppointmentDto>.NotFound($"Appointment with ID {id} not found");
            if (!IsFinal(appointment.Status))
                return ServiceResult<AppointmentDto>.Conflict(
                    $"A {appointment.Status} appointment is not final; change it with PUT /api/Appointment/{{id}}");

            var from = appointment.Status;
            var allowed = (from, dto.Status) switch
            {
                (AppointmentStatus.NoShow, AppointmentStatus.Completed) => true,
                (AppointmentStatus.Completed, AppointmentStatus.NoShow) => true,
                (AppointmentStatus.Cancelled, AppointmentStatus.Scheduled) => true,
                _ => false
            };
            if (!allowed)
                return ServiceResult<AppointmentDto>.Conflict(
                    $"A {from} appointment cannot be corrected to {dto.Status}");

            // A documented visit took place: it cannot become a no-show while a medical record belongs to it (R-053).
            if (dto.Status == AppointmentStatus.NoShow
                && await _context.MedicalRecords.AnyAsync(m => m.AppointmentId == id, cancellationToken))
                return ServiceResult<AppointmentDto>.Conflict(
                    "The appointment has a medical record; a documented visit cannot be corrected to NoShow");

            if (dto.Status == AppointmentStatus.Scheduled)
            {
                // Reopening a cancelled appointment is only possible while it can still take place.
                if (appointment.ScheduledAt <= UtcNow)
                    return ServiceResult<AppointmentDto>.Conflict("A cancelled appointment that has already started cannot be reopened");
                // An archived patient gets no future appointment back (Q-096, R-084); locked as in booking.
                var patient = await _context.FindPatientForUpdateAsync(appointment.PatientId, cancellationToken);
                if (patient?.ArchivedAt != null) return ServiceResult<AppointmentDto>.Conflict(PatientRules.Archived);
                var slotError = await ValidateSlotAsync(id, appointment.DoctorId, appointment.ServiceId,
                    appointment.ScheduledAt, appointment.DurationMinutes, cancellationToken);
                if (slotError != null) return slotError;
            }

            appointment.Status = dto.Status;
            appointment.UpdatedAt = UtcNow;
            appointment.Version += 1;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.AppointmentStatusCorrected, nameof(Appointment), appointment.Id,
                new { From = from.ToString(), To = dto.Status.ToString(), dto.Reason }, cancellationToken: cancellationToken);
            await _notifications.NotifyAppointmentUpdatedAsync(appointment, cancellationToken);

            return ServiceResult<AppointmentDto>.Ok((await GetByIdAsync(appointment.Id, cancellationToken))!);
        }

        private static bool IsFinal(AppointmentStatus status) =>
            status is AppointmentStatus.Completed or AppointmentStatus.NoShow or AppointmentStatus.Cancelled;

        public async Task<ServiceResult<AppointmentDto>> CancelAsync(int id, CancellationToken cancellationToken = default)
        {
            var appointment = await _context.FindAppointmentForUpdateAsync(id, cancellationToken);
            if (appointment == null) return ServiceResult<AppointmentDto>.NotFound($"Appointment with ID {id} not found");
            if (IsFinal(appointment.Status))
                return ServiceResult<AppointmentDto>.Conflict($"A {appointment.Status} appointment cannot be cancelled");
            if (appointment.ScheduledAt <= UtcNow)
                return ServiceResult<AppointmentDto>.Conflict(
                    "An appointment that has started cannot be cancelled; set it to Completed or NoShow");

            var before = new { appointment.DoctorId, appointment.ScheduledAt, Status = appointment.Status.ToString() };
            appointment.Status = AppointmentStatus.Cancelled;

            return await SaveUpdateAsync(appointment, before, cancellationToken);
        }

        public const string CompletedIsHistory = "A completed appointment cannot be deleted; it is part of the patient's history.";
        public const string HasMedicalRecords =
            "This appointment has medical records and cannot be deleted; cancel it instead if it has not started";

        public async Task<ServiceResult<bool>> DeleteAsync(int id, CancellationToken cancellationToken = default)
        {
            // Locked like record creation, so a record written at the same moment is either seen here or waits.
            var appointment = await _context.FindAppointmentForUpdateAsync(id, cancellationToken);
            if (appointment == null) return ServiceResult<bool>.NotFound($"Appointment with ID {id} not found");
            // A record keeps the visit it documents, a deleted draft included (Q-134, R-058).
            if (await _context.MedicalRecords.AnyAsync(m => m.AppointmentId == id, cancellationToken))
                return ServiceResult<bool>.Conflict(HasMedicalRecords);
            // The visit took place, also when nobody wrote a record (Q-215, R-170).
            if (appointment.Status == AppointmentStatus.Completed) return ServiceResult<bool>.Conflict(CompletedIsHistory);

            _context.Appointments.Remove(appointment);
            await _context.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(AuditActions.AppointmentDeleted, nameof(Appointment), id,
                new { appointment.PatientId, appointment.DoctorId, appointment.ScheduledAt }, cancellationToken: cancellationToken);
            return ServiceResult<bool>.Ok(true);
        }

        private async Task<ServiceResult<AppointmentDto>> SaveUpdateAsync(Appointment appointment, object before, CancellationToken cancellationToken)
        {
            appointment.UpdatedAt = UtcNow;
            appointment.Version += 1;
            await _context.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(AuditActions.AppointmentUpdated, nameof(Appointment), appointment.Id,
                new
                {
                    Before = before,
                    After = new { appointment.DoctorId, appointment.ScheduledAt, Status = appointment.Status.ToString() }
                }, cancellationToken: cancellationToken);
            await _notifications.NotifyAppointmentUpdatedAsync(appointment, cancellationToken);

            return ServiceResult<AppointmentDto>.Ok((await GetByIdAsync(appointment.Id, cancellationToken))!);
        }

        /// <summary>Only a Patient and no staff role (R-089); the controller lets them book only their own record.</summary>
        private bool IsPatientBookingForThemselves() => _currentUser.IsInRole(Roles.Patient)
            && !_currentUser.IsInRole(Roles.Admin)
            && !_currentUser.IsInRole(Roles.Doctor)
            && !_currentUser.IsInRole(Roles.Nurse);

        private bool IsStaff() => _currentUser.IsInRole(Roles.Admin) || _currentUser.IsInRole(Roles.Doctor) || _currentUser.IsInRole(Roles.Nurse);

        /// <summary>Scheduled or Confirmed and not started: the rule of PatientServiceImp.ArchiveAsync.</summary>
        private async Task<int> UpcomingCountAsync(int patientId, CancellationToken cancellationToken)
        {
            var now = UtcNow;
            return await _context.Appointments.CountAsync(a => a.PatientId == patientId && a.ScheduledAt > now
                && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed), cancellationToken);
        }

        /// <summary>The doctor's department now; null when the doctor has none.</summary>
        private async Task<int?> DoctorDepartmentAsync(int doctorId, CancellationToken cancellationToken) =>
            await _context.Doctors.Where(d => d.Id == doctorId).Select(d => d.DepartmentId).FirstOrDefaultAsync(cancellationToken);

        /// <summary>The account linked to the doctor; null when the doctor has none.</summary>
        private async Task<int?> DoctorAccountAsync(int doctorId, CancellationToken cancellationToken) =>
            await _context.Doctors.Where(d => d.Id == doctorId).Select(d => d.UserId).FirstOrDefaultAsync(cancellationToken);

        /// <summary>
        /// Whether a doctor's account is deactivated; a doctor without an account is not (Q-219). Locked, so a deactivation
        /// at the same moment either waits and then counts this appointment, or is seen here (R-174).
        /// </summary>
        private async Task<bool> IsInactiveAsync(int? accountId, CancellationToken cancellationToken)
        {
            if (accountId == null) return false;
            // Stryker disable once Statement : the in-memory database of the unit tests has no row locks; covered by ConcurrentBookingTests (B-1744)
            await _context.LockUserForShareAsync(accountId.Value, cancellationToken);
            // Read in the database: an account this request already tracks keeps the values from before the lock.
            return await _context.Users.AnyAsync(u => u.Id == accountId && !u.IsActive, cancellationToken);
        }

        /// <summary>Checks the doctor and service exist, the doctor takes appointments, offers the service and is free for the whole slot.</summary>
        private async Task<ServiceResult<AppointmentDto>?> ValidateSlotAsync(int? appointmentId, int doctorId, int? serviceId,
            DateTime start, int durationMinutes, CancellationToken cancellationToken)
        {
            if (!await _context.Doctors.AnyAsync(d => d.Id == doctorId, cancellationToken))
                return ServiceResult<AppointmentDto>.Invalid($"Doctor with ID {doctorId} not found");
            if (await IsInactiveAsync(await DoctorAccountAsync(doctorId, cancellationToken), cancellationToken))
                return ServiceResult<AppointmentDto>.Conflict(DoctorTakesNoAppointments);
            if (serviceId.HasValue && !await _context.Services.AnyAsync(s => s.Id == serviceId.Value, cancellationToken))
                return ServiceResult<AppointmentDto>.Invalid($"Service with ID {serviceId} not found");
            // An appointment keeps the doctor and service it already has, also when the doctor stopped offering it (R-139).
            if (serviceId.HasValue
                && !await _context.DoctorServices.AnyAsync(ds => ds.DoctorId == doctorId && ds.ServiceId == serviceId, cancellationToken)
                && !await _context.Appointments.AnyAsync(a => a.Id == appointmentId && a.DoctorId == doctorId && a.ServiceId == serviceId, cancellationToken))
                return ServiceResult<AppointmentDto>.Conflict(ServiceNotOffered);

            var end = start.AddMinutes(durationMinutes);
            var windowStart = start.AddMinutes(-MaxDurationMinutes);
            var candidates = await _context.Appointments.AsNoTracking()
                .Where(a => a.DoctorId == doctorId
                    && a.Id != appointmentId
                    && a.Status != AppointmentStatus.Cancelled
                    // Stryker disable once Equality : equivalent pre-filter boundary (TEST_STRATEGY §11): an appointment starting exactly MaxDurationMinutes earlier ends at or before start, so the check below drops it (durations are at most MaxDurationMinutes, AppointmentDtos)
                    // Rule mutant accepted: operand removed `a.ScheduledAt > windowStart` : only a pre-filter; the overlap check below drops every appointment that ended before the start
                    && a.ScheduledAt > windowStart
                    && a.ScheduledAt < end)
                .Select(a => new { a.ScheduledAt, a.DurationMinutes })
                .ToListAsync(cancellationToken);

            return candidates.Any(a => a.ScheduledAt.AddMinutes(a.DurationMinutes) > start)
                ? ServiceResult<AppointmentDto>.Conflict("The doctor already has an appointment in that time slot")
                : null;
        }

        /// <summary>
        /// A time without a time zone ("2027-03-01T09:00:00") is ambiguous: read as UTC it shifts the appointment
        /// by the clinic's offset, and by one more hour across a daylight-saving change (R-051). It is refused;
        /// the client sends "Z" or an offset such as "+01:00", and the time is stored in UTC.
        /// </summary>
        private static ServiceResult<AppointmentDto> MissingTimeZone() => ServiceResult<AppointmentDto>.Invalid(
            "scheduledAt must include a time zone: end it with Z (UTC) or an offset such as +01:00");

        /// <summary>Only staff get the notes; for a patient they are null in every answer (R-169, Q-214).</summary>
        private static IQueryable<AppointmentDto> Project(IQueryable<Appointment> query, bool withNotes) =>
            query.Select(a => new AppointmentDto
            {
                Id = a.Id,
                PatientId = a.PatientId,
                PatientName = a.Patient!.FirstName + " " + a.Patient.LastName,
                DoctorId = a.DoctorId,
                DoctorName = a.Doctor!.FirstName + " " + a.Doctor.LastName,
                ServiceId = a.ServiceId,
                ServiceName = a.Service!.Name,
                ScheduledAt = a.ScheduledAt,
                DurationMinutes = a.DurationMinutes,
                Status = a.Status,
                Reason = a.Reason,
                Notes = withNotes ? a.Notes : null,
                CreatedAt = a.CreatedAt,
                UpdatedAt = a.UpdatedAt,
                Version = a.Version
            });
    }
}
