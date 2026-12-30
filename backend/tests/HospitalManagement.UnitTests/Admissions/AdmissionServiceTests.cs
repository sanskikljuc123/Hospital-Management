using System.Globalization;
using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Services.AdmissionService;
using Services.CareTeamService;
using Services.Common;

namespace HospitalManagement.UnitTests.Admissions;

/// <summary>
/// Stays in the hospital (BUSINESS_FLOWS F-22; RISK_REGISTER Q-177 … Q-188, Q-209 … Q-213, R-157, R-160, R-162, R-163, R-168): who
/// admits, transfers, changes the responsible doctor, discharges, cancels and reopens, the exact time limits, the state of the stay and the audit. The caller's
/// departments come from the real care-team service. Races, database rules and access by role are in the API tests.
/// Expected texts and instants are literals (assertion rule 2).
/// </summary>
[Trait("Category", "Security")]
public sealed class AdmissionServiceTests : IDisposable
{
    private const long Day = 86_400_000_000L; // 24 hours in microseconds (Q-180)
    private const string OnlyOwnDepartment = "You can admit a patient only to your own department";
    private const string DoctorNotOfDepartment = "The responsible doctor must work in the department of the admission";
    private const string OutsideLast24Hours = "The admission time must be within the last 24 hours";
    private const string HasOpen = "The patient already has an open admission";
    private const string Overlaps = "The admission must not start before the end of the patient's last stay";
    private const string OnlyDepartmentDoctor = "Only a doctor of the patient's current department can discharge the patient";
    private const string DischargeTime = "The discharge must be after the admission and not in the future";
    private const string OnlyTransfer = "Only a doctor of the patient's current department can transfer the patient";
    private const string OnlyChangeDoctor = "Only a doctor of the patient's current department can change the responsible doctor";
    private const string TransferTooEarly = "The transfer must be after the admission and the last transfer";
    private const string NotBeforeDischarge = "The transfer must be before the discharge";
    private const string NotOpen = "This admission is already discharged or cancelled";
    private const string OnlyCancel = "Only a doctor of the current department or the nurse who admitted the patient can cancel the admission";
    private const string NotDischarged = "Only a discharged admission can be reopened";
    private const string NotLatest = "The patient has a later stay; only the latest discharge can be reopened";
    private const string NotInDepartment = "The patient is not in this department";
    private const string NoTransfer = "The admission has no transfer to correct";
    private const string DepartmentGone = "The department of this admission no longer exists";
    private const string Archived = "The patient is archived.";
    private const string DoctorNotLinked = "This account is not linked to a doctor profile";
    private const string NurseNotLinked = "This account is not linked to a nurse profile";
    private static readonly DateTime Start = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc); // TestClock.Now

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly FakeCaller _caller = new();
    private readonly FakeTimeProvider _clock = TestClock.Create();
    private readonly AuditSpy _audit = new();
    private readonly int _x, _y, _patientId;
    private readonly Dictionary<string, int> _staff = new();

    /// <summary>
    /// Department X with the doctors responsible and colleague and the nurses nurse and otherNurse; department Y with
    /// outsideDoctor, outsideNurse and assignedNurse, who also works in X for one hour from <see cref="Start"/>.
    /// </summary>
    public AdmissionServiceTests()
    {
        _x = AddDepartment("X");
        _y = AddDepartment("Y");
        _patientId = _db.AddPatient(_db.AddService().Id).Id;
        foreach (var (key, department) in new (string, int?)[]
                 {
                     ("responsible", _x), ("colleague", _x), ("outsideDoctor", _y), ("doctorWithoutDepartment", null)
                 })
        {
            var doctor = _db.AddDoctor(key);
            doctor.DepartmentId = department;
            doctor.UserId = _db.AddUser("sub-" + key, key).Id;
            _db.SaveChanges();
            _staff[key] = doctor.Id;
        }
        foreach (var (key, department) in new (string, int?)[]
                 {
                     ("nurse", _x), ("otherNurse", _x), ("outsideNurse", _y), ("assignedNurse", _y)
                 })
        {
            var nurse = new Nurse { FirstName = "Test", LastName = key, DepartmentId = department, UserId = _db.AddUser("sub-" + key, key).Id };
            _db.Nurses.Add(nurse);
            _db.SaveChanges();
            _staff[key] = nurse.Id;
        }
        _db.NurseAssignments.Add(new NurseAssignment
        {
            NurseId = _staff["assignedNurse"], DepartmentId = _x, StartsAt = Start, EndsAt = Start.AddHours(1)
        });
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private AdmissionService Service => new(_db, _caller, _audit, new CareTeamService(_db, _caller, _clock), _clock);

    private int AddDepartment(string name)
    {
        var department = new Department { Name = name };
        _db.Departments.Add(department);
        _db.SaveChanges();
        return department.Id;
    }

    /// <summary>Signs in one of the staff of the constructor; "unlinkedDoctor" and "unlinkedNurse" have no profile.</summary>
    private AdmissionServiceTests As(string key)
    {
        _caller.As(key.EndsWith("urse", StringComparison.Ordinal) ? Roles.Nurse
            : key == "admin" ? Roles.Admin : Roles.Doctor).Subject = "sub-" + key;
        return this;
    }

    private AdmissionCreateDto Request(DateTime? admittedAt = null, int? patientId = null, int? departmentId = null, int? doctorId = null) => new()
    {
        PatientId = patientId ?? _patientId, DepartmentId = departmentId ?? _x, ResponsibleDoctorId = doctorId ?? _staff["responsible"],
        Type = AdmissionType.Emergency, AdmittedAt = admittedAt
    };

    private static AdmissionDischargeCorrectionDto Reason() => new() { Reason = "Discharged the wrong patient" };

    private static AdmissionTransferCorrectionDto Wrong(int departmentId) =>
        new() { DepartmentId = departmentId, Reason = "Moved to the wrong department" };

    private static AdmissionDischargeDto At(DateTime? dischargedAt) => new() { DischargedAt = dischargedAt };

    /// <summary>A setup step: it must succeed (rule 18), or the test would pass for another reason.</summary>
    private static AdmissionDto Accepted(ServiceResult<AdmissionDto> result)
    {
        Assert.True(result.Success, $"the request must be accepted, got {result.Status}: {result.Error}");
        return result.Value!;
    }

    private async Task<int> AdmitAsync(string by = "nurse", DateTime? admittedAt = null) =>
        Accepted(await As(by).Service.AdmitAsync(Request(admittedAt))).Id;

    /// <summary>An admission at <see cref="Start"/>, discharged an hour later by a doctor of X; the clock then shows 13:00.</summary>
    private async Task<int> DischargedStayAsync()
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("responsible").Service.DischargeAsync(id, At(null)));
        return id;
    }

    private async Task<int> CancelledStayAsync()
    {
        var id = await AdmitAsync();
        Accepted(await As("responsible").Service.CancelAsync(id));
        return id;
    }

    /// <summary>To Y under its doctor, or to X under the responsible doctor.</summary>
    private AdmissionTransferDto ToY(DateTime? at = null, int? doctorId = null) => new()
    {
        DepartmentId = _y, ResponsibleDoctorId = doctorId ?? _staff["outsideDoctor"], TransferredAt = at
    };

    private AdmissionTransferDto BackToX(DateTime? at = null) => new()
    {
        DepartmentId = _x, ResponsibleDoctorId = _staff["responsible"], TransferredAt = at
    };

    private AdmissionResponsibleDoctorDto Under(string doctor) => new() { ResponsibleDoctorId = _staff.GetValueOrDefault(doctor, int.MaxValue) };

    /// <summary>Every stored stay with its changes and every audit action, as one text: what a refusal must leave unchanged (rule 5).</summary>
    private string Stored() =>
        string.Join(";", _db.Admissions.AsNoTracking().OrderBy(a => a.Id).AsEnumerable()
            .Select(a => string.Create(CultureInfo.InvariantCulture, $"{a.Id} {a.Status} {a.AdmittedAt:O} {a.DischargedAt:O} {a.DepartmentId} {a.ResponsibleDoctorId}")))
        + "|" + string.Join(";", _db.AdmissionChanges.AsNoTracking().OrderBy(c => c.Id).AsEnumerable()
            .Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Id} {c.CorrectedAt:O}")))
        + "|" + string.Join(",", _audit.Actions);

    private void AssertRefused(ServiceResult<AdmissionDto> result, ResultStatus status, string error, string before)
    {
        Assert.Equal((status, error), (result.Status, result.Error));
        Assert.Equal(before, Stored());
    }

    /// <summary>The administrator's correction is a 409 with this text and changes nothing: what is stored is read before the call.</summary>
    private async Task AssertCorrectionRefusedAsync(int id, AdmissionTransferCorrectionDto dto, string error)
    {
        var before = Stored();
        AssertRefused(await As("admin").Service.CorrectTransferAsync(id, dto), ResultStatus.Conflict, error, before);
    }

    // ---------- Admit ----------

    [Theory]
    [InlineData("colleague", 0L)]
    [InlineData("nurse", 0L)]
    [InlineData("assignedNurse", 0L)]
    [InlineData("assignedNurse", 3_600_000_000L - 1)] // the last microsecond of her assignment
    [Trait("Risk", "R-157")]
    [Trait("Scenario", "F-22.1")]
    public async Task Admit_ByLinkedStaffOfTheDepartment_OpensTheStay(string by, long microsecondsAfterStart)
    {
        _clock.Advance(TimeSpan.FromMicroseconds(microsecondsAfterStart));
        var now = Start.AddMicroseconds(microsecondsAfterStart);

        var stay = Accepted(await As(by).Service.AdmitAsync(Request()));

        Assert.Equal((_patientId, "Test Patient", _x, _staff["responsible"], "Test responsible", AdmissionType.Emergency, AdmissionStatus.Admitted, now, null),
            (stay.PatientId, stay.PatientName, stay.DepartmentId, stay.ResponsibleDoctorId, stay.ResponsibleDoctorName, stay.Type, stay.Status, stay.AdmittedAt, stay.DischargedAt));
        var stored = _db.Admissions.AsNoTracking().Single();
        var isNurse = by != "colleague";
        Assert.Equal((stay.Id, isNurse ? null : _staff[by], isNurse ? _staff[by] : (int?)null, now),
            (stored.Id, stored.AdmittedByDoctorId, stored.AdmittedByNurseId, stored.CreatedAt));
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.1")]
    public async Task Admit_IsAudited_WithIdsDepartmentAndTimeOnly()
    {
        var id = await AdmitAsync(admittedAt: Start.AddHours(-2));

        // The exact entry an administrator reads: an allowlist of fields (rule 4, Q-181).
        Assert.Equal(("Admission.Created", "Admission", id.ToString(CultureInfo.InvariantCulture),
                $$"""{"PatientId":{{_patientId}},"DepartmentId":{{_x}},"ResponsibleDoctorId":{{_staff["responsible"]}},"AdmittedAt":"2026-03-10T10:00:00Z"}"""),
            Assert.Single(_audit.Entries));
    }

    [Theory]
    [InlineData("outsideDoctor", 0L)]
    [InlineData("outsideNurse", 0L)]
    [InlineData("doctorWithoutDepartment", 0L)]
    [InlineData("assignedNurse", 3_600_000_000L)] // exactly the end of her assignment
    [Trait("Risk", "R-157")]
    [Trait("Scenario", "F-22.2")]
    public async Task Admit_ToAnotherDepartment_IsForbidden_NothingStored(string by, long microsecondsAfterStart)
    {
        _clock.Advance(TimeSpan.FromMicroseconds(microsecondsAfterStart));
        var before = Stored();

        AssertRefused(await As(by).Service.AdmitAsync(Request()), ResultStatus.Forbidden, OnlyOwnDepartment, before);
        await AdmitAsync(); // the same request by a nurse of X (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-157")]
    [Trait("Scenario", "F-22.2")]
    public async Task Admit_ByANurseWhoseAssignmentWasEndedEarly_IsForbidden()
    {
        var assignment = _db.NurseAssignments.Single();
        assignment.EndsAt = Start;
        _db.SaveChanges();
        var before = Stored();

        AssertRefused(await As("assignedNurse").Service.AdmitAsync(Request()), ResultStatus.Forbidden, OnlyOwnDepartment, before);
        assignment.EndsAt = Start.AddMicroseconds(1);
        _db.SaveChanges();
        await AdmitAsync("assignedNurse"); // the same request while it lasts (rule 4)
    }

    [Theory]
    [InlineData("admit", OnlyOwnDepartment)]
    [InlineData("cancel", OnlyCancel)]
    [Trait("Risk", "R-157")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.2")]
    [Trait("Scenario", "F-22.4")]
    public async Task AdmitOrCancel_ByANurseWithoutAnyDepartment_IsForbidden(string act, string reason)
    {
        // She worked in X only through her assignment, and it has ended.
        _db.Nurses.Single(n => n.Id == _staff["assignedNurse"]).DepartmentId = null;
        _db.SaveChanges();
        var id = await AdmitAsync("assignedNurse"); // while it lasts she admits (rule 4)
        Func<Task<ServiceResult<AdmissionDto>>> send = act == "admit" ? () => Service.AdmitAsync(Request()) : () => Service.CancelAsync(id);
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await send(), ResultStatus.Forbidden, reason, before);
    }

    [Theory]
    [InlineData("unlinkedDoctor", DoctorNotLinked)]
    [InlineData("unlinkedNurse", NurseNotLinked)]
    [Trait("Risk", "R-157")]
    [Trait("Scenario", "F-22.2")]
    public async Task EachAction_ByUnlinkedStaff_IsForbiddenWithTheProfileReason(string by, string reason)
    {
        var id = await AdmitAsync();
        var before = Stored();

        AssertRefused(await As(by).Service.AdmitAsync(Request()), ResultStatus.Forbidden, reason, before);
        AssertRefused(await As(by).Service.TransferAsync(id, ToY()), ResultStatus.Forbidden, reason, before);
        AssertRefused(await As(by).Service.ChangeResponsibleDoctorAsync(id, Under("colleague")), ResultStatus.Forbidden, reason, before);
        AssertRefused(await As(by).Service.DischargeAsync(id, At(null)), ResultStatus.Forbidden, reason, before);
        AssertRefused(await As(by).Service.CancelAsync(id), ResultStatus.Forbidden, reason, before);
    }

    [Theory]
    [InlineData("outsideDoctor")]
    [InlineData("doctorWithoutDepartment")]
    [InlineData("missing")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.2")]
    public async Task Admit_ResponsibleDoctorNotOfTheDepartment_IsInvalid(string doctor)
    {
        var before = Stored();

        var result = await As("nurse").Service.AdmitAsync(Request(doctorId: _staff.GetValueOrDefault(doctor, int.MaxValue)));

        AssertRefused(result, ResultStatus.Invalid, DoctorNotOfDepartment, before);
        Accepted(await Service.AdmitAsync(Request())); // the same request with a doctor of X (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.1")]
    public async Task Admit_ResponsibleDoctorWithoutAnAccount_IsAccepted()
    {
        var doctor = _db.AddDoctor("Unlinked");
        doctor.DepartmentId = _x;
        _db.SaveChanges();

        var stay = Accepted(await As("nurse").Service.AdmitAsync(Request(doctorId: doctor.Id)));

        Assert.Equal((doctor.Id, "Test Unlinked"), (stay.ResponsibleDoctorId, stay.ResponsibleDoctorName));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(-Day + 1)]
    [InlineData(-Day)] // exactly 24 hours is still accepted
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.1")]
    public async Task Admit_TimeInTheLast24Hours_IsStoredAsSent(long microseconds)
    {
        var sent = Start.AddMicroseconds(microseconds);

        var stay = Accepted(await As("nurse").Service.AdmitAsync(Request(sent)));

        Assert.Equal((sent, DateTimeKind.Utc), (stay.AdmittedAt, stay.AdmittedAt.Kind)); // rule 17
        Assert.Equal((sent, Start), _db.Admissions.AsNoTracking().Select(a => new { a.AdmittedAt, a.CreatedAt }).AsEnumerable()
            .Select(a => (a.AdmittedAt, a.CreatedAt)).Single());
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(-Day - 1)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.2")]
    public async Task Admit_TimeOutsideTheLast24Hours_IsInvalid(long microseconds)
    {
        var before = Stored();

        var result = await As("nurse").Service.AdmitAsync(Request(Start.AddMicroseconds(microseconds)));

        AssertRefused(result, ResultStatus.Invalid, OutsideLast24Hours, before);
        Accepted(await Service.AdmitAsync(Request(Start.AddMicroseconds(-Day)))); // the same request at the limit (rule 4)
    }

    [Theory]
    [InlineData(null, 0L)]
    [InlineData(-Day * 10, -Day * 10)] // exactly 24 hours before the whole microsecond
    [InlineData(7L, 0L)] // later than the clock, but inside the same microsecond
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.1")]
    public async Task Admit_BetweenTwoMicroseconds_StoresWholeMicroseconds(long? sentTicks, long storedTicks)
    {
        _clock.Advance(TimeSpan.FromTicks(5)); // PostgreSQL stores microseconds: 10 ticks
        DateTime? sent = sentTicks is { } ticks ? Start.AddTicks(ticks) : null;

        var stay = Accepted(await As("nurse").Service.AdmitAsync(Request(sent)));

        Assert.Equal(Start.AddTicks(storedTicks), stay.AdmittedAt);
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task Admit_PatientWithAnOpenStay_IsConflict_TheFirstStays()
    {
        await AdmitAsync();
        var otherPatient = _db.AddPatient(_db.Services.First().Id, "Other Patient").Id;
        var before = Stored();

        AssertRefused(await Service.AdmitAsync(Request()), ResultStatus.Conflict, HasOpen, before);
        Accepted(await Service.AdmitAsync(Request(patientId: otherPatient))); // another patient's stay blocks nothing (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task Admit_AfterACancelledStay_IsAccepted_AlsoFromTheSameTime()
    {
        await CancelledStayAsync();

        await AdmitAsync(admittedAt: Start);

        Assert.Equal(new[] { AdmissionStatus.Cancelled, AdmissionStatus.Admitted },
            _db.Admissions.AsNoTracking().OrderBy(a => a.Id).Select(a => a.Status).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task Admit_BeforeTheEndOfTheLastStay_IsConflict_FromItsEnd_IsAccepted()
    {
        await DischargedStayAsync(); // 12:00 to 13:00
        var end = Start.AddHours(1);
        var before = Stored();

        AssertRefused(await As("nurse").Service.AdmitAsync(Request(end.AddMicroseconds(-1))), ResultStatus.Conflict, Overlaps, before);
        Assert.Equal(end, Accepted(await Service.AdmitAsync(Request(end))).AdmittedAt);
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.15")]
    public async Task Admit_ArchivedPatient_IsConflict()
    {
        var patient = _db.Patients.Single();
        patient.ArchivedAt = Start;
        _db.SaveChanges();
        var before = Stored();

        AssertRefused(await As("nurse").Service.AdmitAsync(Request()), ResultStatus.Conflict, Archived, before);
        patient.ArchivedAt = null;
        _db.SaveChanges();
        await AdmitAsync(); // the same patient, restored (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.2")]
    public async Task Admit_UnknownPatientOrDepartment_IsInvalid()
    {
        var before = Stored();
        As("nurse");

        AssertRefused(await Service.AdmitAsync(Request(patientId: 987654)), ResultStatus.Invalid, "Patient with ID 987654 not found", before);
        AssertRefused(await Service.AdmitAsync(Request(departmentId: 876543)), ResultStatus.Invalid, "Department with ID 876543 not found", before);
        await AdmitAsync(); // rule 4
    }

    // ---------- Transfer ----------

    [Theory]
    [InlineData("responsible")]
    [InlineData("colleague")]
    [Trait("Risk", "R-163")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.6")]
    public async Task Transfer_ByADoctorOfTheCurrentDepartment_MovesTheStay_KeepsWhereItWas_Audited(string by)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As(by).Service.TransferAsync(id, ToY()));

        Assert.Equal((id, _y, _staff["outsideDoctor"], "Test outsideDoctor", AdmissionStatus.Admitted, Start),
            (stay.Id, stay.DepartmentId, stay.ResponsibleDoctorId, stay.ResponsibleDoctorName, stay.Status, stay.AdmittedAt));
        var transfer = Assert.Single(stay.Transfers);
        Assert.Equal((_x, _y, Start.AddHours(1)), (transfer.FromDepartmentId, transfer.ToDepartmentId, transfer.TransferredAt));
        var kept = Assert.Single(_db.AdmissionChanges.AsNoTracking());
        Assert.Equal((id, _x, _y, _staff["responsible"], Start.AddHours(1)),
            (kept.AdmissionId, kept.FromDepartmentId, kept.ToDepartmentId, kept.FromDoctorId, kept.ChangedAt));
        // The exact entry an administrator reads: ids, departments and the time only (rule 4, Q-181).
        Assert.Equal(new[] { "Admission.Created", "Admission.Transferred" }, _audit.Actions.ToArray());
        Assert.Equal(("Admission", id.ToString(CultureInfo.InvariantCulture),
                $$"""{"PatientId":{{_patientId}},"FromDepartmentId":{{_x}},"DepartmentId":{{_y}},"ResponsibleDoctorId":{{_staff["outsideDoctor"]}},"TransferredAt":"2026-03-10T13:00:00Z"}"""),
            (_audit.Entries[1].EntityType, _audit.Entries[1].EntityId, _audit.Entries[1].Details));
    }

    [Theory]
    [InlineData("outsideDoctor")] // a doctor of the new department does not fetch the patient
    [InlineData("doctorWithoutDepartment")]
    [InlineData("responsible")] // moves to Y below
    [InlineData("nurse")] // the API refuses a nurse by role; the service does too
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.6")]
    public async Task TransferOrChangeOfDoctor_ByAnyoneButADoctorOfTheCurrentDepartment_IsForbidden(string by)
    {
        var id = await AdmitAsync();
        MoveDoctor("responsible", _y);
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await As(by).Service.TransferAsync(id, ToY()), ResultStatus.Forbidden, OnlyTransfer, before);
        AssertRefused(await Service.ChangeResponsibleDoctorAsync(id, Under("colleague")), ResultStatus.Forbidden, OnlyChangeDoctor, before);
        Accepted(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under("colleague"))); // a doctor who works in X (rule 4)
        _clock.Advance(TimeSpan.FromMinutes(1)); // a transfer is after a change of doctor (Q-197)
        Accepted(await Service.TransferAsync(id, ToY()));
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.6")]
    public async Task AfterATransfer_OnlyTheNewDepartmentsDoctorsAct()
    {
        var id = await AdmitAsync("nurse");
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("responsible").Service.TransferAsync(id, ToY()));
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await Service.TransferAsync(id, BackToX()), ResultStatus.Forbidden, OnlyTransfer, before);
        AssertRefused(await Service.ChangeResponsibleDoctorAsync(id, Under("colleague")), ResultStatus.Forbidden, OnlyChangeDoctor, before);
        AssertRefused(await Service.DischargeAsync(id, At(null)), ResultStatus.Forbidden, OnlyDepartmentDoctor, before);
        AssertRefused(await Service.CancelAsync(id), ResultStatus.Forbidden, OnlyCancel, before);
        AssertRefused(await As("nurse").Service.CancelAsync(id), ResultStatus.Forbidden, OnlyCancel, before); // she admitted (Q-183)
        Assert.Equal(AdmissionStatus.Cancelled, Accepted(await As("outsideDoctor").Service.CancelAsync(id)).Status);
    }

    [Theory]
    [InlineData("discharged")]
    [InlineData("cancelled")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    public async Task TransferOrChangeOfDoctor_AStayThatIsOver_IsConflict(string state)
    {
        var id = state == "discharged" ? await DischargedStayAsync() : await CancelledStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        // Positive control (rule 4): TransferOrChangeOfDoctor_ByAnyoneBut* ends with both on an open stay.
        AssertRefused(await As("responsible").Service.TransferAsync(id, ToY()), ResultStatus.Conflict, NotOpen, before);
        AssertRefused(await Service.ChangeResponsibleDoctorAsync(id, Under("colleague")), ResultStatus.Conflict, NotOpen, before);
    }

    [Theory]
    [InlineData("colleague", false)] // a doctor of the department the patient leaves
    [InlineData("doctorWithoutDepartment", false)]
    [InlineData("missing", false)]
    [InlineData("colleague", true)]
    [InlineData("doctorWithoutDepartment", true)]
    [InlineData("missing", true)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.23")]
    public async Task Transfer_ResponsibleDoctorNotOfTheNewDepartment_IsInvalid(string doctor, bool discharged)
    {
        var (id, at) = await StayAnHourAgoAsync(discharged);
        var before = Stored();

        AssertRefused(await As("colleague").Service.TransferAsync(id, ToY(at, _staff.GetValueOrDefault(doctor, int.MaxValue))),
            ResultStatus.Invalid, "The responsible doctor must work in the new department", before);
        Accepted(await Service.TransferAsync(id, ToY(at))); // the same request with a doctor of Y (rule 4)
    }

    /// <summary>An admission at 12:00, open or discharged at 13:00, the time now; and the time a transfer of it sends: none, or 12:30.</summary>
    private async Task<(int Id, DateTime? At)> StayAnHourAgoAsync(bool discharged)
    {
        if (discharged) return (await DischargedStayAsync(), Start.AddMinutes(30));
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        return (id, null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.23")]
    public async Task Transfer_ToTheSameOrAnUnknownDepartment_IsInvalid(bool discharged)
    {
        var (id, at) = await StayAnHourAgoAsync(discharged);
        var before = Stored();
        var unknown = ToY(at);
        unknown.DepartmentId = 876543;

        AssertRefused(await As("colleague").Service.TransferAsync(id, BackToX(at)), ResultStatus.Invalid, "The patient is already in this department", before);
        AssertRefused(await Service.TransferAsync(id, unknown), ResultStatus.Invalid, "Department with ID 876543 not found", before);
        Accepted(await Service.TransferAsync(id, ToY(at))); // rule 4
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(-Day)] // exactly 24 hours is still accepted
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    public async Task Transfer_TimeInTheLast24Hours_IsStoredAsSent(long microseconds)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromDays(3));
        var sent = Start.AddDays(3).AddMicroseconds(microseconds);

        var stay = Accepted(await As("colleague").Service.TransferAsync(id, ToY(sent)));

        var transferredAt = Assert.Single(stay.Transfers).TransferredAt;
        Assert.Equal((sent, DateTimeKind.Utc), (transferredAt, transferredAt.Kind)); // rule 17
        Assert.Equal(sent, _db.AdmissionChanges.AsNoTracking().Single().ChangedAt);
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(-Day - 1)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    public async Task Transfer_TimeOutsideTheLast24Hours_IsInvalid(long microseconds)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromDays(3));
        var now = Start.AddDays(3);
        var before = Stored();

        AssertRefused(await As("colleague").Service.TransferAsync(id, ToY(now.AddMicroseconds(microseconds))),
            ResultStatus.Invalid, "The transfer time must be within the last 24 hours", before);
        Accepted(await Service.TransferAsync(id, ToY(now.AddMicroseconds(-Day)))); // the same request at the limit (rule 4)
    }

    [Theory]
    [InlineData(false, 0L, false)] // exactly the admission, or the last transfer
    [InlineData(false, -10L, false)]
    [InlineData(false, 7L, false)] // later, but inside the same microsecond
    [InlineData(true, 0L, false)]
    [InlineData(true, -10L, false)]
    [InlineData(true, 7L, false)]
    [InlineData(false, 0L, true)]
    [InlineData(false, -10L, true)]
    [InlineData(false, 7L, true)]
    [InlineData(true, 0L, true)]
    [InlineData(true, -10L, true)]
    [InlineData(true, 7L, true)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.23")]
    public async Task Transfer_AtOrBeforeTheAdmissionOrTheLastTransfer_IsInvalid(bool second, long ticks, bool discharged)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        var last = second ? Start.AddHours(1) : Start;
        if (second) Accepted(await As("colleague").Service.TransferAsync(id, ToY(last)));
        As(second ? "outsideDoctor" : "colleague");
        if (discharged) Accepted(await Service.DischargeAsync(id, At(null)));
        AdmissionTransferDto Move(DateTime at) => second ? BackToX(at) : ToY(at);
        var before = Stored();

        AssertRefused(await Service.TransferAsync(id, Move(last.AddTicks(ticks))), ResultStatus.Invalid, TransferTooEarly, before);
        var stay = Accepted(await Service.TransferAsync(id, Move(last.AddTicks(10)))); // one microsecond after it (rule 4)
        Assert.Equal(second
            ? new[] { (_x, _y, Start.AddHours(1)), (_y, _x, Start.AddHours(1).AddTicks(10)) }
            : new[] { (_x, _y, Start.AddTicks(10)) }, stay.Transfers.Select(t => (t.FromDepartmentId, t.ToDepartmentId, t.TransferredAt)).ToArray());
    }

    [Theory]
    [InlineData(0L)] // exactly the last transfer
    [InlineData(-10L)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task Discharge_AtOrBeforeTheLastOfTwoTransfers_IsInvalid(long ticks)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(3));
        Accepted(await As("colleague").Service.TransferAsync(id, ToY(Start.AddHours(1))));
        Accepted(await As("outsideDoctor").Service.TransferAsync(id, BackToX(Start.AddHours(2))));
        var before = Stored();

        AssertRefused(await As("colleague").Service.DischargeAsync(id, At(Start.AddHours(2).AddTicks(ticks))),
            ResultStatus.Invalid, "The discharge must be after the last transfer", before);
        Accepted(await Service.DischargeAsync(id, At(Start.AddHours(2).AddTicks(10)))); // one microsecond after it (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_AfterATransfer_ReturnsToTheLastDepartment()
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("colleague").Service.TransferAsync(id, ToY(Start.AddMinutes(30))));
        Accepted(await As("outsideDoctor").Service.DischargeAsync(id, At(null)));

        var stay = Accepted(await As("admin").Service.CorrectDischargeAsync(id, Reason()));

        Assert.Equal((AdmissionStatus.Admitted, _y, _staff["outsideDoctor"], 1),
            (stay.Status, stay.DepartmentId, stay.ResponsibleDoctorId, stay.Transfers.Count));
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.11")]
    public async Task AnotherPatientsTransfer_LimitsNoTimeOfThisStay()
    {
        var other = Accepted(await As("nurse").Service.AdmitAsync(Request(patientId: _db.AddPatient(_db.AddService().Id).Id))).Id;
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(3));
        Accepted(await As("colleague").Service.TransferAsync(other, ToY(Start.AddHours(2))));

        Accepted(await Service.TransferAsync(id, ToY(Start.AddMinutes(30))));
        var stay = Accepted(await As("outsideDoctor").Service.DischargeAsync(id, At(Start.AddHours(1))));

        Assert.Equal((Start.AddHours(1), Start.AddMinutes(30)), (stay.DischargedAt, Assert.Single(stay.Transfers).TransferredAt));
    }

    // ---------- A transfer missed until after the discharge (Q-209 … Q-213) ----------

    [Theory]
    [InlineData("responsible")]
    [InlineData("colleague")]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-14.1")]
    public async Task LateTransfer_ByADoctorOfTheStaysDepartment_StaysDischarged_ShowsTheMove_Audited(string by)
    {
        var id = await DischargedStayAsync(); // 12:00 to 13:00
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As(by).Service.TransferAsync(id, ToY(Start.AddMinutes(30))));

        Assert.Equal((id, _y, _staff["outsideDoctor"], "Test outsideDoctor", AdmissionStatus.Discharged, Start, Start.AddHours(1)),
            (stay.Id, stay.DepartmentId, stay.ResponsibleDoctorId, stay.ResponsibleDoctorName, stay.Status, stay.AdmittedAt, stay.DischargedAt));
        Assert.Equal(new[] { (_x, _y, Start.AddMinutes(30)) }, Moves(stay));
        var kept = Assert.Single(_db.AdmissionChanges.AsNoTracking());
        Assert.Equal((id, _x, _y, _staff["responsible"], Start.AddMinutes(30)),
            (kept.AdmissionId, kept.FromDepartmentId, kept.ToDepartmentId, kept.FromDoctorId, kept.ChangedAt));
        Assert.Equal(new[] { "Admission.Created", "Admission.Discharged", "Admission.Transferred" }, _audit.Actions.ToArray());
        Assert.Equal(("Admission", id.ToString(CultureInfo.InvariantCulture),
                $$"""{"PatientId":{{_patientId}},"FromDepartmentId":{{_x}},"DepartmentId":{{_y}},"ResponsibleDoctorId":{{_staff["outsideDoctor"]}},"TransferredAt":"2026-03-10T12:30:00Z"}"""),
            (_audit.Entries[2].EntityType, _audit.Entries[2].EntityId, _audit.Entries[2].Details));
    }

    private static (int From, int To, DateTime At)[] Moves(AdmissionDto stay) =>
        stay.Transfers.Select(t => (t.FromDepartmentId, t.ToDepartmentId, t.TransferredAt)).ToArray();

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_ThirtyOneDaysBack_IsStoredAsSent()
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromDays(2));
        Accepted(await As("colleague").Service.DischargeAsync(id, At(null)));
        _clock.Advance(TimeSpan.FromDays(30));
        var sent = Start.AddDays(1).AddMicroseconds(1);

        var stay = Accepted(await Service.TransferAsync(id, ToY(sent)));

        var transferredAt = Assert.Single(stay.Transfers).TransferredAt;
        Assert.Equal((sent, DateTimeKind.Utc), (transferredAt, transferredAt.Kind)); // rule 17
        Assert.Equal(sent, _db.AdmissionChanges.AsNoTracking().Single().ChangedAt);
        Assert.Equal(Start.AddDays(2), _db.Admissions.AsNoTracking().Single().DischargedAt);
    }

    [Theory]
    [InlineData(0L)] // exactly the discharge
    [InlineData(10L)]
    [InlineData(72_000_000_000L)] // 15:00, an hour in the future
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_AtOrAfterTheDischarge_IsInvalid(long ticks)
    {
        var id = await DischargedStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var discharge = Start.AddHours(1);
        var before = Stored();

        AssertRefused(await As("colleague").Service.TransferAsync(id, ToY(discharge.AddTicks(ticks))), ResultStatus.Invalid, NotBeforeDischarge, before);
        var stay = Accepted(await Service.TransferAsync(id, ToY(discharge.AddTicks(-10)))); // one microsecond before it (rule 4)
        Assert.Equal(discharge.AddTicks(-10), Assert.Single(stay.Transfers).TransferredAt);
    }

    [Theory]
    [InlineData("record")] // 12:45
    [InlineData("discharge letter")] // 13:30
    [InlineData("change of doctor")] // 12:45
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_BeforeARecordOrAChangeOfDoctor_IsAccepted(string entry)
    {
        // Positive control (rule 4): Transfer_AtOrBeforeTheLastChangeOfDoctorOrRecord_* refuses it on an open stay.
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromMinutes(45));
        if (entry == "change of doctor") Accepted(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));
        if (entry == "record") AddRecord(id, Now);
        _clock.Advance(TimeSpan.FromMinutes(15));
        Accepted(await As("colleague").Service.DischargeAsync(id, At(null)));
        _clock.Advance(TimeSpan.FromMinutes(30));
        if (entry == "discharge letter") AddRecord(id, Now);
        var records = Records();
        Assert.Equal(entry == "change of doctor" ? 0 : 1, records.Length);

        var stay = Accepted(await Service.TransferAsync(id, ToY(Start.AddMinutes(30))));

        Assert.Equal(new[] { (_x, _y, Start.AddMinutes(30)) }, Moves(stay));
        Assert.Equal(records, Records());
    }

    /// <summary>Every stored medical record with all its fields.</summary>
    private string[] Records() => _db.MedicalRecords.AsNoTracking().OrderBy(m => m.Id).AsEnumerable()
        .Select(m => System.Text.Json.JsonSerializer.Serialize(m)).ToArray();

    [Theory]
    [InlineData("outsideDoctor")] // a doctor of the new department does not fetch a former patient
    [InlineData("doctorWithoutDepartment")]
    [InlineData("responsible")] // moves to Y below
    [InlineData("nurse")] // the API refuses a nurse by role; the service does too
    [Trait("Risk", "R-163")]
    [Trait("Risk", "R-168")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_ByAnyoneElse_IsForbidden(string by)
    {
        var id = await DischargedStayAsync();
        MoveDoctor("responsible", _y);
        var before = Stored();

        AssertRefused(await As(by).Service.TransferAsync(id, ToY(Start.AddMinutes(30))), ResultStatus.Forbidden, OnlyTransfer, before);
        Accepted(await As("colleague").Service.TransferAsync(id, ToY(Start.AddMinutes(30)))); // a doctor who works in X (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.23")]
    public async Task Transfer_ACancelledStay_WithATime_IsConflict()
    {
        // Positive control (rule 4): LateTransfer_ByADoctorOfTheStaysDepartment_* sends the same on a discharged stay.
        var id = await CancelledStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await As("responsible").Service.TransferAsync(id, ToY(Start.AddMinutes(30))), ResultStatus.Conflict, NotOpen, before);
    }

    [Theory]
    [InlineData(false)] // X to Y, where Z is right
    [InlineData(true)] // X to Y to Z, where Y never happened
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.16")]
    public async Task LateTransfer_AfterCorrections_ShowsOnlyTheRightMove(bool wrongMiddle)
    {
        var id = await TransferredStayAsync(); // to Y at 13:00
        _clock.Advance(TimeSpan.FromHours(1));
        var toZ = ToZ(Start.AddMinutes(30)); // before the wrong transfer
        var z = toZ.DepartmentId!.Value;
        if (wrongMiddle)
            Accepted(await As("outsideDoctor").Service.TransferAsync(id,
                new AdmissionTransferDto { DepartmentId = z, ResponsibleDoctorId = toZ.ResponsibleDoctorId }));
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As(wrongMiddle ? "thirdDoctor" : "outsideDoctor").Service.DischargeAsync(id, At(null)));
        if (wrongMiddle) Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(z)));
        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));

        var stay = Accepted(await As("colleague").Service.TransferAsync(id, toZ));

        Assert.Equal((z, _staff["thirdDoctor"], AdmissionStatus.Discharged, Start.AddHours(3)),
            (stay.DepartmentId, stay.ResponsibleDoctorId, stay.Status, stay.DischargedAt));
        Assert.Equal(new[] { (_x, z, Start.AddMinutes(30)) }, Moves(stay));
        Assert.Equal(wrongMiddle ? new DateTime?[] { Now, Now, null } : new DateTime?[] { Now, null }, Marks(id));
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_AddsAForgottenMiddleDepartment_InOrder()
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var toZ = ToZ();
        var z = toZ.DepartmentId!.Value;
        Accepted(await As("colleague").Service.TransferAsync(id, toZ)); // Y in between was forgotten
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("thirdDoctor").Service.DischargeAsync(id, At(null)));
        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(z)));

        Accepted(await As("colleague").Service.TransferAsync(id, ToY(Start.AddMinutes(30))));
        toZ.TransferredAt = Start.AddHours(1);
        var stay = Accepted(await As("outsideDoctor").Service.TransferAsync(id, toZ));

        Assert.Equal(new[] { (_x, _y, Start.AddMinutes(30)), (_y, z, Start.AddHours(1)) }, Moves(stay));
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.15")]
    public async Task LateTransfer_ArchivedPatient_IsConflict_UntilRestored()
    {
        var id = await DischargedStayAsync();
        var at = Start.AddMinutes(30);
        var patient = _db.Patients.Single();
        patient.ArchivedAt = Start.AddHours(1);
        _db.SaveChanges();
        var before = Stored();

        AssertRefused(await As("colleague").Service.TransferAsync(id, ToY(at)), ResultStatus.Conflict, Archived, before);
        // The order of the reasons (Q-212): the department first, then the archive, then the doctor and the time.
        var unknown = ToY(at);
        unknown.DepartmentId = 876543;
        AssertRefused(await Service.TransferAsync(id, BackToX(at)), ResultStatus.Invalid, "The patient is already in this department", before);
        AssertRefused(await Service.TransferAsync(id, unknown), ResultStatus.Invalid, "Department with ID 876543 not found", before);
        AssertRefused(await Service.TransferAsync(id, ToY(Now, _staff["colleague"])), ResultStatus.Conflict, Archived, before);
        patient.ArchivedAt = null;
        _db.SaveChanges();
        Accepted(await Service.TransferAsync(id, ToY(at))); // rule 4
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_OnAnOlderStay_ChangesOnlyThatStay(bool newerDischarged)
    {
        var older = await DischargedStayAsync();
        var newer = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        if (newerDischarged) Accepted(await As("colleague").Service.DischargeAsync(newer, At(null)));

        var stay = Accepted(await As("colleague").Service.TransferAsync(older, ToY(Start.AddMinutes(30))));

        Assert.Equal((_y, Start.AddHours(1)), (stay.DepartmentId, stay.DischargedAt));
        var other = _db.Admissions.AsNoTracking().Single(a => a.Id == newer);
        Assert.Equal((_x, _staff["responsible"], newerDischarged ? AdmissionStatus.Discharged : AdmissionStatus.Admitted,
                Start.AddHours(1), newerDischarged ? Start.AddHours(2) : (DateTime?)null),
            (other.DepartmentId, other.ResponsibleDoctorId, other.Status, other.AdmittedAt, other.DischargedAt));
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_OfALateTransfer_ReturnsTheDischargedStay_KeepsTheEarlierChangeOfDoctor()
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromMinutes(45));
        Accepted(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));
        _clock.Advance(TimeSpan.FromMinutes(15));
        Accepted(await Service.DischargeAsync(id, At(null)));
        Accepted(await Service.TransferAsync(id, ToY(Start.AddMinutes(30)))); // before the change of doctor
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));

        Assert.Equal((_x, _staff["colleague"], AdmissionStatus.Discharged, Start.AddHours(1), 0),
            (stay.DepartmentId, stay.ResponsibleDoctorId, stay.Status, stay.DischargedAt, stay.Transfers.Count));
        Assert.Equal(new DateTime?[] { null, Now }, Marks(id));
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_AfterALateTransfer_ContinuesInTheNewDepartment()
    {
        var id = await DischargedStayAsync();
        var moved = Start.AddMinutes(30);
        Accepted(await As("colleague").Service.TransferAsync(id, ToY(moved)));

        var open = Accepted(await As("admin").Service.CorrectDischargeAsync(id, Reason()));

        Assert.Equal((_y, _staff["outsideDoctor"], AdmissionStatus.Admitted), (open.DepartmentId, open.ResponsibleDoctorId, open.Status));
        var before = Stored();
        AssertRefused(await As("colleague").Service.DischargeAsync(id, At(null)), ResultStatus.Forbidden, OnlyDepartmentDoctor, before);
        AssertRefused(await As("outsideDoctor").Service.DischargeAsync(id, At(moved)), ResultStatus.Invalid,
            "The discharge must be after the last transfer", before);
        Accepted(await Service.DischargeAsync(id, At(moved.AddTicks(10)))); // one microsecond after it (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.23")]
    public async Task Transfer_AfterAReopening_FollowsTheOpenStaysLimit_UntilTheNextDischarge()
    {
        var id = await DischargedStayAsync();
        _clock.Advance(TimeSpan.FromDays(3));
        Accepted(await As("admin").Service.CorrectDischargeAsync(id, Reason()));
        var before = Stored();

        AssertRefused(await As("colleague").Service.TransferAsync(id, ToY(Start.AddMinutes(30))), ResultStatus.Invalid,
            "The transfer time must be within the last 24 hours", before);
        Accepted(await Service.DischargeAsync(id, At(Start.AddHours(1))));
        Accepted(await Service.TransferAsync(id, ToY(Start.AddMinutes(30)))); // the same request
    }

    // ---------- Change of the responsible doctor ----------

    [Theory]
    [InlineData("responsible")]
    [InlineData("colleague")] // takes the patient over
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.6")]
    public async Task ChangeResponsibleDoctor_ByADoctorOfTheDepartment_IsNoTransfer_KeepsTheFormerOne_Audited(string by)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As(by).Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));

        Assert.Equal((_x, _staff["colleague"], "Test colleague", AdmissionStatus.Admitted, 0),
            (stay.DepartmentId, stay.ResponsibleDoctorId, stay.ResponsibleDoctorName, stay.Status, stay.Transfers.Count));
        var kept = Assert.Single(_db.AdmissionChanges.AsNoTracking());
        Assert.Equal((id, _x, _x, _staff["responsible"], Start.AddHours(1)),
            (kept.AdmissionId, kept.FromDepartmentId, kept.ToDepartmentId, kept.FromDoctorId, kept.ChangedAt));
        Assert.Equal(new[] { "Admission.Created", "Admission.ResponsibleDoctorChanged" }, _audit.Actions.ToArray());
        Assert.Equal(("Admission", id.ToString(CultureInfo.InvariantCulture),
                $$"""{"PatientId":{{_patientId}},"DepartmentId":{{_x}},"FromDoctorId":{{_staff["responsible"]}},"ResponsibleDoctorId":{{_staff["colleague"]}}}"""),
            (_audit.Entries[1].EntityType, _audit.Entries[1].EntityId, _audit.Entries[1].Details));
    }

    [Theory]
    [InlineData("outsideDoctor", DoctorNotOfDepartment)]
    [InlineData("doctorWithoutDepartment", DoctorNotOfDepartment)]
    [InlineData("missing", DoctorNotOfDepartment)]
    [InlineData("responsible", "This doctor is already responsible for the patient")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    public async Task ChangeResponsibleDoctor_ToADoctorOfAnotherDepartmentOrTheSameDoctor_IsInvalid(string doctor, string reason)
    {
        var id = await AdmitAsync();
        var before = Stored();

        AssertRefused(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under(doctor)), ResultStatus.Invalid, reason, before);
        Accepted(await Service.ChangeResponsibleDoctorAsync(id, Under("colleague"))); // rule 4
    }

    [Theory]
    [InlineData("change of doctor", 0L)] // exactly at it
    [InlineData("change of doctor", -10L)]
    [InlineData("record", 0L)]
    [InlineData("record", -10L)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    public async Task Transfer_AtOrBeforeTheLastChangeOfDoctorOrRecord_IsInvalid(string entry, long ticks)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        As("colleague");
        if (entry == "record") AddRecord(id, Start.AddHours(1));
        else Accepted(await Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await Service.TransferAsync(id, ToY(Start.AddHours(1).AddTicks(ticks))), ResultStatus.Invalid,
            "The transfer must be after the last change of the responsible doctor and the last medical record of the stay", before);
        Accepted(await Service.TransferAsync(id, ToY(Start.AddHours(1).AddTicks(10)))); // one microsecond after it (rule 4)
    }

    [Theory]
    [InlineData("deleted draft")]
    [InlineData("record of a visit")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    public async Task Transfer_BeforeADeletedDraftOrAVisitsRecord_IsAccepted(string kind)
    {
        // Positive control (rule 4): Transfer_AtOrBeforeTheLastChangeOfDoctorOrRecord_* refuses a live record of the stay.
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        AddRecord(kind == "deleted draft" ? id : null, Start.AddHours(1), kind == "deleted draft" ? Start.AddHours(2) : null);

        var stay = Accepted(await As("colleague").Service.TransferAsync(id, ToY(Start.AddMinutes(30))));

        Assert.Equal(Start.AddMinutes(30), Assert.Single(stay.Transfers).TransferredAt);
    }

    private void AddRecord(int? stayId, DateTime createdAt, DateTime? deletedAt = null, int? departmentId = null)
    {
        _db.MedicalRecords.Add(new MedicalRecord
        {
            PatientId = _patientId, DoctorId = _staff["responsible"], AdmissionId = stayId, StayDepartmentId = stayId == null ? null : departmentId ?? _x,
            CreatedAt = createdAt, DeletedAt = deletedAt
        });
        _db.SaveChanges();
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task ChangeOfDoctor_LimitsNoDischargeTime()
    {
        // Entered at 14:00; a discharge at 13:30 entered afterwards is still possible (Q-180).
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(2));
        Accepted(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));

        var stay = Accepted(await Service.DischargeAsync(id, At(Start.AddMinutes(90))));

        Assert.Equal(Start.AddMinutes(90), stay.DischargedAt);
    }

    // ---------- Discharge ----------

    [Theory]
    [InlineData("responsible")]
    [InlineData("colleague")]
    [InlineData("outsideDoctor")] // moves into X below, after the admission
    [Trait("Risk", "R-163")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.11")]
    public async Task Discharge_ByADoctorOfTheDepartment_ClosesTheStay_Audited(string by)
    {
        var id = await AdmitAsync();
        MoveDoctor(by, _x);
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As(by).Service.DischargeAsync(id, At(null)));

        Assert.Equal((id, AdmissionStatus.Discharged, Start.AddHours(1)), (stay.Id, stay.Status, stay.DischargedAt));
        Assert.Equal(new[] { "Admission.Created", "Admission.Discharged" }, _audit.Actions.ToArray());
        Assert.Equal(("Admission", id.ToString(CultureInfo.InvariantCulture),
                $$"""{"PatientId":{{_patientId}},"DepartmentId":{{_x}},"DischargedAt":"2026-03-10T13:00:00Z"}"""),
            (_audit.Entries[1].EntityType, _audit.Entries[1].EntityId, _audit.Entries[1].Details));
    }

    [Theory]
    [InlineData("outsideDoctor")]
    [InlineData("doctorWithoutDepartment")]
    [InlineData("responsible")] // moves to Y below: the stay keeps its department, he does not (F-22.11)
    [InlineData("nurse")] // the API refuses a nurse by role; the service does too
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.11")]
    public async Task Discharge_ByAnyoneButADoctorOfTheDepartment_IsForbidden(string by)
    {
        var id = await AdmitAsync();
        MoveDoctor("responsible", _y);
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await As(by).Service.DischargeAsync(id, At(null)), ResultStatus.Forbidden, OnlyDepartmentDoctor, before);
        Accepted(await As("colleague").Service.DischargeAsync(id, At(null))); // a doctor who still works in X (rule 4)
    }

    [Theory]
    [InlineData(1L)] // one microsecond after the admission
    [InlineData(Day)] // two days ago on a three-day stay: Friday's discharge entered on Monday
    [InlineData(3 * Day)] // now
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task Discharge_AtAPastTimeAfterAdmission_IsStoredAsSent(long microsecondsAfterAdmission)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromDays(3));
        var sent = Start.AddMicroseconds(microsecondsAfterAdmission);

        var stay = Accepted(await As("colleague").Service.DischargeAsync(id, At(sent)));

        Assert.Equal<(DateTime?, DateTimeKind?)>((sent, DateTimeKind.Utc), (stay.DischargedAt, stay.DischargedAt?.Kind)); // rule 17
        Assert.Equal(sent, _db.Admissions.AsNoTracking().Single().DischargedAt);
    }

    [Theory]
    [InlineData(0L)] // exactly the admission
    [InlineData(-10L)]
    [InlineData(7L)] // later than the admission, but inside its microsecond
    [InlineData(36_000_000_010L)] // one microsecond after now
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task Discharge_AtOrBeforeAdmissionOrInTheFuture_IsInvalid(long ticksAfterAdmission)
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await As("colleague").Service.DischargeAsync(id, At(Start.AddTicks(ticksAfterAdmission))),
            ResultStatus.Invalid, DischargeTime, before);
        Accepted(await Service.DischargeAsync(id, At(Start.AddTicks(10)))); // one microsecond after the admission (rule 4)
    }

    [Theory]
    [InlineData("discharged")]
    [InlineData("cancelled")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.11")]
    public async Task DischargeOrCancel_AStayThatIsOver_IsConflict_TheFirstEndStays(string state)
    {
        var id = state == "discharged" ? await DischargedStayAsync() : await CancelledStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await As("responsible").Service.DischargeAsync(id, At(null)), ResultStatus.Conflict, NotOpen, before);
        AssertRefused(await Service.CancelAsync(id), ResultStatus.Conflict, NotOpen, before);
    }

    // ---------- Cancel ----------

    [Theory]
    [InlineData("responsible", "nurse")]
    [InlineData("colleague", "nurse")]
    [InlineData("nurse", "nurse")]
    [InlineData("assignedNurse", "assignedNurse")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.4")]
    public async Task Cancel_ByADepartmentDoctorOrTheAdmittingNurse_CancelsTheStay_Audited(string by, string admittedBy)
    {
        var id = await AdmitAsync(admittedBy);

        var stay = Accepted(await As(by).Service.CancelAsync(id));

        Assert.Equal((id, AdmissionStatus.Cancelled, null), (stay.Id, stay.Status, stay.DischargedAt));
        Assert.Equal(new[] { "Admission.Created", "Admission.Cancelled" }, _audit.Actions.ToArray());
        Assert.Equal(("Admission", id.ToString(CultureInfo.InvariantCulture), $$"""{"PatientId":{{_patientId}},"DepartmentId":{{_x}}}"""),
            (_audit.Entries[1].EntityType, _audit.Entries[1].EntityId, _audit.Entries[1].Details));
    }

    [Theory]
    [InlineData("otherNurse", "nurse")]
    [InlineData("outsideNurse", "nurse")]
    [InlineData("outsideDoctor", "nurse")]
    [InlineData("outsideDoctor", "responsible")]
    [InlineData("responsible", "responsible")] // admitted the patient, then moves to Y below
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.4")]
    public async Task Cancel_ByAnyoneElse_IsForbidden(string by, string admittedBy)
    {
        var id = await AdmitAsync(admittedBy);
        MoveDoctor("responsible", _y);
        var before = Stored();

        AssertRefused(await As(by).Service.CancelAsync(id), ResultStatus.Forbidden, OnlyCancel, before);
        Accepted(await As("colleague").Service.CancelAsync(id)); // rule 4
    }

    [Theory]
    [InlineData("nurse")]
    [InlineData("otherNurse")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.4")]
    public async Task Cancel_ByANurse_OfAStayADoctorOpened_IsForbidden(string by)
    {
        // Nobody is stored as the admitting nurse, which must not match a nurse.
        var id = await AdmitAsync("colleague");
        var before = Stored();

        AssertRefused(await As(by).Service.CancelAsync(id), ResultStatus.Forbidden, OnlyCancel, before);
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.4")]
    public async Task Cancel_ByTheAdmittingNurse_UntilHerAssignmentEnds()
    {
        // Q-183: the last microsecond of the assignment, then exactly its end.
        var id = await AdmitAsync("assignedNurse");
        _clock.Advance(TimeSpan.FromHours(1));
        var before = Stored();

        AssertRefused(await Service.CancelAsync(id), ResultStatus.Forbidden, OnlyCancel, before);
        _clock.AdjustTime(new DateTimeOffset(Start.AddHours(1).AddMicroseconds(-1)));
        Assert.Equal(AdmissionStatus.Cancelled, Accepted(await Service.CancelAsync(id)).Status);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("signed record")]
    [InlineData("deleted draft")]
    [Trait("Risk", "R-161")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.4")]
    public async Task Cancel_WithADraftSignedOrDeletedRecord_IsConflict(string kind)
    {
        var id = await AdmitAsync();
        // A visit's record of the same patient, which never blocks (rule 4, below).
        _db.MedicalRecords.Add(new MedicalRecord { PatientId = _patientId, DoctorId = _staff["responsible"], CreatedAt = Start });
        var record = new MedicalRecord
        {
            PatientId = _patientId, DoctorId = _staff["responsible"], AdmissionId = id, StayDepartmentId = _x, CreatedAt = Start,
            Status = kind == "signed record" ? MedicalRecordStatus.Signed : MedicalRecordStatus.Draft,
            DeletedAt = kind == "deleted draft" ? Start : null
        };
        _db.MedicalRecords.Add(record);
        _db.SaveChanges();
        var before = Stored();

        AssertRefused(await As("responsible").Service.CancelAsync(id), ResultStatus.Conflict,
            "The admission has a medical record and cannot be cancelled", before);
        _db.MedicalRecords.Remove(record);
        _db.SaveChanges();
        Assert.Equal(AdmissionStatus.Cancelled, Accepted(await Service.CancelAsync(id)).Status);
    }

    // ---------- Correct a discharge ----------

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_ReopensTheStay_WithoutADischargeTime_Audited()
    {
        var id = await DischargedStayAsync(); // 12:00 to 13:00

        var stay = Accepted(await As("admin").Service.CorrectDischargeAsync(id, Reason()));

        Assert.Equal((id, AdmissionStatus.Admitted, Start, null), (stay.Id, stay.Status, stay.AdmittedAt, stay.DischargedAt));
        Assert.Equal(("Admission.DischargeCorrected", "Admission", id.ToString(CultureInfo.InvariantCulture),
                $$"""{"PatientId":{{_patientId}},"DepartmentId":{{_x}},"PreviousDischargedAt":"2026-03-10T13:00:00Z","Reason":"Discharged the wrong patient"}"""),
            _audit.Entries[^1]);
        // The stay goes on as before: a doctor of the department enters the right discharge.
        Assert.Equal(Start.AddMinutes(30), Accepted(await As("colleague").Service.DischargeAsync(id, At(Start.AddMinutes(30)))).DischargedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_OpenOrCancelledStay_IsConflict(bool cancelled)
    {
        var id = cancelled ? await CancelledStayAsync() : await AdmitAsync();
        var before = Stored();

        AssertRefused(await As("admin").Service.CorrectDischargeAsync(id, Reason()), ResultStatus.Conflict, NotDischarged, before);
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task CorrectDischarge_PatientHasANewerOpenStay_IsConflict_UntilThatOneIsCancelled()
    {
        var first = await DischargedStayAsync();
        var second = await AdmitAsync();
        var before = Stored();

        AssertRefused(await As("admin").Service.CorrectDischargeAsync(first, Reason()), ResultStatus.Conflict, HasOpen, before);
        Accepted(await As("colleague").Service.CancelAsync(second));
        Accepted(await As("admin").Service.CorrectDischargeAsync(first, Reason())); // a cancelled stay blocks nothing (Q-182)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_OfAnEarlierStay_IsConflict_OfTheLatest_IsAccepted()
    {
        var first = await DischargedStayAsync();
        var second = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("colleague").Service.DischargeAsync(second, At(null)));
        var before = Stored();

        AssertRefused(await As("admin").Service.CorrectDischargeAsync(first, Reason()), ResultStatus.Conflict, NotLatest, before);
        Assert.Equal(second, Accepted(await Service.CorrectDischargeAsync(second, Reason())).Id); // the first stay blocks nothing (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.15")]
    public async Task CorrectDischarge_ArchivedPatient_IsConflict()
    {
        var id = await DischargedStayAsync();
        var patient = _db.Patients.Single();
        patient.ArchivedAt = Start;
        _db.SaveChanges();
        var before = Stored();

        AssertRefused(await As("admin").Service.CorrectDischargeAsync(id, Reason()), ResultStatus.Conflict, Archived, before);
        patient.ArchivedAt = null;
        _db.SaveChanges();
        Accepted(await Service.CorrectDischargeAsync(id, Reason())); // rule 4
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_DepartmentDeletedSince_IsConflict()
    {
        var id = await DischargedStayAsync();
        _db.Departments.Remove(_db.Departments.Single(d => d.Id == _x));
        _db.SaveChanges();
        var before = Stored();

        // Positive control (rule 4): CorrectDischarge_ReopensTheStay_* reopens the same stay while X exists.
        AssertRefused(await As("admin").Service.CorrectDischargeAsync(id, Reason()), ResultStatus.Conflict, DepartmentGone, before);
    }

    // ---------- Correction of a transfer (X is right, Y wrong) ----------

    /// <summary>A stay of X under the responsible doctor, transferred to Y at 13:00; the clock then shows 13:00.</summary>
    private async Task<int> TransferredStayAsync()
    {
        var id = await AdmitAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("colleague").Service.TransferAsync(id, ToY()));
        return id;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private DateTime?[] Marks(int stayId) => _db.AdmissionChanges.AsNoTracking().Where(c => c.AdmissionId == stayId).OrderBy(c => c.Id)
        .Select(c => c.CorrectedAt).ToArray();

    /// <summary>A third department Z with its doctor "thirdDoctor", and the transfer to it.</summary>
    private AdmissionTransferDto ToZ(DateTime? at = null)
    {
        var department = AddDepartment("Z");
        var doctor = _db.AddDoctor("thirdDoctor");
        doctor.DepartmentId = department;
        doctor.UserId = _db.AddUser("sub-thirdDoctor", "thirdDoctor").Id;
        _db.SaveChanges();
        _staff["thirdDoctor"] = doctor.Id;
        return new AdmissionTransferDto { DepartmentId = department, ResponsibleDoctorId = doctor.Id, TransferredAt = at };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the former doctor works elsewhere now; the doctors of X hand over (Q-187)
    [Trait("Risk", "R-163")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_ReturnsTheStayToItsFormerDepartmentAndDoctor_HidesTheMove_Audited(bool formerDoctorMoved)
    {
        var id = await TransferredStayAsync();
        if (formerDoctorMoved) MoveDoctor("responsible", _y);
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));

        Assert.Equal((id, _x, _staff["responsible"], "Test responsible", AdmissionType.Emergency, AdmissionStatus.Admitted, Start, null),
            (stay.Id, stay.DepartmentId, stay.ResponsibleDoctorId, stay.ResponsibleDoctorName, stay.Type, stay.Status, stay.AdmittedAt, stay.DischargedAt));
        Assert.Empty(stay.Transfers); // control (rule 4): Transfer_ByADoctorOfTheCurrentDepartment_* shows the move
        var kept = Assert.Single(_db.AdmissionChanges.AsNoTracking());
        Assert.Equal((id, _x, _y, _staff["responsible"], Start.AddHours(1), Start.AddHours(2)),
            (kept.AdmissionId, kept.FromDepartmentId, kept.ToDepartmentId, kept.FromDoctorId, kept.ChangedAt, kept.CorrectedAt));
        Assert.Equal(new[] { "Admission.Created", "Admission.Transferred", "Admission.TransferCorrected" }, _audit.Actions.ToArray());
        Assert.Equal(("Admission", id.ToString(CultureInfo.InvariantCulture),
                $$"""{"PatientId":{{_patientId}},"FromDepartmentId":{{_y}},"DepartmentId":{{_x}},"FromDoctorId":{{_staff["outsideDoctor"]}},"ResponsibleDoctorId":{{_staff["responsible"]}},"TransferredAt":"2026-03-10T13:00:00Z","Reason":"Moved to the wrong department"}"""),
            (_audit.Entries[2].EntityType, _audit.Entries[2].EntityId, _audit.Entries[2].Details));
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_UndoesTheTransferAndEverythingAfterIt_NothingBefore_NoOtherStay()
    {
        var id = await AdmitAsync();
        var other = Accepted(await Service.AdmitAsync(Request(patientId: _db.AddPatient(_db.AddService().Id).Id))).Id;
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await Service.TransferAsync(id, ToY()));
        MoveDoctor("doctorWithoutDepartment", _y);
        // At the same time as the transfer: only the order of entry tells which came first.
        Accepted(await As("outsideDoctor").Service.ChangeResponsibleDoctorAsync(id, Under("doctorWithoutDepartment")));
        Accepted(await As("colleague").Service.TransferAsync(other, ToY()));
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));

        Assert.Equal((_x, _staff["colleague"]), (stay.DepartmentId, stay.ResponsibleDoctorId));
        Assert.Equal(new DateTime?[] { null, Now, Now }, Marks(id));
        Assert.Equal(new DateTime?[] { null }, Marks(other));
        Assert.Contains($"\"FromDoctorId\":{_staff["doctorWithoutDepartment"]},", _audit.Entries[^1].Details, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Risk", "R-165")]
    [Trait("Risk", "R-158")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_SentTwice_UndoesOnlyTheLastTransfer_TheEarlierOneOnlyWhenNamed()
    {
        var id = await TransferredStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var toZ = ToZ();
        var z = toZ.DepartmentId!.Value;
        Accepted(await As("outsideDoctor").Service.TransferAsync(id, toZ));
        As("admin");

        await AssertCorrectionRefusedAsync(id, Wrong(_y), NotInDepartment);
        var first = Accepted(await Service.CorrectTransferAsync(id, Wrong(z)));
        await AssertCorrectionRefusedAsync(id, Wrong(z), NotInDepartment);
        Assert.Equal((_y, 1), (first.DepartmentId, first.Transfers.Count));
        Assert.Equal(new DateTime?[] { null, Now }, Marks(id));

        _clock.Advance(TimeSpan.FromHours(1));
        var second = Accepted(await Service.CorrectTransferAsync(id, Wrong(_y)));
        Assert.Equal((_x, _staff["responsible"], 0), (second.DepartmentId, second.ResponsibleDoctorId, second.Transfers.Count));
        Assert.Equal(new DateTime?[] { Now, Now.AddHours(-1) }, Marks(id)); // the first correction keeps its time
        await AssertCorrectionRefusedAsync(id, Wrong(_y), NotInDepartment);
        await AssertCorrectionRefusedAsync(id, Wrong(_x), NoTransfer);
    }

    [Theory]
    [InlineData("nothing else")]
    [InlineData("patient archived")] // the correction only ends an access
    [InlineData("newer open stay")]
    [InlineData("former department deleted")]
    [InlineData("wrong department deleted")]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_ADischargedStay_IsCorrected_AndStaysDischarged(string since)
    {
        var id = await TransferredStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("outsideDoctor").Service.DischargeAsync(id, At(null)));
        if (since == "newer open stay") Accepted(await As("nurse").Service.AdmitAsync(Request()));
        if (since == "patient archived") _db.Patients.Single().ArchivedAt = Now;
        if (since == "former department deleted") _db.Departments.Remove(_db.Departments.Single(d => d.Id == _x));
        if (since == "wrong department deleted") _db.Departments.Remove(_db.Departments.Single(d => d.Id == _y));
        _db.SaveChanges();
        var newer = await _db.Admissions.AsNoTracking().Where(a => a.Id != id).Select(a => a.Status).ToListAsync();
        _clock.Advance(TimeSpan.FromHours(1));

        var stay = Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));

        Assert.Equal((_x, _staff["responsible"], AdmissionStatus.Discharged, Start.AddHours(2)),
            (stay.DepartmentId, stay.ResponsibleDoctorId, stay.Status, stay.DischargedAt));
        Assert.Equal(new DateTime?[] { Now }, Marks(id));
        Assert.Equal(newer, await _db.Admissions.AsNoTracking().Where(a => a.Id != id).Select(a => a.Status).ToListAsync());
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_ACancelledStay_IsConflict()
    {
        // Positive control (rule 4): CorrectTransfer_ReturnsTheStay_* corrects the same stay while it is open.
        var id = await TransferredStayAsync();
        Accepted(await As("outsideDoctor").Service.CancelAsync(id));

        await AssertCorrectionRefusedAsync(id, Wrong(_y), "The transfer of a cancelled admission cannot be corrected");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_AStayThatNeverMoved_IsConflict(bool doctorChanged)
    {
        var id = await AdmitAsync();
        if (doctorChanged) Accepted(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));

        await AssertCorrectionRefusedAsync(id, Wrong(_x), NoTransfer);
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("colleague").Service.TransferAsync(id, ToY()));
        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y))); // once it moved (rule 4)
    }

    [Theory]
    [InlineData("former department")]
    [InlineData("unknown department")]
    [Trait("Risk", "R-165")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_ADepartmentWhereThePatientIsNot_IsConflict(string named)
    {
        var id = await TransferredStayAsync();

        await AssertCorrectionRefusedAsync(id, Wrong(named == "former department" ? _x : 876543), NotInDepartment);
        Accepted(await Service.CorrectTransferAsync(id, Wrong(_y))); // rule 4
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_TheFormerDepartmentIsGone_IsConflict_UntilTheDischarge()
    {
        var id = await TransferredStayAsync();
        _db.Departments.Remove(_db.Departments.Single(d => d.Id == _x));
        _db.SaveChanges();

        await AssertCorrectionRefusedAsync(id, Wrong(_y), DepartmentGone);
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("outsideDoctor").Service.DischargeAsync(id, At(null)));
        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y))); // no patient lies there any more (rule 4)
    }

    [Theory]
    [InlineData("transfer", 60)] // at the time of the wrong transfer
    [InlineData("transfer", 90)] // before the change of doctor in the wrong department
    [InlineData("discharge", 60)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.16")]
    public async Task AfterACorrection_TheUndoneMovesLimitNoTime(string act, int minutes)
    {
        var id = await TransferredStayAsync();
        MoveDoctor("doctorWithoutDepartment", _y);
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("outsideDoctor").Service.ChangeResponsibleDoctorAsync(id, Under("doctorWithoutDepartment")));
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));
        var at = Start.AddMinutes(minutes);

        var stay = Accepted(act == "transfer"
            ? await As("colleague").Service.TransferAsync(id, ToY(at))
            : await As("colleague").Service.DischargeAsync(id, At(at)));

        Assert.Equal(act == "transfer" ? new[] { (_x, _y, at) } : [],
            stay.Transfers.Select(t => (t.FromDepartmentId, t.ToDepartmentId, t.TransferredAt)).ToArray());
        Assert.Equal(act == "transfer" ? null : at, stay.DischargedAt);
    }

    [Theory]
    [InlineData("earlier transfer", TransferTooEarly)]
    [InlineData("record of the wrong department",
        "The transfer must be after the last change of the responsible doctor and the last medical record of the stay")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.16")]
    public async Task AfterACorrection_TheEarlierTransferAndTheRecordsStillLimit(string limit, string reason)
    {
        var id = await TransferredStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var toZ = ToZ();
        var z = toZ.DepartmentId!.Value;
        Accepted(await As("outsideDoctor").Service.TransferAsync(id, toZ));
        _clock.Advance(TimeSpan.FromHours(1));
        if (limit != "earlier transfer") AddRecord(id, Start.AddMinutes(150), departmentId: z);
        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(z)));
        var last = limit == "earlier transfer" ? Start.AddHours(1) : Start.AddMinutes(150);
        var before = Stored();

        AssertRefused(await As("outsideDoctor").Service.TransferAsync(id, BackToX(last)), ResultStatus.Invalid, reason, before);
        Accepted(await Service.TransferAsync(id, BackToX(last.AddTicks(10)))); // one microsecond after it (rule 4)
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.16")]
    public async Task AfterACorrection_OnlyTheFormerDepartmentActs()
    {
        var id = await TransferredStayAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));
        _clock.Advance(TimeSpan.FromMinutes(1));
        var before = Stored();

        AssertRefused(await As("outsideDoctor").Service.TransferAsync(id, BackToX()), ResultStatus.Forbidden, OnlyTransfer, before);
        AssertRefused(await Service.ChangeResponsibleDoctorAsync(id, Under("outsideDoctor")), ResultStatus.Forbidden, OnlyChangeDoctor, before);
        AssertRefused(await Service.DischargeAsync(id, At(null)), ResultStatus.Forbidden, OnlyDepartmentDoctor, before);
        AssertRefused(await Service.CancelAsync(id), ResultStatus.Forbidden, OnlyCancel, before);
        Accepted(await As("colleague").Service.ChangeResponsibleDoctorAsync(id, Under("colleague")));
        Assert.Equal(AdmissionStatus.Cancelled, Accepted(await As("nurse").Service.CancelAsync(id)).Status); // she admitted (Q-183)
    }

    [Fact]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_ChangesNoRecord()
    {
        var id = await TransferredStayAsync();
        AddRecord(id, Start.AddHours(1), departmentId: _y);
        AddRecord(id, Start.AddMinutes(90), Start.AddMinutes(95), _y);
        var before = Records();
        Assert.Equal(2, before.Length);
        _clock.Advance(TimeSpan.FromHours(1));

        Accepted(await As("admin").Service.CorrectTransferAsync(id, Wrong(_y)));

        Assert.Equal(before, Records());
    }

    // ---------- Unknown ids, reading ----------

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task EachAction_UnknownStay_IsNotFound()
    {
        const string missing = "Admission with ID 765432 not found";
        await AdmitAsync();
        var before = Stored();

        AssertRefused(await As("colleague").Service.DischargeAsync(765432, At(null)), ResultStatus.NotFound, missing, before);
        AssertRefused(await Service.TransferAsync(765432, ToY()), ResultStatus.NotFound, missing, before);
        AssertRefused(await Service.ChangeResponsibleDoctorAsync(765432, Under("colleague")), ResultStatus.NotFound, missing, before);
        AssertRefused(await Service.CancelAsync(765432), ResultStatus.NotFound, missing, before);
        AssertRefused(await As("admin").Service.CorrectDischargeAsync(765432, Reason()), ResultStatus.NotFound, missing, before);
        AssertRefused(await Service.CorrectTransferAsync(765432, Wrong(_x)), ResultStatus.NotFound, missing, before);
    }

    [Fact]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    public async Task List_LatestFirst_OnlyThePatientAsked_CancelledOnlyWhenIncluded()
    {
        var cancelled = await CancelledStayAsync();
        var discharged = await DischargedStayAsync(); // the same admission time as the cancelled one: the later id first
        var open = await AdmitAsync();
        var otherPatient = _db.AddPatient(_db.Services.First().Id, "Other Patient").Id;
        var other = Accepted(await Service.AdmitAsync(Request(Start.AddMinutes(30), otherPatient))).Id;

        async Task<int[]> Ids(int? patientId, bool includeCancelled) =>
            (await Service.GetAllAsync(patientId, includeCancelled)).Select(a => a.Id).ToArray();

        Assert.Equal(new[] { open, other, discharged, cancelled }, await Ids(null, true));
        Assert.Equal(new[] { open, discharged, cancelled }, await Ids(_patientId, true));
        Assert.Equal(new[] { open, discharged }, await Ids(_patientId, false));
        Assert.Equal((cancelled, null), ((await Service.GetByIdAsync(cancelled, true))?.Id, (await Service.GetByIdAsync(cancelled, false))?.Id));
    }

    // ---------- Admitted by me (Q-205) ----------

    [Theory]
    [InlineData("nurse", "nurse", true)]
    [InlineData("colleague", "colleague", true)]
    [InlineData("otherNurse", "nurse", false)]
    [InlineData("colleague", "responsible", false)]
    [InlineData("responsible", "nurse", false)] // nobody is stored as the admitting doctor, which must not match one
    [InlineData("otherNurse", "colleague", false)] // the same number as a doctor's and as a nurse's profile
    [InlineData("unlinkedNurse", "colleague", false)]
    [InlineData("unlinkedDoctor", "nurse", false)]
    [InlineData("admin", "nurse", false)]
    [InlineData("admin", "colleague", false)]
    [Trait("Risk", "R-162")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.19")]
    public async Task AdmittedByMe_IsTrueOnlyForTheLinkedStaffWhoAdmitted(string reader, string admittedBy, bool expected)
    {
        Assert.Equal(_staff["otherNurse"], _staff["colleague"]); // the setup of the equal numbers
        var id = await AdmitAsync(admittedBy);

        Assert.Equal(expected, (await As(reader).Service.GetByIdAsync(id, includeCancelled: true))!.AdmittedByMe);
        Assert.Equal(expected, Assert.Single(await Service.GetAllAsync(null, includeCancelled: true)).AdmittedByMe);
    }

    [Theory]
    [InlineData("nurse")]
    [InlineData("colleague")]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.21")]
    public async Task AdmittedByMe_IsFalseForAPatientRoleOrATokenWithoutASubject(string admittedBy)
    {
        var id = await AdmitAsync(admittedBy);
        Assert.True((await Service.GetByIdAsync(id, includeCancelled: true))!.AdmittedByMe, "the one who admitted reads yes"); // rule 4

        _caller.As(Roles.Patient);
        Assert.False((await Service.GetByIdAsync(id, includeCancelled: true))!.AdmittedByMe, "an old staff link gives a patient no yes");
        _caller.As(admittedBy == "nurse" ? Roles.Doctor : Roles.Nurse).Subject = null; // the profile of that role is missing on the stay
        Assert.False((await Service.GetByIdAsync(id, includeCancelled: true))!.AdmittedByMe, "nobody must not match nobody");
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.19")]
    public async Task AdmittedByMe_InEachActionsAnswer_IsAboutTheCaller()
    {
        var admitted = Accepted(await As("colleague").Service.AdmitAsync(Request()));
        var handedOver = Accepted(await As("responsible").Service.ChangeResponsibleDoctorAsync(admitted.Id, Under("colleague")));
        _clock.Advance(TimeSpan.FromHours(1));
        var discharged = Accepted(await As("colleague").Service.DischargeAsync(admitted.Id, At(null)));
        var reopened = Accepted(await As("admin").Service.CorrectDischargeAsync(admitted.Id, Reason()));
        var cancelled = Accepted(await As("colleague").Service.CancelAsync(admitted.Id));

        Assert.Equal(new[] { true, false, true, false, true },
            new[] { admitted, handedOver, discharged, reopened, cancelled }.Select(stay => stay.AdmittedByMe));
    }

    private void MoveDoctor(string key, int departmentId)
    {
        _db.Doctors.Single(d => d.Id == _staff[key]).DepartmentId = departmentId;
        _db.SaveChanges();
    }
}
