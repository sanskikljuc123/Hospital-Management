using Domain.Constants;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Data
{
    public class ApplicationDbContext : DbContext
    {
        /// <summary>
        /// The database's copy of the E.164 rule (Q-016). PostgreSQL regular expressions read the same pattern the
        /// same way: "$" is the end of the value (no trailing newline) and [0-9] is ASCII.
        /// </summary>
        public const string PhoneCheckSql = "\"Phone\" ~ '" + PhoneNumber.E164Pattern + "'";
        /// <summary>The partial unique index that allows one live draft per appointment (Q-158, R-122).</summary>
        public const string LiveDraftIndex = "IX_MedicalRecords_AppointmentId_LiveDraft";
        public const string LiveStayDraftIndex = "IX_MedicalRecords_AdmissionId_DoctorId_LiveDraft";
        /// <summary>At most one open correction request per record (Q-166, R-149).</summary>
        public const string OpenCorrectionIndex = "IX_CorrectionRequests_MedicalRecordId_Open";
        /// <summary>At most one open stay per patient (R-160).</summary>
        public const string OpenAdmissionIndex = "IX_Admissions_PatientId_Open";

        public DbSet<Doctor> Doctors { get; set; }
        public DbSet<Service> Services { get; set; }
        public DbSet<Patient> Patients { get; set; }
        public DbSet<DoctorService> DoctorServices { get; set; }
        public DbSet<Department> Departments { get; set; }
        public DbSet<User> Users { get; set; }
        public DbSet<Appointment> Appointments { get; set; }
        public DbSet<Nurse> Nurses { get; set; }
        public DbSet<NurseAssignment> NurseAssignments { get; set; }
        public DbSet<MedicalRecord> MedicalRecords { get; set; }
        public DbSet<MedicalRecordRevision> MedicalRecordRevisions { get; set; }
        public DbSet<MedicalRecordAddendum> MedicalRecordAddenda { get; set; }
        public DbSet<CorrectionRequest> CorrectionRequests { get; set; }
        public DbSet<EmergencyAccessGrant> EmergencyAccessGrants { get; set; }
        public DbSet<Admission> Admissions { get; set; }
        public DbSet<AdmissionChange> AdmissionChanges { get; set; }
        public DbSet<OutboxMessage> OutboxMessages { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }

        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
        {
        }

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            // PostgreSQL "timestamp with time zone" only accepts UTC values. Normalise every
            // DateTime on the way in and mark it as UTC on the way out.
            configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<DoctorService>()
                .HasKey(ds => new { ds.DoctorId, ds.ServiceId });
            modelBuilder.Entity<DoctorService>()
                .HasOne(d => d.Doctor)
                .WithMany(ds => ds.DoctorServices)
                .HasForeignKey(d => d.DoctorId);
            modelBuilder.Entity<DoctorService>()
                .HasOne(s => s.Service)
                .WithMany(ds => ds.DoctorServices)
                .HasForeignKey(s => s.ServiceId);

            modelBuilder.Entity<Department>(e =>
            {
                e.Property(d => d.Name).HasMaxLength(200);
                e.Property(d => d.Description).HasMaxLength(1000);
                e.HasIndex(d => d.Name).IsUnique();
            });

            modelBuilder.Entity<Doctor>(e =>
            {
                e.Property(d => d.Birthday).HasColumnType("date");
                e.HasOne(d => d.Department).WithMany(d => d.Doctors)
                    .HasForeignKey(d => d.DepartmentId).OnDelete(DeleteBehavior.SetNull);
                e.HasOne(d => d.User).WithMany()
                    .HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.SetNull);
                e.HasIndex(d => d.UserId).IsUnique();
                // As for nurses (Q-147): one profile per email and per employee number; older profiles keep NULL. The
                // services also check the nurses, which an index of this table cannot see.
                e.Property(d => d.Email).HasMaxLength(320);
                e.Property(d => d.EmployeeNumber).HasMaxLength(20);
                e.HasIndex(d => d.Email).IsUnique();
                e.HasIndex(d => d.EmployeeNumber).IsUnique();
            });

            modelBuilder.Entity<Service>()
                .HasOne(s => s.Department).WithMany(d => d.Services)
                .HasForeignKey(s => s.DepartmentId).OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Patient>(e =>
            {
                // One patient per email, stored trimmed and in lower case (R-049, Q-053); the service checks first, the
                // index decides between two requests at the same moment (Q-055).
                e.Property(p => p.Email).HasMaxLength(320).IsRequired();
                e.HasIndex(p => p.Email).IsUnique();
                // The patient model of R-044 (Q-094, Q-095): names trimmed by the service, the phone as E.164 text. The
                // CHECK repeats the API's phone rule for every write that skips the API (seed, imports).
                e.Property(p => p.FirstName).HasMaxLength(PatientRules.MaxNameLength).IsRequired();
                e.Property(p => p.LastName).HasMaxLength(PatientRules.MaxNameLength).IsRequired();
                e.Property(p => p.Phone).HasMaxLength(PhoneNumber.MaxLength).IsRequired();
                e.ToTable(t => t.HasCheckConstraint("CK_Patients_Phone", PhoneCheckSql));
                // Deleting a service must never delete its patients (it used to cascade).
                e.HasOne(p => p.Service).WithMany(s => s.Patients)
                    .HasForeignKey(p => p.ServiceId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(p => p.User).WithMany()
                    .HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.SetNull);
                e.HasIndex(p => p.UserId).IsUnique();
            });

            modelBuilder.Entity<User>(e =>
            {
                e.Property(u => u.KeycloakId).HasMaxLength(64);
                e.Property(u => u.UserName).HasMaxLength(255);
                e.Property(u => u.Email).HasMaxLength(320);
                e.Property(u => u.Role).HasMaxLength(50);
                e.Property(u => u.LastSessionId).HasMaxLength(64);
                e.HasIndex(u => u.KeycloakId).IsUnique();
            });

            modelBuilder.Entity<Nurse>(e =>
            {
                e.Property(n => n.FirstName).HasMaxLength(100);
                e.Property(n => n.LastName).HasMaxLength(100);
                e.Property(n => n.Email).HasMaxLength(320);
                e.Property(n => n.EmployeeNumber).HasMaxLength(20);
                // One profile per email and per employee number, also for two saves at the same moment (Q-146 1, R-127).
                // Older profiles without them are NULL, which the unique indexes allow more than once.
                e.HasIndex(n => n.Email).IsUnique();
                e.HasIndex(n => n.EmployeeNumber).IsUnique();
                // As for doctors: a deleted department leaves the nurse without one, so she reaches no record (Q-140 4).
                e.HasOne(n => n.Department).WithMany()
                    .HasForeignKey(n => n.DepartmentId).OnDelete(DeleteBehavior.SetNull);
                e.HasOne(n => n.User).WithMany()
                    .HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.SetNull);
                e.HasIndex(n => n.UserId).IsUnique();
            });

            modelBuilder.Entity<NurseAssignment>(e =>
            {
                e.Property(a => a.CreatedBy).HasMaxLength(64);
                e.HasOne(a => a.Nurse).WithMany(n => n.Assignments)
                    .HasForeignKey(a => a.NurseId).OnDelete(DeleteBehavior.Restrict);
                // A deleted department ends what the assignment gives at once; the row stays as history.
                e.HasOne(a => a.Department).WithMany()
                    .HasForeignKey(a => a.DepartmentId).OnDelete(DeleteBehavior.SetNull);
                e.HasIndex(a => new { a.NurseId, a.EndsAt });
            });

            modelBuilder.Entity<Appointment>(e =>
            {
                e.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
                e.Property(a => a.Reason).HasMaxLength(500);
                e.Property(a => a.Notes).HasMaxLength(2000);
                e.Property(a => a.CreatedBy).HasMaxLength(64);
                // Clinical history must not disappear when a doctor or patient is removed.
                e.HasOne(a => a.Patient).WithMany()
                    .HasForeignKey(a => a.PatientId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.Doctor).WithMany()
                    .HasForeignKey(a => a.DoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.Service).WithMany()
                    .HasForeignKey(a => a.ServiceId).OnDelete(DeleteBehavior.SetNull);
                e.HasIndex(a => new { a.DoctorId, a.ScheduledAt });
                e.HasIndex(a => a.PatientId);
                // The care team looks appointments up by department (Q-140). No foreign key on purpose (Q-140 3).
                e.HasIndex(a => a.DepartmentId);
                // EndsAt is derived; the database keeps it honest. The exclusion constraint that uses it
                // (no overlapping appointments of one doctor, R-048) is created in migration
                // AppointmentNoOverlap, because EF Core has no model API for exclusion constraints.
                e.ToTable(t => t.HasCheckConstraint("CK_Appointments_EndsAt",
                    "\"EndsAt\" = \"ScheduledAt\" + make_interval(mins => \"DurationMinutes\")"));
            });

            modelBuilder.Entity<MedicalRecord>(e =>
            {
                e.Property(m => m.Diagnosis).HasMaxLength(2000);
                e.Property(m => m.Treatment).HasMaxLength(4000);
                e.Property(m => m.Notes).HasMaxLength(4000);
                e.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
                e.HasOne(m => m.Patient).WithMany()
                    .HasForeignKey(m => m.PatientId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(m => m.Doctor).WithMany()
                    .HasForeignKey(m => m.DoctorId).OnDelete(DeleteBehavior.Restrict);
                // A record keeps the visit it documents: an appointment with records cannot be deleted (Q-134, R-058).
                e.HasOne(m => m.Appointment).WithMany()
                    .HasForeignKey(m => m.AppointmentId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(m => m.LastEditedByDoctor).WithMany()
                    .HasForeignKey(m => m.LastEditedByDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(m => m.SignedByDoctor).WithMany()
                    .HasForeignKey(m => m.SignedByDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(m => m.LastEditedByNurse).WithMany()
                    .HasForeignKey(m => m.LastEditedByNurseId).OnDelete(DeleteBehavior.Restrict);
                // One decimal (Q-160): 45.0 °C and 500.0 kg fit, a second decimal is refused by the API before it gets here.
                e.Property(m => m.TemperatureC).HasPrecision(4, 1);
                e.Property(m => m.WeightKg).HasPrecision(4, 1);
                e.HasIndex(m => m.PatientId);
                e.HasIndex(m => m.AppointmentId, "IX_MedicalRecords_AppointmentId");
                // A stay with records cannot be deleted either.
                e.HasOne(m => m.Admission).WithMany(a => a.Records)
                    .HasForeignKey(m => m.AdmissionId).OnDelete(DeleteBehavior.Restrict);
                // At most one live draft per visit (Q-158, R-122); a signed record or a deleted draft does not count.
                e.HasIndex(m => m.AppointmentId, LiveDraftIndex).IsUnique()
                    .HasFilter("\"Status\" = 'Draft' AND \"DeletedAt\" IS NULL");
                e.HasIndex(m => m.AdmissionId, "IX_MedicalRecords_AdmissionId");
                // At most one live draft per stay and doctor (Q-179, R-161), counted apart from the visits' drafts.
                e.HasIndex(m => new { m.AdmissionId, m.DoctorId }, LiveStayDraftIndex).IsUnique()
                    .HasFilter("\"Status\" = 'Draft' AND \"DeletedAt\" IS NULL");
                // Records from before Q-131 have no source, so the database refuses only two.
                e.ToTable(t => t.HasCheckConstraint("CK_MedicalRecords_OneSource",
                    "\"AppointmentId\" IS NULL OR \"AdmissionId\" IS NULL"));
                e.ToTable(t => t.HasCheckConstraint("CK_MedicalRecords_StayDepartment",
                    "(\"AdmissionId\" IS NULL) = (\"StayDepartmentId\" IS NULL)"));
                e.ToTable(t => t.HasCheckConstraint("CK_MedicalRecords_OneLastEditor",
                    "\"LastEditedByDoctorId\" IS NULL OR \"LastEditedByNurseId\" IS NULL"));
            });

            modelBuilder.Entity<MedicalRecordRevision>(e =>
            {
                e.Property(r => r.Diagnosis).HasMaxLength(2000);
                e.Property(r => r.Treatment).HasMaxLength(4000);
                e.Property(r => r.Notes).HasMaxLength(4000);
                e.Property(r => r.ChangedFields).HasMaxLength(200);
                e.Property(r => r.EditedByUserName).HasMaxLength(255);
                e.HasOne(r => r.MedicalRecord).WithMany(m => m.Revisions)
                    .HasForeignKey(r => r.MedicalRecordId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(r => r.EditedByDoctor).WithMany()
                    .HasForeignKey(r => r.EditedByDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(r => r.EditedByNurse).WithMany()
                    .HasForeignKey(r => r.EditedByNurseId).OnDelete(DeleteBehavior.Restrict);
                e.Property(r => r.TemperatureC).HasPrecision(4, 1);
                e.Property(r => r.WeightKg).HasPrecision(4, 1);
                e.HasIndex(r => new { r.MedicalRecordId, r.Revision }).IsUnique();
                // Every version names exactly one editor, a doctor or a nurse (Q-162, R-142).
                e.ToTable(t => t.HasCheckConstraint("CK_MedicalRecordRevisions_OneEditor",
                    "(\"EditedByDoctorId\" IS NULL) <> (\"EditedByNurseId\" IS NULL)"));
            });

            modelBuilder.Entity<MedicalRecordAddendum>(e =>
            {
                e.ToTable("MedicalRecordAddenda");
                e.Property(a => a.Field).HasMaxLength(50);
                e.Property(a => a.Text).HasMaxLength(2000);
                e.Property(a => a.AuthorUserName).HasMaxLength(255);
                // Addenda are never deleted, and neither is the record they correct (R-146).
                e.HasOne(a => a.MedicalRecord).WithMany(m => m.Addenda)
                    .HasForeignKey(a => a.MedicalRecordId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.AuthorDoctor).WithMany()
                    .HasForeignKey(a => a.AuthorDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.AuthorNurse).WithMany()
                    .HasForeignKey(a => a.AuthorNurseId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(a => a.MedicalRecordId);
                // Every addendum names exactly one author, a doctor or a nurse (Q-163, R-145).
                e.ToTable(t => t.HasCheckConstraint("CK_MedicalRecordAddenda_OneAuthor",
                    "(\"AuthorDoctorId\" IS NULL) <> (\"AuthorNurseId\" IS NULL)"));
            });

            modelBuilder.Entity<CorrectionRequest>(e =>
            {
                e.Property(r => r.Text).HasMaxLength(2000);
                e.Property(r => r.RefusalReason).HasMaxLength(2000);
                e.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
                e.HasOne(r => r.MedicalRecord).WithMany()
                    .HasForeignKey(r => r.MedicalRecordId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(r => r.Patient).WithMany()
                    .HasForeignKey(r => r.PatientId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(r => r.DecidedByDoctor).WithMany()
                    .HasForeignKey(r => r.DecidedByDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(r => r.Addendum).WithOne(a => a.CorrectionRequest)
                    .HasForeignKey<CorrectionRequest>(r => r.AddendumId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(r => r.PatientId);
                // One open request per record (Q-166); a decided or withdrawn one does not count.
                e.HasIndex(r => r.MedicalRecordId, OpenCorrectionIndex).IsUnique()
                    .HasFilter("\"Status\" = 'Open'");
                // An accepted request always has the addendum that answered it, and only then (Q-164, R-149)...
                e.ToTable(t => t.HasCheckConstraint("CK_CorrectionRequests_AcceptedHasAddendum",
                    "(\"Status\" = 'Accepted') = (\"AddendumId\" IS NOT NULL)"));
                // ...a refused one its reason (Q-133)...
                e.ToTable(t => t.HasCheckConstraint("CK_CorrectionRequests_RefusedHasReason",
                    "(\"Status\" = 'Refused') = (\"RefusalReason\" IS NOT NULL)"));
                // ...and a decision a doctor exactly when it is accepted or refused.
                e.ToTable(t => t.HasCheckConstraint("CK_CorrectionRequests_DecidedByDoctor",
                    "(\"Status\" IN ('Accepted', 'Refused')) = (\"DecidedByDoctorId\" IS NOT NULL)"));
            });

            modelBuilder.Entity<EmergencyAccessGrant>(e =>
            {
                e.Property(g => g.Reason).HasConversion<string>().HasMaxLength(40);
                // 200 characters other than spaces and at most 500 in all (Q-171).
                e.Property(g => g.ReasonText).HasMaxLength(500);
                e.Property(g => g.EndedBy).HasMaxLength(64);
                e.HasOne(g => g.Holder).WithMany()
                    .HasForeignKey(g => g.HolderUserId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(g => g.Doctor).WithMany()
                    .HasForeignKey(g => g.DoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(g => g.Nurse).WithMany()
                    .HasForeignKey(g => g.NurseId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(g => g.Patient).WithMany()
                    .HasForeignKey(g => g.PatientId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(g => new { g.HolderUserId, g.EndsAt });
                e.HasIndex(g => new { g.PatientId, g.EndsAt });
                // A holder is a doctor or a nurse, exactly one (Q-170).
                e.ToTable(t => t.HasCheckConstraint("CK_EmergencyAccessGrants_OneProfile",
                    "(\"DoctorId\" IS NULL) <> (\"NurseId\" IS NULL)"));
                // A description only with the reason Other, and always with it (Q-171).
                e.ToTable(t => t.HasCheckConstraint("CK_EmergencyAccessGrants_TextOnlyWithOther",
                    "(\"Reason\" = 'Other') = (\"ReasonText\" IS NOT NULL)"));
            });

            modelBuilder.Entity<Admission>(e =>
            {
                e.Property(a => a.Type).HasConversion<string>().HasMaxLength(30);
                e.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
                // Stays are never deleted, and the people they name stay with them.
                e.HasOne(a => a.Patient).WithMany()
                    .HasForeignKey(a => a.PatientId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.ResponsibleDoctor).WithMany()
                    .HasForeignKey(a => a.ResponsibleDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.AdmittedByDoctor).WithMany()
                    .HasForeignKey(a => a.AdmittedByDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(a => a.AdmittedByNurse).WithMany()
                    .HasForeignKey(a => a.AdmittedByNurseId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(a => new { a.PatientId, a.AdmittedAt });
                // No foreign key on purpose, as for appointments (Q-140 3).
                e.HasIndex(a => a.DepartmentId);
                // One open stay per patient, also for two admissions at the same moment (R-160).
                e.HasIndex(a => a.PatientId, OpenAdmissionIndex).IsUnique().HasFilter("\"Status\" = 'Admitted'");
                e.ToTable(t => t.HasCheckConstraint("CK_Admissions_DischargedHasTime",
                    "(\"Status\" = 'Discharged') = (\"DischargedAt\" IS NOT NULL)"));
                e.ToTable(t => t.HasCheckConstraint("CK_Admissions_DischargeAfterAdmission",
                    "\"DischargedAt\" IS NULL OR \"DischargedAt\" > \"AdmittedAt\""));
                e.ToTable(t => t.HasCheckConstraint("CK_Admissions_OneAdmitter",
                    "(\"AdmittedByDoctorId\" IS NULL) <> (\"AdmittedByNurseId\" IS NULL)"));
            });

            modelBuilder.Entity<AdmissionChange>(e =>
            {
                // The history of a stay stays with it, and a former responsible doctor is not deleted.
                e.HasOne<Admission>().WithMany(a => a.Changes)
                    .HasForeignKey(c => c.AdmissionId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(c => c.FromDoctor).WithMany()
                    .HasForeignKey(c => c.FromDoctorId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(c => c.FromDepartmentId);
            });

            modelBuilder.Entity<OutboxMessage>(e =>
            {
                e.Property(m => m.Type).HasMaxLength(100);
                e.Property(m => m.Payload).HasColumnType("jsonb");
                e.Property(m => m.LastError).HasMaxLength(500);
                // The processor's query: undelivered, not failed, due.
                e.HasIndex(m => new { m.ProcessedAt, m.FailedAt, m.NextAttemptAt });
            });

            modelBuilder.Entity<AuditLog>(e =>
            {
                e.Property(a => a.Action).HasMaxLength(100);
                e.Property(a => a.EntityType).HasMaxLength(100);
                e.Property(a => a.EntityId).HasMaxLength(64);
                e.Property(a => a.UserId).HasMaxLength(64);
                e.Property(a => a.UserName).HasMaxLength(255);
                e.Property(a => a.IpAddress).HasMaxLength(64);
                e.HasIndex(a => a.Timestamp);
                e.HasIndex(a => a.Action);
                e.HasIndex(a => a.UserId);
            });
        }

        private sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
        {
            public UtcDateTimeConverter() : base(
                v => v.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : v.ToUniversalTime(),
                v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
            {
            }
        }
    }
}
