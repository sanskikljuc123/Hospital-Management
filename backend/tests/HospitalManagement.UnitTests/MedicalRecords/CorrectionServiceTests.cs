using Data;
using Domain.Constants;
using Domain.Dtos;
using Domain.Entities;
using HospitalManagement.UnitTests.Support;
using Microsoft.Extensions.Time.Testing;
using Services.CareTeamService;
using Services.Common;
using Services.MedicalRecordService;

namespace HospitalManagement.UnitTests.MedicalRecords;

/// <summary>
/// Phase D of the medical-records plan: addenda on a signed record and the patient's correction requests (BUSINESS_FLOWS
/// F-20; RISK_REGISTER Q-163 … Q-169; R-145 … R-150). The care-team check runs in the controller first and is covered by
/// the API tests (CorrectionTests); these tests prove the rules. Expected texts are literals from the decisions, never the
/// service's constants (assertion rule 2).
/// </summary>
public sealed class CorrectionServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private const string OnlyOnSigned = "An addendum can be added only to a signed medical record";
    private const string FieldRule = "A nurse can change only vital signs and notes";
    private const string DepartmentRule = "A nurse can write only records of visits in her department";
    private const string OpenOnRecord = "This medical record already has an open correction request";
    private const string FiveOpen = "You already have 5 open correction requests";
    private const string Decided = "This correction request has already been decided";
    private const string ReasonRequired = "A reason is required to refuse a correction request";
    private const string Archived = "The patient is archived.";

    private readonly ApplicationDbContext _db = TestDb.Create();
    private readonly AuditSpy _audit = new();
    private readonly FakeCaller _caller = new() { UserName = "staff.one" };
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly CorrectionService _service;
    private readonly int _patientId, _otherPatientId, _signerId, _colleagueId, _nurseId, _departmentX, _departmentY;

    public CorrectionServiceTests()
    {
        var service = _db.AddService();
        _patientId = _db.AddPatient(service.Id).Id;
        _otherPatientId = _db.AddPatient(service.Id, "Other Patient").Id;
        _signerId = _db.AddDoctor("Signer").Id;
        _colleagueId = _db.AddDoctor("Colleague").Id;
        var x = new Department { Name = "Department X" };
        var y = new Department { Name = "Department Y" };
        _db.Departments.AddRange(x, y);
        _db.SaveChanges();
        (_departmentX, _departmentY) = (x.Id, y.Id);
        var nurse = new Nurse { FirstName = "Emily", LastName = "Carter", DepartmentId = x.Id };
        _db.Nurses.Add(nurse);
        _db.SaveChanges();
        _nurseId = nurse.Id;
        _service = new CorrectionService(_db, _audit, _caller, _clock);
    }

    public void Dispose() => _db.Dispose();

    private RecordEditor Nurse => RecordEditor.Nurse(_nurseId, new[] { _departmentX });
    private RecordEditor Colleague => RecordEditor.Doctor(_colleagueId);

    /// <summary>A record of a visit in department X, signed by the visit's doctor unless <paramref name="signed"/> is false.</summary>
    private int Record(bool signed = true, int? patientId = null, int? departmentId = -1)
    {
        var appointment = new Appointment
        {
            PatientId = patientId ?? _patientId, DoctorId = _signerId, DepartmentId = departmentId == -1 ? _departmentX : departmentId,
            ScheduledAt = Now.UtcDateTime.AddDays(-1), Status = AppointmentStatus.Completed
        };
        _db.Appointments.Add(appointment);
        _db.SaveChanges();
        var record = new MedicalRecord
        {
            PatientId = appointment.PatientId, DoctorId = _signerId, AppointmentId = appointment.Id, Diagnosis = "Original diagnosis",
            Treatment = "Original treatment", PulseBpm = 72, CreatedAt = Now.UtcDateTime.AddDays(-1),
            Status = signed ? MedicalRecordStatus.Signed : MedicalRecordStatus.Draft,
            SignedByDoctorId = signed ? _signerId : null, SignedAt = signed ? Now.UtcDateTime.AddHours(-20) : null
        };
        _db.MedicalRecords.Add(record);
        _db.SaveChanges();
        return record.Id;
    }

    private static MedicalRecordAddendumCreateDto Addendum(string field = "Diagnosis", string text = "Read: J20.9, not J02.9") =>
        new() { Field = field, Text = text };

    /// <summary>An open request of the record's patient, asserted to be stored.</summary>
    private async Task<int> OpenRequestAsync(int recordId, string text = "The diagnosis is not mine")
    {
        var result = await _service.RequestAsync(recordId, new CorrectionRequestCreateDto { Text = text });
        Assert.True(result.Success, result.Error);
        return result.Value!.Id;
    }

    /// <summary>The signed content of a record, its addenda and the audit actions, to show that nothing else changed.</summary>
    private (string?, string?, int?, MedicalRecordStatus, DateTime?, DateTime?, int, string) Stored(int recordId)
    {
        var record = _db.MedicalRecords.Single(m => m.Id == recordId);
        _db.Entry(record).Reload();
        return (record.Diagnosis, record.Treatment, record.PulseBpm, record.Status, record.SignedAt, record.UpdatedAt,
            _db.MedicalRecordAddenda.Count(a => a.MedicalRecordId == recordId), string.Join(", ", _audit.Actions));
    }

    private (CorrectionRequestStatus, int?, string?, int?, DateTime?) Request(int id)
    {
        var request = _db.CorrectionRequests.Single(r => r.Id == id);
        _db.Entry(request).Reload();
        return (request.Status, request.DecidedByDoctorId, request.RefusalReason, request.AddendumId, request.DecidedAt);
    }

    // ---- Addenda (R-145, R-146) ----

    [Fact]
    [Trait("Risk", "R-146")]
    [Trait("Scenario", "F-20.1")]
    public async Task AddAddendum_ColleagueOnSignedRecord_IsStoredWithAuthorAndTime_OriginalUnchanged_AuditIdsOnly()
    {
        var recordId = Record();
        var before = Stored(recordId);

        var result = await _service.AddAddendumAsync(recordId, Addendum(), Colleague);

        Assert.True(result.Success, result.Error);
        var addendum = Assert.Single(_db.MedicalRecordAddenda);
        Assert.Equal((recordId, "Diagnosis", "Read: J20.9, not J02.9", (int?)_colleagueId, (int?)null, "staff.one", Now.UtcDateTime),
            (addendum.MedicalRecordId, addendum.Field, addendum.Text, addendum.AuthorDoctorId, addendum.AuthorNurseId,
                addendum.AuthorUserName, addendum.CreatedAt));
        Assert.Equal(("Test Colleague", "Doctor"), (result.Value!.AuthorName, result.Value.AuthorRole));
        // The signed content, the signature and "last updated" stay as they were (R-146).
        Assert.Equal(before with { Item7 = 0, Item8 = "" }, Stored(recordId) with { Item7 = 0, Item8 = "" });
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.MedicalRecordAddendumAdded, recordId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                $"{{\"PatientId\":{_patientId},\"AddendumId\":{addendum.Id},\"Field\":\"Diagnosis\",\"AuthorDoctorId\":{_colleagueId},\"AuthorNurseId\":null,\"CorrectionRequestId\":null}}"),
            (entry.Action, entry.EntityId, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-145")]
    [Trait("Scenario", "F-20.2")]
    public async Task AddAddendum_Draft_IsConflict_AndStoresNothing()
    {
        var draft = Record(signed: false);
        var before = Stored(draft);

        var result = await _service.AddAddendumAsync(draft, Addendum(), Colleague);

        Assert.Equal((ResultStatus.Conflict, OnlyOnSigned), (result.Status, result.Error));
        Assert.Equal(before, Stored(draft));
        // Positive control (rule 4): the same addendum on a signed record is stored.
        Assert.True((await _service.AddAddendumAsync(Record(), Addendum(), Colleague)).Success, "signed record");
    }

    [Theory]
    [InlineData("Diagnosis")]
    [InlineData("Treatment")]
    [Trait("Risk", "R-145")]
    [Trait("Scenario", "F-20.5")]
    public async Task AddAddendum_NurseOnDiagnosisOrTreatment_IsForbiddenWithReason_AndStoresNothing(string field)
    {
        var recordId = Record();
        var before = Stored(recordId);

        var result = await _service.AddAddendumAsync(recordId, Addendum(field), Nurse);

        Assert.Equal((ResultStatus.Forbidden, FieldRule), (result.Status, result.Error));
        Assert.Equal(before, Stored(recordId));
    }

    [Theory]
    [InlineData("Notes")]
    [InlineData("SystolicMmHg")]
    [InlineData("DiastolicMmHg")]
    [InlineData("PulseBpm")]
    [InlineData("TemperatureC")]
    [InlineData("SpO2Percent")]
    [InlineData("WeightKg")]
    [Trait("Risk", "R-145")]
    [Trait("Scenario", "F-20.5")]
    public async Task AddAddendum_NurseOnVitalOrNotes_VisitOfHerDepartment_IsStoredWithTheNurse(string field)
    {
        var result = await _service.AddAddendumAsync(Record(), Addendum(field, "Pulse was 92, not 72"), Nurse);

        Assert.True(result.Success, result.Error);
        var addendum = Assert.Single(_db.MedicalRecordAddenda);
        Assert.Equal((field, (int?)null, (int?)_nurseId), (addendum.Field, addendum.AuthorDoctorId, addendum.AuthorNurseId));
        Assert.Equal(("Emily Carter", "Nurse"), (result.Value!.AuthorName, result.Value.AuthorRole));
    }

    [Theory]
    [InlineData("another department")]
    [InlineData("no department")]
    [Trait("Risk", "R-145")]
    [Trait("Risk", "R-144")]
    [Trait("Scenario", "F-20.5")]
    public async Task AddAddendum_NurseOnVisitOutsideHerDepartments_IsForbiddenWithReason_AndStoresNothing(string visitKind)
    {
        var recordId = Record(departmentId: visitKind == "another department" ? _departmentY : null);
        var before = Stored(recordId);

        var result = await _service.AddAddendumAsync(recordId, Addendum("Notes"), Nurse);

        Assert.Equal((ResultStatus.Forbidden, DepartmentRule), (result.Status, result.Error));
        Assert.Equal(before, Stored(recordId));
    }

    [Theory]
    [InlineData("diagnosis")]
    [InlineData("Status")]
    [InlineData("")]
    [Trait("Risk", "R-145")]
    [Trait("Scenario", "F-20.1")]
    public async Task AddAddendum_UnknownField_IsInvalidNamingTheFields_AndStoresNothing(string field)
    {
        var recordId = Record();
        var before = Stored(recordId);

        var result = await _service.AddAddendumAsync(recordId, Addendum(field), Colleague);

        Assert.Equal((ResultStatus.Invalid,
                $"Unknown field '{field}'. Use one of: Diagnosis, Treatment, Notes, SystolicMmHg, DiastolicMmHg, PulseBpm, TemperatureC, SpO2Percent, WeightKg"),
            (result.Status, result.Error));
        Assert.Equal(before, Stored(recordId));
    }

    [Fact]
    [Trait("Risk", "R-145")]
    [Trait("Scenario", "F-20.1")]
    public async Task AddAddendum_DeletedOrUnknownRecord_IsNotFound_AndStoresNothing()
    {
        var deleted = Record(signed: false);
        _db.MedicalRecords.Single(m => m.Id == deleted).DeletedAt = Now.UtcDateTime;
        _db.SaveChanges();

        var result = await _service.AddAddendumAsync(deleted, Addendum(), Colleague);

        Assert.Equal((ResultStatus.NotFound, $"Medical record with ID {deleted} not found"), (result.Status, result.Error));
        Assert.Empty(_db.MedicalRecordAddenda);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-146")]
    [Trait("Scenario", "F-20.7")]
    public async Task AddAddendum_ArchivedPatient_IsStored()
    {
        var recordId = Record();
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Now.UtcDateTime;
        _db.SaveChanges();

        var result = await _service.AddAddendumAsync(recordId, Addendum(), Colleague);

        Assert.True(result.Success, result.Error);
        Assert.Equal(recordId, Assert.Single(_db.MedicalRecordAddenda).MedicalRecordId);
    }

    // ---- Requests (R-147 … R-150) ----

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.8")]
    public async Task Request_OwnSignedRecord_IsOpen_WithTheSignerResponsible_AuditWithoutText()
    {
        var recordId = Record();

        var result = await _service.RequestAsync(recordId, new CorrectionRequestCreateDto { Text = "The diagnosis is not mine" });

        Assert.True(result.Success, result.Error);
        var request = Assert.Single(_db.CorrectionRequests);
        Assert.Equal((recordId, _patientId, "The diagnosis is not mine", CorrectionRequestStatus.Open, Now.UtcDateTime, (int?)null),
            (request.MedicalRecordId, request.PatientId, request.Text, request.Status, request.CreatedAt, request.DecidedByDoctorId));
        // Undecided: no deciding doctor and no addendum yet (Q-165).
        Assert.Equal(("Test Signer", (string?)null, (string?)null, (string?)null),
            (result.Value!.ResponsibleDoctorName, result.Value.DecidedByDoctorName, result.Value.AddendumField, result.Value.AddendumText));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.MedicalRecordCorrectionRequested, $"{{\"PatientId\":{_patientId},\"CorrectionRequestId\":{request.Id}}}"),
            (entry.Action, entry.Details));
    }

    [Fact]
    [Trait("Risk", "R-148")]
    [Trait("Scenario", "F-20.9")]
    public async Task Request_Draft_IsNotFound_AndStoresNothing()
    {
        var draft = Record(signed: false);

        var result = await _service.RequestAsync(draft, new CorrectionRequestCreateDto { Text = "Wrong" });

        Assert.Equal((ResultStatus.NotFound, $"Medical record with ID {draft} not found"), (result.Status, result.Error));
        Assert.Empty(_db.CorrectionRequests);
        Assert.Empty(_audit.Entries);
        // Positive control (rule 4): a signed record of the same patient takes the request.
        Assert.True((await _service.RequestAsync(Record(), new CorrectionRequestCreateDto { Text = "Wrong" })).Success, "signed record");
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.10")]
    public async Task Request_SecondOpenOnRecord_IsConflict_AndStoresNothing()
    {
        var recordId = Record();
        await OpenRequestAsync(recordId);
        var audit = string.Join(", ", _audit.Actions);

        var result = await _service.RequestAsync(recordId, new CorrectionRequestCreateDto { Text = "Again" });

        Assert.Equal((ResultStatus.Conflict, OpenOnRecord), (result.Status, result.Error));
        Assert.Single(_db.CorrectionRequests);
        Assert.Equal(audit, string.Join(", ", _audit.Actions));
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("withdrawn")]
    [InlineData("accepted")]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.10")]
    public async Task Request_AfterTheOpenOneWasDecided_IsAccepted(string outcome)
    {
        var recordId = Record();
        var first = await OpenRequestAsync(recordId);
        var decided = outcome switch
        {
            "refused" => await _service.RefuseAsync(first, new CorrectionRequestRefuseDto { Reason = "Correct as written" }, _signerId),
            "withdrawn" => await _service.WithdrawAsync(first),
            _ => await _service.AcceptAsync(first, Addendum(), _signerId)
        };
        Assert.True(decided.Success, decided.Error);

        var result = await _service.RequestAsync(recordId, new CorrectionRequestCreateDto { Text = "Please look again" });

        Assert.True(result.Success, result.Error);
        Assert.Equal(CorrectionRequestStatus.Open, Request(result.Value!.Id).Item1);
    }

    [Fact]
    [Trait("Risk", "R-150")]
    [Trait("Scenario", "F-20.11")]
    public async Task Request_FifthOpenOfThePatient_IsAccepted()
    {
        for (var i = 0; i < 4; i++) await OpenRequestAsync(Record());

        var result = await _service.RequestAsync(Record(), new CorrectionRequestCreateDto { Text = "Fifth" });

        Assert.True(result.Success, result.Error);
        Assert.Equal(5, _db.CorrectionRequests.Count(r => r.Status == CorrectionRequestStatus.Open));
    }

    [Fact]
    [Trait("Risk", "R-150")]
    [Trait("Scenario", "F-20.11")]
    public async Task Request_SixthOpenOfThePatient_IsConflict_AndStoresNothing()
    {
        for (var i = 0; i < 5; i++) await OpenRequestAsync(Record());
        // Another patient's open requests do not count, and a decided one of this patient does not either.
        await OpenRequestAsync(Record(patientId: _otherPatientId));
        var audit = string.Join(", ", _audit.Actions);
        var sixth = Record();

        var result = await _service.RequestAsync(sixth, new CorrectionRequestCreateDto { Text = "Sixth" });

        Assert.Equal((ResultStatus.Conflict, FiveOpen), (result.Status, result.Error));
        Assert.Equal(6, _db.CorrectionRequests.Count());
        Assert.Equal(audit, string.Join(", ", _audit.Actions));
        // Positive control (rule 4): once one is withdrawn, the same request is accepted.
        Assert.True((await _service.WithdrawAsync(_db.CorrectionRequests.First(r => r.PatientId == _patientId).Id)).Success, "withdraw");
        Assert.True((await _service.RequestAsync(sixth, new CorrectionRequestCreateDto { Text = "Sixth" })).Success, "after withdrawal");
    }

    [Fact]
    [Trait("Risk", "R-150")]
    [Trait("Scenario", "F-20.11")]
    public async Task Request_ArchivedPatient_IsConflict_AndStoresNothing()
    {
        var recordId = Record();
        _db.Patients.Single(p => p.Id == _patientId).ArchivedAt = Now.UtcDateTime;
        _db.SaveChanges();

        var result = await _service.RequestAsync(recordId, new CorrectionRequestCreateDto { Text = "Wrong" });

        Assert.Equal((ResultStatus.Conflict, Archived), (result.Status, result.Error));
        Assert.Empty(_db.CorrectionRequests);
        Assert.Empty(_audit.Entries);
    }

    // ---- Decisions (R-149) ----

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.12")]
    public async Task Accept_ColleagueOfTheTeam_WritesTheLinkedAddendum_AndDecides_AuditIdsOnly()
    {
        var recordId = Record();
        var requestId = await OpenRequestAsync(recordId);
        _audit.Entries.Clear();
        _clock.Advance(TimeSpan.FromHours(2));

        var result = await _service.AcceptAsync(requestId, Addendum(), _colleagueId);

        Assert.True(result.Success, result.Error);
        var addendum = Assert.Single(_db.MedicalRecordAddenda);
        Assert.Equal((CorrectionRequestStatus.Accepted, (int?)_colleagueId, (string?)null, (int?)addendum.Id, (DateTime?)Now.UtcDateTime.AddHours(2)),
            Request(requestId));
        Assert.Equal((recordId, "Diagnosis", (int?)_colleagueId), (addendum.MedicalRecordId, addendum.Field, addendum.AuthorDoctorId));
        Assert.Equal(((int?)addendum.Id, "Diagnosis", "Read: J20.9, not J02.9", "Test Colleague", "Test Signer"),
            (result.Value!.AddendumId, result.Value.AddendumField, result.Value.AddendumText, result.Value.DecidedByDoctorName,
                result.Value.ResponsibleDoctorName));
        // The record shows the addendum linked to the request it answered.
        Assert.Equal((int?)requestId, Assert.Single((await new MedicalRecordService(_db, _audit, _caller, _clock)
            .GetByIdAsync(recordId))!.Addenda).CorrectionRequestId);
        Assert.Equal(new[]
            {
                (AuditActions.MedicalRecordAddendumAdded,
                    $"{{\"PatientId\":{_patientId},\"AddendumId\":{addendum.Id},\"Field\":\"Diagnosis\",\"AuthorDoctorId\":{_colleagueId},\"AuthorNurseId\":null,\"CorrectionRequestId\":{requestId}}}"),
                (AuditActions.MedicalRecordCorrectionAccepted,
                    $"{{\"PatientId\":{_patientId},\"CorrectionRequestId\":{requestId},\"AddendumId\":{addendum.Id},\"DecidedByDoctorId\":{_colleagueId}}}")
            },
            _audit.Entries.Select(e => (e.Action, e.Details)));
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.12")]
    public async Task Accept_UnknownField_IsInvalid_AndTheRequestStaysOpen()
    {
        var requestId = await OpenRequestAsync(Record());
        _audit.Entries.Clear();

        var result = await _service.AcceptAsync(requestId, Addendum("Status"), _signerId);

        Assert.Equal(ResultStatus.Invalid, result.Status);
        Assert.StartsWith("Unknown field 'Status'.", result.Error, StringComparison.Ordinal);
        Assert.Equal((CorrectionRequestStatus.Open, (int?)null, (string?)null, (int?)null, (DateTime?)null), Request(requestId));
        Assert.Empty(_db.MedicalRecordAddenda);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.13")]
    public async Task Refuse_WithReason_IsRefusedWithTheReasonVerbatim_AuditWithoutReason()
    {
        var requestId = await OpenRequestAsync(Record());
        _audit.Entries.Clear();

        var result = await _service.RefuseAsync(requestId, new CorrectionRequestRefuseDto { Reason = "  The X-ray shows J20.9.  " }, _signerId);

        Assert.True(result.Success, result.Error);
        Assert.Equal((CorrectionRequestStatus.Refused, (int?)_signerId, "  The X-ray shows J20.9.  ", (int?)null, (DateTime?)Now.UtcDateTime),
            Request(requestId));
        Assert.Empty(_db.MedicalRecordAddenda);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.MedicalRecordCorrectionRefused,
                $"{{\"PatientId\":{_patientId},\"CorrectionRequestId\":{requestId},\"DecidedByDoctorId\":{_signerId}}}"),
            (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.13")]
    public async Task Refuse_WithoutReason_IsInvalid_AndTheRequestStaysOpen(string? reason)
    {
        var requestId = await OpenRequestAsync(Record());
        _audit.Entries.Clear();

        var result = await _service.RefuseAsync(requestId, new CorrectionRequestRefuseDto { Reason = reason }, _signerId);

        Assert.Equal((ResultStatus.Invalid, ReasonRequired), (result.Status, result.Error));
        Assert.Equal((CorrectionRequestStatus.Open, (int?)null, (string?)null, (int?)null, (DateTime?)null), Request(requestId));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.15")]
    public async Task Withdraw_OpenRequest_IsWithdrawnWithoutADoctor_AuditIdsOnly()
    {
        var recordId = Record();
        var requestId = await OpenRequestAsync(recordId);
        _audit.Entries.Clear();

        var result = await _service.WithdrawAsync(requestId);

        Assert.True(result.Success, result.Error);
        Assert.Equal((CorrectionRequestStatus.Withdrawn, (int?)null, (string?)null, (int?)null, (DateTime?)Now.UtcDateTime), Request(requestId));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.MedicalRecordCorrectionWithdrawn, $"{{\"PatientId\":{_patientId},\"CorrectionRequestId\":{requestId}}}"),
            (entry.Action, entry.Details));
    }

    [Theory]
    [InlineData("accepted", "accept")]
    [InlineData("accepted", "refuse")]
    [InlineData("refused", "accept")]
    [InlineData("refused", "withdraw")]
    [InlineData("withdrawn", "accept")]
    [InlineData("withdrawn", "refuse")]
    [InlineData("withdrawn", "withdraw")]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.14")]
    public async Task Decide_RequestNoLongerOpen_IsConflict_AndNothingChanges(string state, string action)
    {
        var recordId = Record();
        var requestId = await OpenRequestAsync(recordId);
        var first = state switch
        {
            "accepted" => await _service.AcceptAsync(requestId, Addendum(), _signerId),
            "refused" => await _service.RefuseAsync(requestId, new CorrectionRequestRefuseDto { Reason = "Correct as written" }, _signerId),
            _ => await _service.WithdrawAsync(requestId)
        };
        Assert.True(first.Success, first.Error);
        var before = (Request(requestId), Stored(recordId));

        var result = action switch
        {
            "accept" => await _service.AcceptAsync(requestId, Addendum("Treatment", "Second answer"), _colleagueId),
            "refuse" => await _service.RefuseAsync(requestId, new CorrectionRequestRefuseDto { Reason = "Second answer" }, _colleagueId),
            _ => await _service.WithdrawAsync(requestId)
        };

        Assert.Equal((ResultStatus.Conflict, Decided), (result.Status, result.Error));
        Assert.Equal(before, (Request(requestId), Stored(recordId)));
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.14")]
    public async Task Decide_UnknownRequest_IsNotFound()
    {
        Assert.Equal((ResultStatus.NotFound, "Correction request not found"),
            ((await _service.WithdrawAsync(404)).Status, (await _service.WithdrawAsync(404)).Error));
        Assert.Equal((ResultStatus.NotFound, "Correction request not found"),
            ((await _service.AcceptAsync(404, Addendum(), _signerId)).Status, (await _service.AcceptAsync(404, Addendum(), _signerId)).Error));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    [Trait("Risk", "R-149")]
    [Trait("Scenario", "F-20.14")]
    public async Task GetRecordId_IsTheRequestsRecord_OrNullForAnUnknownRequest()
    {
        // Two records first, so the record's id differs from the patient's and the request's (an independent value, rule 2).
        Record();
        Record();
        var recordId = Record();
        var requestId = await OpenRequestAsync(recordId);

        Assert.NotEqual(_patientId, recordId); // rule 18
        Assert.Equal((recordId, (int?)null), (await _service.GetRecordIdAsync(requestId), await _service.GetRecordIdAsync(requestId + 100)));
    }

    // ---- Lists (R-147, Q-165, Q-167) ----

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.16")]
    public async Task GetOfPatient_OnlyOwn_NewestFirst_WithReasonAndAddendum()
    {
        var refused = await OpenRequestAsync(Record(), "First");
        var refuse = (await _service.RefuseAsync(refused, new CorrectionRequestRefuseDto { Reason = "Correct as written" }, _signerId));
        Assert.True(refuse.Success, refuse.Error);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var accepted = await OpenRequestAsync(Record(), "Second");
        var accept = (await _service.AcceptAsync(accepted, Addendum(), _colleagueId));
        Assert.True(accept.Success, accept.Error);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await OpenRequestAsync(Record(patientId: _otherPatientId), "Someone else's");

        var list = await _service.GetOfPatientAsync(_patientId);

        Assert.Equal(new[]
            {
                (accepted, "Second", CorrectionRequestStatus.Accepted, (string?)null, (string?)"Read: J20.9, not J02.9"),
                (refused, "First", CorrectionRequestStatus.Refused, (string?)"Correct as written", (string?)null)
            },
            list.Select(r => (r.Id, r.Text, r.Status, r.RefusalReason, r.AddendumText)));
    }

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.17")]
    public async Task GetOpenForCareTeam_OnlyOpenRequestsOfTheTeamsPatients_OldestFirst()
    {
        var first = await OpenRequestAsync(Record(), "First");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var second = await OpenRequestAsync(Record(), "Second");
        var decided = await OpenRequestAsync(Record(), "Decided");
        var withdraw = (await _service.WithdrawAsync(decided));
        Assert.True(withdraw.Success, withdraw.Error);
        // The other patient's only visit is with another doctor, outside department X.
        var outsider = _db.AddDoctor("Outsider").Id;
        var visit = new Appointment
        {
            PatientId = _otherPatientId, DoctorId = outsider, DepartmentId = _departmentY, ScheduledAt = Now.UtcDateTime.AddDays(-1),
            Status = AppointmentStatus.Completed
        };
        _db.Appointments.Add(visit);
        _db.SaveChanges();
        var otherRecord = new MedicalRecord
        {
            PatientId = _otherPatientId, DoctorId = outsider, AppointmentId = visit.Id, Diagnosis = "D", CreatedAt = Now.UtcDateTime,
            Status = MedicalRecordStatus.Signed, SignedByDoctorId = outsider, SignedAt = Now.UtcDateTime
        };
        _db.MedicalRecords.Add(otherRecord);
        _db.SaveChanges();
        var notInTeam = await OpenRequestAsync(otherRecord.Id, "Not in the team");

        var signersList = await _service.GetOpenForCareTeamAsync(new CareTeam(_signerId, Array.Empty<int>()));
        var outsidersList = await _service.GetOpenForCareTeamAsync(new CareTeam(outsider, Array.Empty<int>()));

        Assert.Equal(new[] { (first, (string?)"Test Patient"), (second, (string?)"Test Patient") }, signersList.Select(r => (r.Id, r.PatientName)));
        Assert.Equal(new[] { notInTeam }, outsidersList.Select(r => r.Id));
    }

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.17")]
    public async Task GetOpenForCareTeam_EveryPatientOfTheTeam_IsListed()
    {
        // The signer's team holds both patients: one visit each.
        var own = await OpenRequestAsync(Record(), "Own");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var other = await OpenRequestAsync(Record(patientId: _otherPatientId), "Other");

        var list = await _service.GetOpenForCareTeamAsync(new CareTeam(_signerId, Array.Empty<int>()));

        Assert.Equal(new[] { own, other }, list.Select(r => r.Id));
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-22.5")]
    public async Task GetOpenForCareTeam_HoldsAPatientOfTheTeamsStay_UntilTheStayIsCancelled()
    {
        // Both visits were in department X; the patient is then admitted to department Y under the colleague.
        var admitted = await OpenRequestAsync(Record(), "Of the admitted patient");
        await OpenRequestAsync(Record(patientId: _otherPatientId), "Of the other patient");
        var stay = new Admission
        {
            PatientId = _patientId, DepartmentId = _departmentY, ResponsibleDoctorId = _colleagueId, AdmittedByDoctorId = _colleagueId,
            AdmittedAt = Now.UtcDateTime, CreatedAt = Now.UtcDateTime
        };
        _db.Admissions.Add(stay);
        _db.SaveChanges();
        var team = new CareTeam(null, new[] { _departmentY });

        var whileAdmitted = (await _service.GetOpenForCareTeamAsync(team)).Select(r => r.Id).ToArray();
        stay.Status = AdmissionStatus.Cancelled;
        _db.SaveChanges();
        var afterCancel = (await _service.GetOpenForCareTeamAsync(team)).Select(r => r.Id).ToArray();

        Assert.Equal(new[] { admitted }, whileAdmitted);
        Assert.Equal(Array.Empty<int>(), afterCancel);
    }

    [Fact]
    [Trait("Risk", "R-146")]
    [Trait("Risk", "R-148")]
    [Trait("Scenario", "F-20.6")]
    public async Task Record_ListsAddendaOldestFirst_WithAuthorAndRole_ThePatientsViewHidesTheNurse()
    {
        var recordId = Record();
        async Task AddAsync(RecordEditor editor, string text)
        {
            var result = await _service.AddAddendumAsync(recordId, Addendum("Notes", text), editor);
            Assert.True(result.Success, result.Error);
        }
        await AddAsync(Colleague, "First");
        _clock.Advance(TimeSpan.FromMinutes(1));
        await AddAsync(Nurse, "Second");
        await AddAsync(Colleague, "Third"); // same time as Second: the id decides
        var records = new MedicalRecordService(_db, _audit, _caller, _clock);

        var staff = (await records.GetByIdAsync(recordId, includeDrafts: true))!.Addenda;
        var patient = (await records.GetByIdAsync(recordId, includeDrafts: false))!.Addenda;

        Assert.Equal(new[]
            {
                ("First", (string?)"Test Colleague", "Doctor", (int?)null),
                ("Second", (string?)"Emily Carter", "Nurse", (int?)_nurseId),
                ("Third", (string?)"Test Colleague", "Doctor", (int?)null)
            },
            staff.Select(a => (a.Text, a.AuthorName, a.AuthorRole, a.AuthorNurseId)));
        Assert.Equal(new[]
            {
                ("First", (string?)"Test Colleague", "Doctor", (int?)null),
                ("Second", (string?)null, "Nurse", (int?)null),
                ("Third", (string?)"Test Colleague", "Doctor", (int?)null)
            },
            patient.Select(a => (a.Text, a.AuthorName, a.AuthorRole, a.AuthorNurseId)));
    }

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.9")]
    public async Task Request_UnknownRecord_IsNotFound_AndStoresNothing()
    {
        var result = await _service.RequestAsync(9_999, new CorrectionRequestCreateDto { Text = "Probe" });

        Assert.Equal((ResultStatus.NotFound, "Medical record with ID 9999 not found"), (result.Status, result.Error));
        Assert.Empty(_db.CorrectionRequests);
    }

    [Fact]
    [Trait("Risk", "R-147")]
    [Trait("Scenario", "F-20.16")]
    [Trait("Scenario", "F-20.17")]
    public async Task Lists_RequestsOfTheSameMoment_AreOrderedById()
    {
        // Same time: the patient sees the later one first, the doctor the earlier one first.
        var earlier = await OpenRequestAsync(Record(), "Earlier");
        var later = await OpenRequestAsync(Record(), "Later");

        var patients = await _service.GetOfPatientAsync(_patientId);
        var doctors = await _service.GetOpenForCareTeamAsync(new CareTeam(_signerId, Array.Empty<int>()));

        Assert.Equal(new[] { later, earlier }, patients.Select(r => r.Id));
        Assert.Equal(new[] { earlier, later }, doctors.Select(r => r.Id));
    }

    [Fact]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.3")]
    public async Task GetOpenOfPatient_OnlyThatPatientsOpenRequests_OldestFirst_ThenById()
    {
        var refused = await OpenRequestAsync(Record(), "Refused");
        Assert.True((await _service.RefuseAsync(refused, new CorrectionRequestRefuseDto { Reason = "Correct as written" }, _signerId)).Success, "refuse");
        var first = await OpenRequestAsync(Record(), "First");
        var sameMoment = await OpenRequestAsync(Record(), "Same moment");
        _clock.Advance(TimeSpan.FromMinutes(1));
        var later = await OpenRequestAsync(Record(), "Later");
        await OpenRequestAsync(Record(patientId: _otherPatientId), "Other patient");

        var list = await _service.GetOpenOfPatientAsync(_patientId);

        Assert.Equal(new[] { first, sameMoment, later }, list.Select(r => r.Id));
    }
}
