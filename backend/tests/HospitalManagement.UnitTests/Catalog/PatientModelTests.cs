using Data;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Services.Common;
using Services.PatientService;

namespace HospitalManagement.UnitTests.Catalog;

/// <summary>
/// The patient model of R-044 (RISK_REGISTER Q-094, Q-095, Q-096): first and last name, date of birth and the E.164
/// phone checked at their limits, and the archive that replaced deletion. Expected texts are the decided ones, written
/// as literals (assertion rule 2).
/// </summary>
public sealed class PatientModelTests : IDisposable
{
    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new(); // an Admin by default
    private readonly FakeTimeProvider _clock = TestClock.Create();
    private readonly int _serviceId;

    public PatientModelTests() => _serviceId = _db.AddService().Id;
    public void Dispose() => _db.Dispose();

    private PatientServiceImp Service => new(_db, _caller, _audit, _clock);

    private PatientCreationDto Valid(string email = "ana@hospital.test") =>
        TestDb.PatientDto("Ana Example", email, _serviceId);

    private static (ResultStatus, string?) Status<T>(ServiceResult<T> result) => (result.Status, result.Error);

    private void SetNow(int year, int month, int day, int hour, int minute, int second) =>
        _clock.SetUtcNow(new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero));

    private void AssertNothingStored()
    {
        Assert.Empty(_db.Patients);
        Assert.Empty(_audit.Entries);
    }

    // ---------- Date of birth (Q-094, Q-095 F) ----------

    // "Today" is the UTC date: at 23:59:59 on 10 March and at 00:00:00 on 11 March (UTC) the limits move by one day.
    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData("2026-03-10T23:59:59", "2026-03-10", true)]
    [InlineData("2026-03-10T23:59:59", "2026-03-11", false)]
    [InlineData("2026-03-10T23:59:59", "1896-03-10", true)]
    [InlineData("2026-03-10T23:59:59", "1896-03-09", false)]
    [InlineData("2026-03-11T00:00:00", "2026-03-11", true)]
    [InlineData("2026-03-11T00:00:00", "1896-03-10", false)]
    public async Task Create_DateOfBirth_TodayAndExactly130YearsBackAreTheLimits(string utcNow, string dateOfBirth, bool accepted)
    {
        var now = DateTime.Parse(utcNow, System.Globalization.CultureInfo.InvariantCulture);
        SetNow(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second);
        var dto = Valid();
        dto.DateOfBirth = DateOnly.Parse(dateOfBirth, System.Globalization.CultureInfo.InvariantCulture);

        var result = await Service.CreateAsync(dto);

        Assert.Equal(accepted, result.Success);
        Assert.Equal(accepted ? 1 : 0, _db.Patients.Count());
        Assert.Equal(accepted ? new[] { "Patient.Created" } : Array.Empty<string>(), _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task Create_DateOfBirth_Refusals_SayWhichLimit()
    {
        var future = Valid();
        future.DateOfBirth = new DateOnly(2026, 3, 11);
        var tooOld = Valid();
        tooOld.DateOfBirth = new DateOnly(1896, 3, 9);
        var missing = Valid();
        missing.DateOfBirth = null;

        Assert.Equal((ResultStatus.Invalid, "DateOfBirth cannot be in the future"), Status(await Service.CreateAsync(future)));
        Assert.Equal((ResultStatus.Invalid, "DateOfBirth cannot be more than 130 years ago"), Status(await Service.CreateAsync(tooOld)));
        Assert.Equal((ResultStatus.Invalid, "DateOfBirth is required"), Status(await Service.CreateAsync(missing)));
        AssertNothingStored();
    }

    // On 29 February the oldest valid date is 28 February 130 years earlier, a year without 29 February (Q-095 F).
    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData("1898-02-28", true)]
    [InlineData("1898-02-27", false)]
    public async Task Create_DateOfBirth_On29February_TheLimitIs28February(string dateOfBirth, bool accepted)
    {
        SetNow(2028, 2, 29, 12, 0, 0);
        var dto = Valid();
        dto.DateOfBirth = DateOnly.Parse(dateOfBirth, System.Globalization.CultureInfo.InvariantCulture);

        var result = await Service.CreateAsync(dto);

        Assert.Equal(accepted, result.Success);
        Assert.Equal(accepted ? 1 : 0, _db.Patients.Count());
        Assert.Equal(accepted ? new[] { "Patient.Created" } : Array.Empty<string>(), _audit.Actions.ToArray());
    }

    // ---------- Names (Q-095 G) ----------

    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public async Task Create_Names_AtMost100CharactersAfterTrimming(int length, bool accepted)
    {
        var dto = Valid();
        dto.FirstName = "  " + new string('a', length) + "  "; // the spaces do not count
        dto.LastName = new string('b', length);

        var result = await Service.CreateAsync(dto);

        Assert.Equal(accepted ? (ResultStatus.Ok, null) : (ResultStatus.Invalid, "FirstName must be at most 100 characters"),
            Status(result));
        Assert.Equal(accepted ? new[] { new string('a', length) } : Array.Empty<string>(),
            _db.Patients.Select(p => p.FirstName).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task Create_LastNameOver100Characters_IsInvalid()
    {
        var dto = Valid();
        dto.LastName = new string('b', 101);

        Assert.Equal((ResultStatus.Invalid, "LastName must be at most 100 characters"), Status(await Service.CreateAsync(dto)));
        AssertNothingStored();
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task Create_Names_AreStoredTrimmed()
    {
        var dto = Valid();
        dto.FirstName = "  Ana ";
        dto.LastName = "\tMaria Example  ";

        var result = await Service.CreateAsync(dto);

        Assert.Equal(("Ana", "Maria Example"), (result.Value!.FirstName, result.Value.LastName));
        var stored = _db.Patients.AsNoTracking().Single();
        Assert.Equal(("Ana", "Maria Example"), (stored.FirstName, stored.LastName));
    }

    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData(null, "Example", "FirstName is required")]
    [InlineData("", "Example", "FirstName is required")]
    [InlineData("   ", "Example", "FirstName is required")]
    [InlineData("Ana", null, "LastName is required")]
    [InlineData("Ana", "", "LastName is required")]
    [InlineData("Ana", " \t ", "LastName is required")]
    public async Task Create_BlankName_IsInvalid_AndStoresNothing(string? firstName, string? lastName, string expected)
    {
        var dto = Valid();
        dto.FirstName = firstName;
        dto.LastName = lastName;

        Assert.Equal((ResultStatus.Invalid, expected), Status(await Service.CreateAsync(dto)));
        AssertNothingStored();
    }

    // ---------- Phone (Q-016, Q-095 H) ----------

    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData("+12345678")]          // 8 digits: the shortest
    [InlineData("+123456789012345")]   // 15 digits: the longest
    [InlineData("+38761123456")]
    public async Task Create_E164Phone_IsStoredAsSent(string phone)
    {
        var dto = Valid();
        dto.Phone = phone;

        var result = await Service.CreateAsync(dto);

        Assert.Equal((ResultStatus.Ok, phone), (result.Status, result.Value?.Phone));
        Assert.Equal(phone, _db.Patients.AsNoTracking().Single().Phone);
    }

    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData("+1234567")]           // 7 digits
    [InlineData("+1234567890123456")]  // 16 digits
    [InlineData("+0123456789")]        // no country code starts with 0
    [InlineData("38761123456")]        // no +
    [InlineData("+387 61123456")]      // a space inside
    [InlineData("+387-61123456")]      // a dash inside
    [InlineData("+38761123456\n")]     // "$" alone would accept a final line feed
    [InlineData("+٣٨٧٦١١٢٣٤٥٦")]       // Arabic-Indic digits: "\d" would accept them
    [InlineData("")]
    [InlineData(null)]
    public async Task Create_PhoneNotE164_IsInvalid_AndStoresNothing(string? phone)
    {
        var dto = Valid();
        dto.Phone = phone;

        Assert.Equal((ResultStatus.Invalid, "Enter the phone in international form: + and 8 to 15 digits, no spaces, e.g. +447700900123"),
            Status(await Service.CreateAsync(dto)));
        AssertNothingStored();
    }

    // ---------- Archive and restore (Q-094, Q-095 A, B, I; ARCHITECTURE D-14) ----------

    private Appointment AddAppointment(int patientId, DateTime scheduledAt, AppointmentStatus status)
    {
        var doctor = _db.AddDoctor();
        var appointment = new Appointment
        {
            PatientId = patientId, DoctorId = doctor.Id, ServiceId = _serviceId, ScheduledAt = scheduledAt,
            DurationMinutes = 30, EndsAt = scheduledAt.AddMinutes(30), Status = status, CreatedAt = scheduledAt.AddDays(-7)
        };
        _db.Appointments.Add(appointment);
        _db.SaveChanges();
        return appointment;
    }

    private static readonly DateTime Now = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc); // TestClock.Now

    [Theory]
    [Trait("Risk", "R-044")]
    [Trait("Risk", "R-084")]
    [InlineData(1, AppointmentStatus.Scheduled)]
    [InlineData(1, AppointmentStatus.Confirmed)]
    [InlineData(60 * 24 * 30, AppointmentStatus.Scheduled)]
    public async Task Archive_WithAFutureAppointment_IsConflict_AndChangesNothing(int minutesFromNow, AppointmentStatus status)
    {
        var patient = _db.AddPatient(_serviceId);
        AddAppointment(patient.Id, Now.AddMinutes(minutesFromNow), status);

        var result = await Service.ArchiveAsync(patient.Id);

        Assert.Equal((ResultStatus.Conflict, "The patient has future appointments. Cancel them before archiving the patient."),
            Status(result));
        Assert.Null(_db.Patients.AsNoTracking().Single().ArchivedAt);
        Assert.Empty(_audit.Entries);
    }

    // Only an appointment that starts after "now" blocks: one that starts now or has started is closed by R-050, and
    // cancelled or closed ones are history (Q-094 4).
    [Theory]
    [Trait("Risk", "R-044")]
    [InlineData(0, AppointmentStatus.Scheduled)]
    [InlineData(-30, AppointmentStatus.Confirmed)]
    [InlineData(1, AppointmentStatus.Cancelled)]
    [InlineData(-60 * 24, AppointmentStatus.Completed)]
    [InlineData(-60 * 24, AppointmentStatus.NoShow)]
    public async Task Archive_WithOnlyPastStartedOrCancelledAppointments_Archives_AndKeepsThem(int minutesFromNow, AppointmentStatus status)
    {
        var patient = _db.AddPatient(_serviceId);
        var appointment = AddAppointment(patient.Id, Now.AddMinutes(minutesFromNow), status);

        var result = await Service.ArchiveAsync(patient.Id);

        Assert.Equal(ResultStatus.Ok, result.Status);
        var stored = _db.Patients.AsNoTracking().Single();
        var archivedAt = Assert.NotNull(stored.ArchivedAt);
        Assert.Equal((Now, DateTimeKind.Utc), (archivedAt, archivedAt.Kind));
        var kept = _db.Appointments.AsNoTracking().Single();
        Assert.Equal((appointment.Id, patient.Id, status), (kept.Id, kept.PatientId, kept.Status));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Patient.Archived", "Patient", patient.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ""),
            (entry.Action, entry.EntityType, entry.EntityId, entry.Details));
    }

    [Theory]
    [InlineData(AdmissionStatus.Discharged)]
    [InlineData(AdmissionStatus.Cancelled)]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-044")]
    [Trait("Scenario", "F-22.15")]
    public async Task Archive_PatientWithAnOpenStay_IsConflict_OnceItIsOver_Archives(AdmissionStatus over)
    {
        var service = _db.AddService();
        var patient = _db.AddPatient(service.Id);
        var otherPatient = _db.AddPatient(service.Id, "Other Patient");
        var stay = new Admission { PatientId = patient.Id, Status = AdmissionStatus.Admitted };
        _db.Admissions.AddRange(stay, new Admission { PatientId = otherPatient.Id, Status = AdmissionStatus.Admitted });
        _db.SaveChanges();

        var refused = await Service.ArchiveAsync(patient.Id);
        Assert.Equal((ResultStatus.Conflict, "The patient has an open admission. Discharge the patient before archiving."),
            (refused.Status, refused.Error));
        Assert.Null(_db.Patients.AsNoTracking().Single(p => p.Id == patient.Id).ArchivedAt);
        Assert.Empty(_audit.Actions);

        stay.Status = over;
        _db.SaveChanges();
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(patient.Id)).Status);
        Assert.Equal(new[] { "Patient.Archived" }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task Archive_KeepsTheMedicalRecords()
    {
        var patient = _db.AddPatient(_serviceId);
        var doctor = _db.AddDoctor();
        _db.MedicalRecords.Add(new MedicalRecord
        {
            PatientId = patient.Id, DoctorId = doctor.Id, Diagnosis = "Synthetic diagnosis", CreatedAt = Now.AddDays(-3)
        });
        _db.SaveChanges();

        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(patient.Id)).Status);

        var record = Assert.Single(_db.MedicalRecords.AsNoTracking()); // fails with a message, not an exception (rule 19)
        Assert.Equal((patient.Id, "Synthetic diagnosis"), (record.PatientId, record.Diagnosis));
        Assert.Equal(Now, _db.Patients.AsNoTracking().Single().ArchivedAt);
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task Archive_AnArchivedPatient_IsNotFound_AndChangesNothing()
    {
        var patient = _db.AddPatient(_serviceId);
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(patient.Id)).Status); // rule 18
        _clock.Advance(TimeSpan.FromDays(1));
        _audit.Entries.Clear();

        var result = await Service.ArchiveAsync(patient.Id);

        Assert.Equal((ResultStatus.NotFound, $"Patient with ID {patient.Id} not found"), Status(result));
        Assert.Equal(Now, _db.Patients.AsNoTracking().Single().ArchivedAt); // the first archive's time stays
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task Restore_ClearsTheArchive_AndIsAudited()
    {
        var patient = _db.AddPatient(_serviceId);
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(patient.Id)).Status); // rule 18

        var result = await Service.RestoreAsync(patient.Id);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(result.Value!.ArchivedAt);
        Assert.Null(_db.Patients.AsNoTracking().Single().ArchivedAt);
        Assert.Equal(new[] { ("Patient.Archived", ""), ("Patient.Restored", "") },
            _audit.Entries.Select(e => (e.Action, e.Details)).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-044")]
    public async Task Restore_AnActivePatient_IsConflict_AndChangesNothing()
    {
        var patient = _db.AddPatient(_serviceId);

        Assert.Equal((ResultStatus.Conflict, "The patient is not archived."), Status(await Service.RestoreAsync(patient.Id)));
        Assert.Null(_db.Patients.AsNoTracking().Single().ArchivedAt);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-044")]
    [Trait("Risk", "R-085")]
    public async Task Update_AnArchivedPatient_IsConflict_AndChangesNothing()
    {
        var patient = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        var active = _db.AddPatient(_serviceId, "Ben Example", "ben@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(patient.Id)).Status); // rule 18
        _audit.Entries.Clear();

        var refused = await Service.UpdateAsync(patient.Id, TestDb.PatientDto("Ana Renamed", "ana@hospital.test", _serviceId));
        // Positive control: the same change of an active patient is saved, and only the changed name is listed.
        var saved = await Service.UpdateAsync(active.Id, TestDb.PatientDto("Ben Renamed", "ben@hospital.test", _serviceId));

        Assert.Equal((ResultStatus.Conflict, "The patient is archived."), Status(refused));
        Assert.Equal(ResultStatus.Ok, saved.Status);
        Assert.Equal(new[] { "Ana Example", "Ben Renamed" },
            _db.Patients.AsNoTracking().OrderBy(p => p.Id).AsEnumerable().Select(p => p.FullName()).ToArray());
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(("Patient.Updated", active.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), """{"ChangedFields":["LastName"]}"""),
            (entry.Action, entry.EntityId, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-044")]
    public async Task Create_WithAnArchivedPatientsEmail_IsConflict()
    {
        var archived = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(archived.Id)).Status); // rule 18
        _audit.Entries.Clear();

        var result = await Service.CreateAsync(TestDb.PatientDto("Ana Again", " ANA@hospital.test ", _serviceId));

        Assert.Equal((ResultStatus.Conflict, "A patient with this email is already registered."), Status(result));
        Assert.Equal(new[] { archived.Id }, _db.Patients.Select(p => p.Id).ToArray());
        Assert.Empty(_audit.Entries);
    }

    // Q-094 (5): an archived patient's email stays taken, also when another patient is changed to it. The database's unique
    // index refuses it as well, so only this test sees the service's own check (PatientServiceImp.UpdateAsync, RED_EVIDENCE 2026-12-08).
    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-044")]
    [Trait("Scenario", "F-02.7")]
    public async Task Update_ToAnArchivedPatientsEmail_IsConflict_AndChangesNothing()
    {
        var archived = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        var active = _db.AddPatient(_serviceId, "Ben Example", "ben@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(archived.Id)).Status); // rule 18
        _audit.Entries.Clear();
        // Rule 21 c: the archived patient holds the email.
        Assert.Equal(new (int, string, string?, string, bool)[] { (archived.Id, "Ana Example", "ana@hospital.test", TestDb.Phone, true), (active.Id, "Ben Example", "ben@hospital.test", TestDb.Phone, false) }, Stored());

        var result = await Service.UpdateAsync(active.Id, TestDb.PatientDto("Ben Example", " ANA@hospital.test ", _serviceId));

        Assert.Equal((ResultStatus.Conflict, "A patient with this email is already registered."), Status(result));
        Assert.Equal(new (int, string, string?, string, bool)[] { (archived.Id, "Ana Example", "ana@hospital.test", TestDb.Phone, true), (active.Id, "Ben Example", "ben@hospital.test", TestDb.Phone, false) }, Stored());
        Assert.Empty(_audit.Entries); // positive control: Update_AnArchivedPatient_IsConflict_AndChangesNothing finds Patient.Updated (rule 4)
    }

    private (int, string, string?, string, bool)[] Stored() =>
        _db.Patients.AsNoTracking().OrderBy(p => p.Id).AsEnumerable()
            .Select(p => (p.Id, p.FullName(), p.Email, p.Phone, p.ArchivedAt != null)).ToArray();

    // ---------- Lists (Q-095 C, G) ----------

    [Fact]
    [Trait("Risk", "R-085")]
    public async Task List_LeavesOutArchivedPatients_SortedByLastNameThenFirstName()
    {
        var zedB = _db.AddPatient(_serviceId, "Zed Bauer");
        var zedB2 = _db.AddPatient(_serviceId, "Zed Bauer"); // the same name: the lower Id comes first
        var abeA = _db.AddPatient(_serviceId, "Abe Adler");
        var zedA = _db.AddPatient(_serviceId, "Zed Adler");
        var archived = _db.AddPatient(_serviceId, "Ada Aaron");
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(archived.Id)).Status); // rule 18

        var active = await Service.GetAllAsync();
        var onlyArchived = await Service.GetAllAsync(archived: true);

        Assert.Equal(new[] { abeA.Id, zedA.Id, zedB.Id, zedB2.Id }, active.Value!.Select(p => p.Id).ToArray());
        Assert.Equal(new[] { archived.Id }, onlyArchived.Value!.Select(p => p.Id).ToArray()); // positive control (rule 4)
        Assert.Equal(Now, onlyArchived.Value!.Single().ArchivedAt);
    }

    [Theory]
    [Trait("Risk", "R-085")]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    public async Task ListArchived_ForOtherStaffThanAdmin_IsDenied_WithNothingInTheAnswer(string role)
    {
        var archived = _db.AddPatient(_serviceId);
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(archived.Id)).Status); // rule 18
        _caller.As(role);

        var result = await Service.GetAllAsync(archived: true);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
        Assert.Null(result.Error);
        Assert.Null(result.Value);
        _caller.As("Admin"); // positive control: the same request of an Admin lists the patient (rule 4)
        Assert.Equal(new[] { archived.Id }, (await Service.GetAllAsync(archived: true)).Value!.Select(p => p.Id).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-085")]
    public async Task GetById_AnArchivedPatient_IsStillRead_WithArchivedAt()
    {
        var patient = _db.AddPatient(_serviceId, "Ana Example", "ana@hospital.test");
        Assert.Equal(ResultStatus.Ok, (await Service.ArchiveAsync(patient.Id)).Status); // rule 18

        var read = await Service.GetByIdAsync(patient.Id);

        Assert.Equal(("Ana", "Example", new DateOnly(1985, 5, 20), "+447700900100", "ana@hospital.test", Now),
            (read!.FirstName, read.LastName, read.DateOfBirth, read.Phone, read.Email, read.ArchivedAt!.Value));
    }
}
