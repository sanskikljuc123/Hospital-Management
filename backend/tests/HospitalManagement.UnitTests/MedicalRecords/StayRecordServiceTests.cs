using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Services.Common;
using Services.MedicalRecordService;

namespace HospitalManagement.UnitTests.MedicalRecords;

/// <summary>
/// A medical record written on a stay (BUSINESS_FLOWS F-22.7 … F-22.10; RISK_REGISTER Q-179, Q-180; R-159, R-161). The
/// patient lies in department X. There work the doctors responsible (of the stay) and colleague and the nurses nurse and
/// colleagueNurse; outsideDoctor and outsideNurse work in Y. A transfer is a later part of the phase, so a test moves the stay in the
/// database. Expected texts are literals from the decisions, never the service's constants (assertion rule 2).
/// </summary>
public sealed class StayRecordServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private const string OneSource = "A medical record needs exactly one source: an appointment or an admission";
    private const string DoctorDepartment = "Only a doctor of the patient's current department can write a record on the admission";
    private const string NurseDepartment = "A nurse can write only records of stays in her department";
    private const string NurseFields = "A nurse can change only vital signs and notes";
    private const string Cancelled = "A medical record cannot be written on a cancelled admission";
    private const string HasDraft = "The doctor already has a draft medical record for this admission";
    private const string OnlyRecordDoctor = "Only the doctor named on the record can sign it";
    private const string DeleteRule = "Only the nurse who started the draft or the record's doctor can delete it";

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new();
    private readonly MedicalRecordService _service;
    private readonly CorrectionService _corrections;
    private readonly int _x, _y, _patientId, _otherPatientId;
    private readonly Dictionary<string, int> _staff = new();
    private readonly Admission _stay;

    public StayRecordServiceTests()
    {
        var service = _db.AddService();
        _patientId = _db.AddPatient(service.Id).Id;
        _otherPatientId = _db.AddPatient(service.Id, "Other Patient").Id;
        _x = AddDepartment("Department X");
        _y = AddDepartment("Department Y");
        foreach (var (name, department) in new (string, int?)[]
                 {
                     ("responsible", _x), ("colleague", _x), ("outsideDoctor", _y), ("doctorWithoutDepartment", null)
                 })
        {
            var doctor = _db.AddDoctor(name);
            doctor.DepartmentId = department;
            _staff[name] = doctor.Id;
        }
        foreach (var (name, department) in new[] { ("nurse", _x), ("colleagueNurse", _x), ("outsideNurse", _y) })
        {
            var nurse = new Nurse { FirstName = "Test", LastName = name, DepartmentId = department };
            _db.Nurses.Add(nurse);
            _db.SaveChanges();
            _staff[name] = nurse.Id;
        }
        _stay = AddStay(_patientId);
        var clock = new FakeTimeProvider(Now);
        _service = new MedicalRecordService(_db, _audit, _caller, clock);
        _corrections = new CorrectionService(_db, _audit, _caller, clock);
    }

    public void Dispose() => _db.Dispose();

    private int AddDepartment(string name)
    {
        var department = new Department { Name = name };
        _db.Departments.Add(department);
        _db.SaveChanges();
        return department.Id;
    }

    private Admission AddStay(int patientId)
    {
        var stay = new Admission
        {
            PatientId = patientId, DepartmentId = _x, ResponsibleDoctorId = _staff["responsible"], AdmittedByDoctorId = _staff["responsible"],
            AdmittedAt = Now.UtcDateTime.AddHours(-2), CreatedAt = Now.UtcDateTime.AddHours(-2)
        };
        _db.Admissions.Add(stay);
        _db.SaveChanges();
        return stay;
    }

    private int AddVisit(string doctor)
    {
        var visit = new Appointment
        {
            PatientId = _patientId, DoctorId = _staff[doctor], DepartmentId = _x, ScheduledAt = Now.UtcDateTime.AddHours(-1),
            Status = AppointmentStatus.Confirmed
        };
        _db.Appointments.Add(visit);
        _db.SaveChanges();
        return visit.Id;
    }

    private void End(AdmissionStatus status)
    {
        _stay.Status = status;
        _stay.DischargedAt = status == AdmissionStatus.Discharged ? Now.UtcDateTime.AddHours(-1) : null;
        _db.SaveChanges();
    }

    /// <summary>As a transfer will: the stay is now in Y under a doctor of Y.</summary>
    private void MoveStayToY()
    {
        _stay.DepartmentId = _y;
        _stay.ResponsibleDoctorId = _staff["outsideDoctor"];
        _db.SaveChanges();
    }

    /// <summary>Who writes: a nurse with the departments she works in, or a doctor.</summary>
    private RecordEditor Editor(string who)
    {
        var isNurse = who.EndsWith("urse", StringComparison.Ordinal);
        _caller.As(isNurse ? Roles.Nurse : Roles.Doctor);
        return isNurse ? RecordEditor.Nurse(_staff[who], new[] { who == "outsideNurse" ? _y : _x }) : RecordEditor.Doctor(_staff[who]);
    }

    private MedicalRecordCreateDto OnStay(int? admissionId = null, int? patientId = null, string? notes = "Synthetic note",
        string? diagnosis = null) => new()
        {
            PatientId = patientId ?? _patientId, AdmissionId = admissionId ?? _stay.Id, Notes = notes, Diagnosis = diagnosis, PulseBpm = 72
        };

    private Task<ServiceResult<MedicalRecordDto>> CreateAsync(string who, MedicalRecordCreateDto? dto = null) =>
        _service.CreateAsync(dto ?? OnStay(), Editor(who));

    private static T Accepted<T>(ServiceResult<T> result)
    {
        Assert.True(result.Success, $"must be accepted, got {result.Status}: {result.Error}");
        return result.Value!;
    }

    private async Task<int> DraftAsync(string who, string? diagnosis = null) =>
        Accepted(await CreateAsync(who, OnStay(diagnosis: diagnosis))).Id;

    /// <summary>Every record, its state and revisions, every addendum and audit action: what a refusal must leave unchanged (rule 5).</summary>
    private string Stored() =>
        string.Join(";", _db.MedicalRecords.AsNoTracking().OrderBy(m => m.Id).AsEnumerable().Select(m =>
            $"{m.Id} doctor {m.DoctorId} {m.Status} pulse {m.PulseBpm} deleted {m.DeletedAt != null} "
            + $"revisions {_db.MedicalRecordRevisions.Count(r => r.MedicalRecordId == m.Id)}"))
        + $"|{_db.MedicalRecordAddenda.Count()}|" + string.Join(",", _audit.Actions);

    private void AssertRefused<T>(ServiceResult<T> result, ResultStatus status, string error, string before)
    {
        Assert.Equal((status, error), (result.Status, result.Error));
        Assert.Equal(before, Stored());
    }

    // ---------- Starting a record ----------

    [Theory]
    [InlineData("colleague", AdmissionStatus.Admitted)]
    [InlineData("colleague", AdmissionStatus.Discharged)]
    [InlineData("responsible", AdmissionStatus.Admitted)]
    [Trait("Risk", "R-159")]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.7")]
    public async Task Create_OnAStay_ByADepartmentDoctor_IsTheirOwn_AlsoAfterTheDischarge(string who, AdmissionStatus state)
    {
        End(state);

        var created = Accepted(await CreateAsync(who, OnStay(diagnosis: "Synthetic diagnosis")));

        Assert.Equal((_staff[who], (int?)_stay.Id, (int?)null, MedicalRecordStatus.Draft),
            (created.DoctorId, created.AdmissionId, created.AppointmentId, created.Status));
        var stored = Assert.Single(_db.MedicalRecords.AsNoTracking());
        Assert.Equal((_staff[who], (int?)_stay.Id, (int?)null, (int?)_x, "Synthetic diagnosis", (int?)72),
            (stored.DoctorId, stored.AdmissionId, stored.AppointmentId, stored.StayDepartmentId, stored.Diagnosis, stored.PulseBpm));
        Assert.Equal(new[] { "MedicalRecord.Created" }, _audit.Actions.ToArray());
    }

    [Fact]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.7")]
    public async Task Create_ByNurse_GoesToTheResponsibleDoctorOfThatMoment()
    {
        _stay.ResponsibleDoctorId = _staff["colleague"]; // replaced before the nurse starts...
        _db.SaveChanges();

        var id = await DraftAsync("nurse");
        _stay.ResponsibleDoctorId = _staff["responsible"]; // ...and again afterwards, which changes nothing
        _db.SaveChanges();

        var record = (await _service.GetByIdAsync(id))!;
        Assert.Equal((_staff["colleague"], (int?)_stay.Id, (int?)72), (record.DoctorId, record.AdmissionId, record.PulseBpm));
        var revision = Assert.Single(_db.MedicalRecordRevisions.AsNoTracking());
        Assert.Equal(((int?)null, (int?)_staff["nurse"]), (revision.EditedByDoctorId, revision.EditedByNurseId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.7")]
    public async Task Create_BothSourcesOrNone_IsInvalid(bool both)
    {
        var visit = AddVisit("colleague");
        var dto = OnStay();
        (dto.AppointmentId, dto.AdmissionId) = both ? (visit, _stay.Id) : ((int?)null, (int?)null);
        var before = Stored();

        AssertRefused(await CreateAsync("colleague", dto), ResultStatus.Invalid, OneSource, before);
        await DraftAsync("colleague"); // the same request with one source (rule 4)
    }

    [Theory]
    [InlineData("colleague", "another patient's")]
    [InlineData("nurse", "another patient's")]
    [InlineData("colleague", "unknown")]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.7")]
    public async Task Create_AnotherPatientsOrAnUnknownStay_IsInvalid(string who, string kind)
    {
        var stay = kind == "unknown" ? 9999 : AddStay(_otherPatientId).Id;
        var before = Stored();

        AssertRefused(await CreateAsync(who, OnStay(stay)), ResultStatus.Invalid,
            $"Admission with ID {stay} not found for this patient", before);
        await DraftAsync(who); // the patient's own stay (rule 4)
    }

    [Theory]
    [InlineData("colleague")]
    [InlineData("nurse")]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.7")]
    public async Task Create_OnACancelledStay_IsConflict(string who)
    {
        End(AdmissionStatus.Cancelled);
        var before = Stored();

        AssertRefused(await CreateAsync(who), ResultStatus.Conflict, Cancelled, before);
        End(AdmissionStatus.Admitted);
        await DraftAsync(who); // the same request on the open stay (rule 4)
    }

    [Theory]
    [InlineData("outsideDoctor", DoctorDepartment)]
    [InlineData("doctorWithoutDepartment", DoctorDepartment)]
    [InlineData("responsible", DoctorDepartment)] // responsible for the stay, but moved to Y below
    [InlineData("outsideNurse", NurseDepartment)]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.7")]
    [Trait("Scenario", "F-22.10")]
    public async Task Create_ByStaffOfAnotherDepartment_IsForbidden(string who, string reason)
    {
        _db.Doctors.Single(d => d.Id == _staff["responsible"]).DepartmentId = _y;
        _db.SaveChanges();
        var before = Stored();

        AssertRefused(await CreateAsync(who), ResultStatus.Forbidden, reason, before);
        await DraftAsync("colleague"); // a doctor of the stay's department (rule 4)
    }

    [Theory]
    [InlineData("Nurse's diagnosis", null)]
    [InlineData(null, "Nurse's treatment")]
    [Trait("Risk", "R-140")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.10")]
    public async Task Create_ByNurse_WithADiagnosisOrTreatment_IsForbidden(string? diagnosis, string? treatment)
    {
        var dto = OnStay(diagnosis: diagnosis);
        dto.Treatment = treatment;
        var before = Stored();

        AssertRefused(await CreateAsync("nurse", dto), ResultStatus.Forbidden, NurseFields, before);
        await DraftAsync("nurse"); // the same without them (rule 4)
    }

    [Theory]
    [InlineData("colleague", "colleague")]
    [InlineData("nurse", "responsible")]
    [InlineData("responsible", "nurse")]
    [InlineData("nurse", "colleagueNurse")]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.8")]
    public async Task Create_SecondOpenDraftOfTheSameDoctor_IsConflict(string first, string second)
    {
        await DraftAsync(first);
        var before = Stored();

        AssertRefused(await CreateAsync(second), ResultStatus.Conflict, HasDraft, before);
    }

    [Theory]
    [InlineData("another doctor's draft")]
    [InlineData("deleted draft")]
    [InlineData("signed record")]
    [InlineData("draft of another stay")]
    [InlineData("draft of a visit")]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.8")]
    public async Task Create_BesideAnythingElse_IsAccepted(string earlier)
    {
        var id = await DraftAsync(earlier == "another doctor's draft" ? "responsible" : "colleague", "Synthetic diagnosis");
        var record = _db.MedicalRecords.Single(m => m.Id == id);
        var arranged = earlier switch
        {
            "deleted draft" => (await _service.DeleteDraftAsync(id, _staff["colleague"])).Status,
            "signed record" => (await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _staff["colleague"])).Status,
            _ => ResultStatus.Ok
        };
        Assert.Equal(ResultStatus.Ok, arranged); // rule 18: the earlier record is in the state the row names
        if (earlier == "draft of another stay") record.AdmissionId = AddStay(_patientId).Id;
        if (earlier == "draft of a visit") (record.AppointmentId, record.AdmissionId, record.StayDepartmentId) = (AddVisit("colleague"), null, null);
        _db.SaveChanges();

        var second = await DraftAsync("colleague");

        Assert.Equal(new[] { id, second }, _db.MedicalRecords.AsNoTracking().OrderBy(m => m.Id).Select(m => m.Id).ToArray());
    }

    // ---------- Signing (every test: the responsible doctor is not the record's) ----------

    [Theory]
    [InlineData("after the discharge")]
    [InlineData("after the patient moved")]
    [InlineData("after the doctor moved")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.9")]
    public async Task Sign_ByTheDoctorNamedOnTheRecord_IsAccepted(string when)
    {
        var id = await DraftAsync("colleague", "Synthetic diagnosis");
        if (when == "after the discharge") End(AdmissionStatus.Discharged);
        if (when == "after the patient moved") MoveStayToY();
        if (when == "after the doctor moved") _db.Doctors.Single(d => d.Id == _staff["colleague"]).DepartmentId = _y;
        _db.SaveChanges();

        var signed = Accepted(await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _staff["colleague"]));

        Assert.Equal((MedicalRecordStatus.Signed, (int?)_staff["colleague"]), (signed.Status, signed.SignedByDoctorId));
        Assert.Equal(new[] { "MedicalRecord.Created", "MedicalRecord.Signed" }, _audit.Actions.ToArray());
    }

    [Theory]
    [InlineData("outsideDoctor")] // the new responsible doctor
    [InlineData("responsible")] // the one before
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.9")]
    public async Task Sign_ByTheNewResponsibleDoctorOrAnother_IsForbidden(string who)
    {
        var id = await DraftAsync("colleague", "Synthetic diagnosis");
        MoveStayToY();
        var before = Stored();

        AssertRefused(await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _staff[who]),
            ResultStatus.Forbidden, OnlyRecordDoctor, before);
        Accepted(await _service.SignAsync(id, new MedicalRecordSignDto { Revision = 1 }, _staff["colleague"])); // rule 4
    }

    // ---------- The nurse's department on an existing record ----------

    private static MedicalRecordUpdateDto Save(string? diagnosis = null) =>
        new() { Revision = 1, Diagnosis = diagnosis, Notes = "Synthetic note", PulseBpm = 80 };

    private static MedicalRecordAddendumCreateDto Addendum() => new() { Field = "Notes", Text = "Synthetic addendum" };

    [Fact]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.10")]
    public async Task NurseRule_UsesTheDepartmentOnTheRecord_TheNurseOfTheNewDepartmentIsRefused()
    {
        var draft = await DraftAsync("nurse");
        var signed = await DraftAsync("colleague", "Synthetic diagnosis");
        Accepted(await _service.SignAsync(signed, new MedicalRecordSignDto { Revision = 1 }, _staff["colleague"]));
        MoveStayToY();
        var before = Stored();

        AssertRefused(await _service.UpdateAsync(draft, Save(), Editor("outsideNurse")), ResultStatus.Forbidden, NurseDepartment, before);
        // Only the nurse who started it may delete it, so here she is asked, working in Y now (rule 21).
        AssertRefused(await _service.DeleteDraftAsync(draft, RecordEditor.Nurse(_staff["nurse"], new[] { _y })), ResultStatus.Forbidden, DeleteRule, before);
        AssertRefused(await _corrections.AddAddendumAsync(signed, Addendum(), Editor("outsideNurse")), ResultStatus.Forbidden, NurseDepartment, before);
        // A new record goes by the patient's department now, so there the two nurses change places.
        AssertRefused(await CreateAsync("nurse"), ResultStatus.Forbidden, NurseDepartment, before);
        Assert.Equal(_staff["outsideDoctor"], Accepted(await CreateAsync("outsideNurse")).DoctorId);
    }

    [Fact]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.10")]
    public async Task NurseRule_UsesTheDepartmentOnTheRecord_TheNurseWhoStartedItGoesOn()
    {
        var draft = await DraftAsync("nurse");
        var signed = await DraftAsync("colleague", "Synthetic diagnosis");
        Accepted(await _service.SignAsync(signed, new MedicalRecordSignDto { Revision = 1 }, _staff["colleague"]));
        MoveStayToY();

        var saved = Accepted(await _service.UpdateAsync(draft, Save(), Editor("nurse")));
        Assert.Equal((2, (int?)80), (saved.Revision, saved.PulseBpm));
        Assert.Equal((int?)_staff["nurse"], Accepted(await _corrections.AddAddendumAsync(signed, Addendum(), Editor("nurse"))).AuthorNurseId);
        Accepted(await _service.DeleteDraftAsync(draft, Editor("nurse")));
        Assert.NotNull(_db.MedicalRecords.AsNoTracking().Single(m => m.Id == draft).DeletedAt);
    }

    [Theory]
    [InlineData("nurse", null)]
    [InlineData("colleague", "Doctor's diagnosis")]
    [Trait("Risk", "R-159")]
    [Trait("Scenario", "F-22.9")]
    public async Task Save_AfterTheDischarge_GoesOn(string who, string? diagnosis)
    {
        var draft = await DraftAsync("nurse");
        End(AdmissionStatus.Discharged);

        var saved = Accepted(await _service.UpdateAsync(draft, Save(diagnosis), Editor(who)));

        Assert.Equal((2, diagnosis, (int?)80), (saved.Revision, saved.Diagnosis, saved.PulseBpm));
    }
}
