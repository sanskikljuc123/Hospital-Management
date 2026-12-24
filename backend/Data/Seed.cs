using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Data
{
    /// <summary>What <see cref="Seed.SeedSampleDataAsync"/> did.</summary>
    public enum SeedOutcome
    {
        /// <summary>The database was empty and now holds the sample data.</summary>
        Seeded,
        /// <summary>The database already held data, so nothing was written (product owner, 2026-12-08: reset it instead).</summary>
        SkippedNotEmpty
    }

    /// <summary>
    /// Named sample data for local development and the E2E stack (product owner, 2026-12-08; BUSINESS_FLOWS §4): the eight
    /// sample accounts of keycloak/realms/HospitalRealm-realm.json, two of each role, with their local profiles created and
    /// each sample doctor, nurse and patient already linked to their own account; 2 departments, 3 services, 2 doctors,
    /// 2 nurses (one per department), 2 patients, one appointment per patient in every status, 2 medical records, one of
    /// them amended, and 2 stays, one open and one over. Each patient's care team (Q-139, Q-140) holds one doctor and one nurse, so each sample doctor and nurse
    /// reads one patient's records and is refused the other's.
    /// <para>
    /// Written only into an empty database, in one transaction, so a failure leaves nothing behind. The rows follow the rules the
    /// API applies when it writes them (time order, no overlap, record on a completed visit of the same patient and doctor,
    /// revision 1 by the author, a patient linked only to an account with the same email), but no audit entry is written:
    /// loading sample data is not a user action. Times are relative to the day the seed runs (UTC).
    /// </para>
    /// </summary>
    public class Seed
    {
        private readonly ApplicationDbContext _context;
        private readonly TimeProvider _time;

        public Seed(ApplicationDbContext context, TimeProvider time)
        {
            _context = context;
            _time = time;
        }

        public async Task<SeedOutcome> SeedSampleDataAsync(CancellationToken cancellationToken = default)
        {
            if (!await DatabaseIsEmptyAsync(cancellationToken)) return SeedOutcome.SkippedNotEmpty;

            var now = _time.GetUtcNow().UtcDateTime;
            var day = now.Date;
            DateTime At(int days, int hours, int minutes = 0) => day.AddDays(days).AddHours(hours).AddMinutes(minutes);

            // ---------- Accounts: ids, names and emails equal the realm file's users ----------
            User Account(string keycloakId, string userName, string firstName, string lastName, string role) => new()
            {
                KeycloakId = keycloakId,
                UserName = userName,
                Email = userName + "@hospital.test",
                FirstName = firstName,
                LastName = lastName,
                Role = role,
                IsActive = true,
                CreatedAt = now
            };
            var ameliaHart = Account("6f1c0a10-0000-4000-8000-000000000001", "amelia.hart", "Amelia", "Hart", "Admin");
            var thomasReed = Account("6f1c0a10-0000-4000-8000-000000000002", "thomas.reed", "Thomas", "Reed", "Admin");
            var oliverBennett = Account("6f1c0a10-0000-4000-8000-000000000003", "oliver.bennett", "Oliver", "Bennett", "Doctor");
            var graceHolloway = Account("6f1c0a10-0000-4000-8000-000000000004", "grace.holloway", "Grace", "Holloway", "Doctor");
            var emilyCarter = Account("6f1c0a10-0000-4000-8000-000000000005", "emily.carter", "Emily", "Carter", "Nurse");
            var jamesWhitfield = Account("6f1c0a10-0000-4000-8000-000000000006", "james.whitfield", "James", "Whitfield", "Nurse");
            var lucyFletcher = Account("6f1c0a10-0000-4000-8000-000000000007", "lucy.fletcher", "Lucy", "Fletcher", "Patient");
            var henryWalsh = Account("6f1c0a10-0000-4000-8000-000000000008", "henry.walsh", "Henry", "Walsh", "Patient");
            _context.Users.AddRange(ameliaHart, thomasReed, oliverBennett, graceHolloway, emilyCarter, jamesWhitfield,
                lucyFletcher, henryWalsh);

            // ---------- Catalogue ----------
            var cardiology = new Department { Name = "Cardiology", Description = "Heart and vascular care" };
            var generalMedicine = new Department { Name = "General Medicine", Description = "Primary and internal medicine" };
            var cardiologyConsultation = new Service
            {
                Name = "Cardiology consultation", Description = "Assessment of heart symptoms by a cardiologist", Department = cardiology
            };
            var generalCheckUp = new Service
            {
                Name = "General check-up", Description = "Routine health assessment", Department = generalMedicine
            };
            var bloodTest = new Service
            {
                Name = "Blood test", Description = "Blood sample taken and sent to the laboratory", Department = generalMedicine
            };
            _context.Departments.AddRange(cardiology, generalMedicine);
            _context.Services.AddRange(cardiologyConsultation, generalCheckUp, bloodTest);

            var bennett = new Doctor
            {
                FirstName = "Oliver", LastName = "Bennett", Birthday = new DateTime(1978, 2, 14, 0, 0, 0, DateTimeKind.Utc),
                Address = "12 Harbour Road", Department = cardiology, User = oliverBennett,
                Email = oliverBennett.Email, EmployeeNumber = "TEST-D0001"
            };
            var holloway = new Doctor
            {
                FirstName = "Grace", LastName = "Holloway", Birthday = new DateTime(1983, 9, 21, 0, 0, 0, DateTimeKind.Utc),
                Address = "48 Mill Lane", Department = generalMedicine, User = graceHolloway,
                Email = graceHolloway.Email, EmployeeNumber = "TEST-D0002"
            };
            // Linked as before; the HR entry carries the account's email, as for the nurses below (Q-147).
            _context.Doctors.AddRange(bennett, holloway);
            // One nurse per department, each linked to her own account by the administrator's link (Q-139 1).
            // The admin's HR entry carries the account's email, so a fresh realm user would be linked at sign-in too (Q-146).
            var carter = new Nurse
            {
                FirstName = "Emily", LastName = "Carter", Department = cardiology, User = emilyCarter,
                Email = emilyCarter.Email, EmployeeNumber = "TEST-N0001"
            };
            var whitfield = new Nurse
            {
                FirstName = "James", LastName = "Whitfield", Department = generalMedicine, User = jamesWhitfield,
                Email = jamesWhitfield.Email, EmployeeNumber = "TEST-N0002"
            };
            _context.Nurses.AddRange(carter, whitfield);
            // The blood test is offered by both doctors.
            _context.DoctorServices.AddRange(
                new DoctorService { Doctor = bennett, Service = cardiologyConsultation },
                new DoctorService { Doctor = bennett, Service = bloodTest },
                new DoctorService { Doctor = holloway, Service = generalCheckUp },
                new DoctorService { Doctor = holloway, Service = bloodTest });

            // A patient is linked only to an account with the same email, as an admin link requires (R-008, Q-065).
            var lucy = new Patient
            {
                FirstName = "Lucy", LastName = "Fletcher", DateOfBirth = new DateOnly(1988, 4, 12), Phone = "+447700900101",
                Email = lucyFletcher.Email, Service = cardiologyConsultation, User = lucyFletcher
            };
            var henry = new Patient
            {
                FirstName = "Henry", LastName = "Walsh", DateOfBirth = new DateOnly(1959, 11, 3), Phone = "+447700900102",
                Email = henryWalsh.Email, Service = generalCheckUp, User = henryWalsh
            };
            _context.Patients.AddRange(lucy, henry);

            // ---------- Appointments: one per patient in every status ----------
            // Booked before they start, by a nurse or by the patient. Open ones (Scheduled, Confirmed) lie in the future,
            // finished ones (Completed, NoShow) in the past, whatever the time of day the seed runs; no doctor has two
            // appointments on the same day. Each patient's counting appointments (Scheduled, Confirmed, Completed) are
            // with one doctor; with the other they only missed or cancelled one, which does not count (Q-140 1). So Lucy's
            // care team is Cardiology (Dr Bennett, Emily Carter) and Henry's General Medicine (Dr Holloway, James Whitfield);
            // their stays below are in the same departments.
            Appointment Visit(Patient patient, Doctor doctor, Service service, DateTime startsAt, AppointmentStatus status,
                DateTime bookedAt, User bookedBy, DateTime? changedAt, string reason) => new()
                {
                    Patient = patient,
                    Doctor = doctor,
                    Service = service,
                    ScheduledAt = startsAt,
                    DurationMinutes = 30,
                    EndsAt = startsAt.AddMinutes(30),
                    Status = status,
                    Reason = reason,
                    CreatedAt = bookedAt,
                    CreatedBy = bookedBy.KeycloakId,
                    UpdatedAt = changedAt
                };
            var lucyCompleted = Visit(lucy, bennett, cardiologyConsultation, At(-14, 9), AppointmentStatus.Completed,
                At(-20, 10), emilyCarter, At(-14, 9, 40), "Chest pain on exertion");
            var henryCompleted = Visit(henry, holloway, generalCheckUp, At(-10, 11), AppointmentStatus.Completed,
                At(-15, 14), jamesWhitfield, At(-10, 11, 35), "Tiredness and thirst");
            _context.Appointments.AddRange(
                lucyCompleted,
                Visit(lucy, holloway, bloodTest, At(-7, 10), AppointmentStatus.NoShow, At(-10, 8), lucyFletcher, At(-7, 11),
                    "Cholesterol check"),
                Visit(lucy, holloway, bloodTest, At(3, 11), AppointmentStatus.Cancelled, At(-5, 9), lucyFletcher, At(-4, 9),
                    "Follow-up blood test"),
                Visit(lucy, bennett, cardiologyConsultation, At(2, 14), AppointmentStatus.Confirmed, At(-6, 15), jamesWhitfield,
                    At(-6, 16), "Exercise test results"),
                Visit(lucy, bennett, cardiologyConsultation, At(7, 9), AppointmentStatus.Scheduled, At(-2, 10), emilyCarter, null,
                    "Heart rhythm review"),
                henryCompleted,
                Visit(henry, bennett, bloodTest, At(-5, 15), AppointmentStatus.NoShow, At(-8, 12), henryWalsh, At(-5, 16),
                    "Fasting blood test"),
                Visit(henry, bennett, bloodTest, At(4, 10), AppointmentStatus.Cancelled, At(-4, 11), henryWalsh, At(-3, 8),
                    "HbA1c test"),
                Visit(henry, holloway, generalCheckUp, At(1, 9, 30), AppointmentStatus.Confirmed, At(-3, 13), emilyCarter,
                    At(-3, 14), "Diabetes review"),
                Visit(henry, holloway, generalCheckUp, At(5, 13), AppointmentStatus.Scheduled, At(-1, 16), jamesWhitfield,
                    null, "Blood pressure review"));

            // ---------- Medical records, written on the completed visits ----------
            // Each patient has one signed record and one draft (RISK_REGISTER Q-131 … Q-136). Lucy's signed record was
            // written by Dr Bennett and amended by him while it was a draft: revision 1 is the record as created, revision 2
            // the amendment, and the record holds the latest content. He signed it afterwards. Only her care team may amend
            // it (Q-140), and Dr Bennett is the one doctor in it.
            var lucyRecordWritten = At(-14, 9, 45);
            var lucyRecordAmended = At(-12, 10);
            var lucyRecordSigned = At(-12, 11);
            var lucyRecord = new MedicalRecord
            {
                Patient = lucy,
                Doctor = bennett,
                Appointment = lucyCompleted,
                Diagnosis = "Stable angina",
                Treatment = "Aspirin 75 mg daily; atorvastatin 20 mg at night",
                Notes = "Blood test shows raised cholesterol",
                Status = MedicalRecordStatus.Signed,
                SignedByDoctor = bennett,
                SignedAt = lucyRecordSigned,
                CreatedAt = lucyRecordWritten,
                UpdatedAt = lucyRecordAmended,
                LastEditedByDoctor = bennett
            };
            lucyRecord.Revisions.Add(new MedicalRecordRevision
            {
                Revision = 1, Diagnosis = "Stable angina", Treatment = "Aspirin 75 mg daily", Notes = "Exercise test requested",
                ChangedFields = "", EditedByDoctor = bennett, EditedByUserName = oliverBennett.UserName, EditedAt = lucyRecordWritten
            });
            lucyRecord.Revisions.Add(new MedicalRecordRevision
            {
                Revision = 2, Diagnosis = lucyRecord.Diagnosis, Treatment = lucyRecord.Treatment, Notes = lucyRecord.Notes,
                ChangedFields = "Treatment,Notes", EditedByDoctor = bennett, EditedByUserName = oliverBennett.UserName,
                EditedAt = lucyRecordAmended
            });

            var henryRecordWritten = At(-10, 11, 40);
            var henryRecord = new MedicalRecord
            {
                Patient = henry,
                Doctor = holloway,
                Appointment = henryCompleted,
                Diagnosis = "Type 2 diabetes, newly diagnosed",
                Treatment = "Metformin 500 mg twice daily",
                Notes = "Review in three months",
                Status = MedicalRecordStatus.Signed,
                SignedByDoctor = holloway,
                SignedAt = henryRecordWritten,
                CreatedAt = henryRecordWritten
            };
            henryRecord.Revisions.Add(new MedicalRecordRevision
            {
                Revision = 1, Diagnosis = henryRecord.Diagnosis, Treatment = henryRecord.Treatment, Notes = henryRecord.Notes,
                ChangedFields = "", EditedByDoctor = holloway, EditedByUserName = graceHolloway.UserName, EditedAt = henryRecordWritten
            });

            // The drafts: a follow-up note on the same visit by its doctor, not signed yet, so patients do not see it.
            // Lucy's has no diagnosis yet, which a draft allows.
            MedicalRecord Draft(Patient patient, Doctor doctor, Appointment visit, User author, string? diagnosis, string notes,
                DateTime writtenAt)
            {
                var draft = new MedicalRecord
                {
                    Patient = patient, Doctor = doctor, Appointment = visit, Diagnosis = diagnosis, Notes = notes,
                    Status = MedicalRecordStatus.Draft, CreatedAt = writtenAt
                };
                draft.Revisions.Add(new MedicalRecordRevision
                {
                    Revision = 1, Diagnosis = diagnosis, Notes = notes, ChangedFields = "", EditedByDoctor = doctor,
                    EditedByUserName = author.UserName, EditedAt = writtenAt
                });
                return draft;
            }
            var lucyDraft = Draft(lucy, bennett, lucyCompleted, oliverBennett, null,
                "Exercise test booked; results to be added", At(-2, 16));
            var henryDraft = Draft(henry, holloway, henryCompleted, graceHolloway, "Type 2 diabetes",
                "HbA1c result to be added", At(-1, 15));
            _context.MedicalRecords.AddRange(lucyRecord, henryRecord, lucyDraft, henryDraft);

            // Phase D (Q-163 … Q-167): Dr Bennett added an addendum to Lucy's signed record when the cholesterol value came
            // back; Henry has asked for a correction of his signed record, which his care team has not answered yet.
            lucyRecord.Addenda.Add(new MedicalRecordAddendum
            {
                Field = nameof(MedicalRecord.Notes), Text = "Total cholesterol 6.8 mmol/L; recheck after three months on atorvastatin",
                AuthorDoctor = bennett, AuthorUserName = oliverBennett.UserName, CreatedAt = At(-11, 9, 30)
            });
            _context.CorrectionRequests.Add(new CorrectionRequest
            {
                MedicalRecord = henryRecord, Patient = henry, Status = CorrectionRequestStatus.Open, CreatedAt = At(-3, 18),
                Text = "I was told to take metformin once a day with dinner, not twice daily"
            });

            // Phase E (Q-170 … Q-173): nurse Carter (Cardiology) opened emergency access to Henry, a General Medicine patient,
            // two hours ago; Dr Holloway's access to Lucy is over. Both are outside the patient's care team.
            var carterStart = now.AddHours(-2);
            _context.EmergencyAccessGrants.Add(new EmergencyAccessGrant
            {
                Holder = emilyCarter, Nurse = carter, Patient = henry, Reason = EmergencyAccessReason.PatientInEmergencyDepartment,
                StartsAt = carterStart, EndsAt = carterStart.AddHours(24)
            });
            _context.EmergencyAccessGrants.Add(new EmergencyAccessGrant
            {
                Holder = graceHolloway, Doctor = holloway, Patient = lucy, Reason = EmergencyAccessReason.Other,
                ReasonText = "Covered the cardiology ward overnight", StartsAt = At(-4, 22), EndsAt = At(-3, 22)
            });

            // F-22: Lucy lies in Cardiology since yesterday evening; Henry's stay in General Medicine is over. Each in the
            // department of their care team, admitted by its staff (Q-177). The department id is set after the first save.
            var lucyStay = new Admission
            {
                Patient = lucy, ResponsibleDoctor = bennett, AdmittedByNurse = carter, Type = AdmissionType.Emergency,
                Status = AdmissionStatus.Admitted, AdmittedAt = At(-1, 20), CreatedAt = At(-1, 20, 15)
            };
            var henryStay = new Admission
            {
                Patient = henry, ResponsibleDoctor = holloway, AdmittedByDoctor = holloway, Type = AdmissionType.Planned,
                Status = AdmissionStatus.Discharged, AdmittedAt = At(-30, 8), DischargedAt = At(-27, 11), CreatedAt = At(-30, 8, 5)
            };

            // One transaction, so a failing row leaves the database empty. The first save gives the departments their
            // ids; each appointment then stores the department its doctor works in, as a booking does (Q-140 3).
            await using var transaction = _context.Database.CurrentTransaction == null
                ? await _context.Database.BeginTransactionAsync(cancellationToken)
                : null;
            await _context.SaveChangesAsync(cancellationToken);
            foreach (var appointment in _context.Appointments.Local)
                appointment.DepartmentId = appointment.Doctor!.DepartmentId;
            lucyStay.DepartmentId = cardiology.Id;
            henryStay.DepartmentId = generalMedicine.Id;
            _context.Admissions.AddRange(lucyStay, henryStay);
            await _context.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return SeedOutcome.Seeded;
        }

        /// <summary>
        /// Any row in a table the seed writes, including an account created by an earlier sign-in, counts: the seed is all
        /// or nothing, so it never mixes with older data or collides with it on a unique index.
        /// </summary>
        private async Task<bool> DatabaseIsEmptyAsync(CancellationToken cancellationToken) =>
            !await _context.Users.AnyAsync(cancellationToken)
            && !await _context.Departments.AnyAsync(cancellationToken)
            && !await _context.Services.AnyAsync(cancellationToken)
            && !await _context.Doctors.AnyAsync(cancellationToken)
            && !await _context.Nurses.AnyAsync(cancellationToken)
            && !await _context.Patients.AnyAsync(cancellationToken)
            && !await _context.Appointments.AnyAsync(cancellationToken)
            && !await _context.MedicalRecords.AnyAsync(cancellationToken)
            && !await _context.Admissions.AnyAsync(cancellationToken);
    }
}
