using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-160: two requests at the same moment that each looked before the other wrote. Every action on a stay locks the rows it
/// decides on, so the second one waits and then sees the first: one open stay per patient, one end per stay, no open stay of
/// an archived patient or in a deleted department (BUSINESS_FLOWS F-22.3, F-22.6, F-22.11, F-22.15, F-22.16, F-22.23). Real PostgreSQL. The requests
/// are queued one by one behind a row the test holds, so the first is known; each test reads what was stored (rule 20).
/// Departments X and Y have one doctor each; a race that deletes one of them first moves its doctor away (R-096).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class AdmissionRaceTests : IAsyncLifetime
{
    private const string HasOpen = "The patient already has an open admission";
    private const string Archived = "The patient is archived.";
    private const string ArchiveOpen = "The patient has an open admission. Discharge the patient before archiving.";
    private const string NotOpen = "This admission is already discharged or cancelled";
    private const string NotDischarged = "Only a discharged admission can be reopened";
    private const string DepartmentOpen = "The department has an open admission and cannot be deleted";
    private const string DepartmentUsed = "The department still has doctors, nurses or services. Move them to another department, "
        + "and end temporary assignments to it, before deleting it.";

    private readonly ApiFixture _fixture;
    private readonly TestData _data;
    private TestUser _doctorX = null!, _doctorY = null!;
    private int _x, _y, _doctorXId, _doctorYId, _patient;

    public AdmissionRaceTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _data = new TestData(fixture.Factory);
    }

    public async Task InitializeAsync()
    {
        _x = await _data.CreateDepartmentAsync();
        _y = await _data.CreateDepartmentAsync();
        (_doctorX, _doctorXId) = await _data.LinkedDoctorAsync(_x);
        (_doctorY, _doctorYId) = await _data.LinkedDoctorAsync(_y);
        _patient = await _data.CreatePatientAsync();
    }

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private sealed record Request(TestUser Caller, HttpMethod Method, string Path, object? Body, string What);

    private Request AdmitToX => new(_doctorX, HttpMethod.Post, "/api/Admission",
        new { patientId = _patient, departmentId = _x, responsibleDoctorId = _doctorXId, type = "Emergency" }, "the admission to X");
    private Request AdmitToY => new(_doctorY, HttpMethod.Post, "/api/Admission",
        new { patientId = _patient, departmentId = _y, responsibleDoctorId = _doctorYId, type = "Emergency" }, "the admission to Y");
    private Request Archive => new(_data.AdminUser, HttpMethod.Delete, $"/api/Patient/{_patient}", null, "archiving the patient");
    private Request DeleteX => new(_data.AdminUser, HttpMethod.Delete, $"/api/Department/{_x}", null, "deleting department X");
    private Request Reopen(int id) => new(_data.AdminUser, HttpMethod.Post, $"/api/Admission/{id}/correct-discharge",
        new { reason = "Discharged by mistake" }, "reopening the stay");
    private Request Discharge(int id) => new(_doctorX, HttpMethod.Post, $"/api/Admission/{id}/discharge", new { }, "the discharge");
    private Request Cancel(int id) => new(_doctorX, HttpMethod.Post, $"/api/Admission/{id}/cancel", new { }, "the cancellation");

    private Request DeleteY => new(_data.AdminUser, HttpMethod.Delete, $"/api/Department/{_y}", null, "deleting department Y");
    private Request TransferToY(int id) => new(_doctorX, HttpMethod.Post, $"/api/Admission/{id}/transfer",
        new { departmentId = _y, responsibleDoctorId = _doctorYId }, "the transfer to Y");

    /// <summary>The same with a time, as it is entered after the discharge (Q-209).</summary>
    private Request LateTransferToY(int id, double hoursAgo = 2) => new(_doctorX, HttpMethod.Post, $"/api/Admission/{id}/transfer",
        new { departmentId = _y, responsibleDoctorId = _doctorYId, transferredAt = DateTime.UtcNow.AddHours(-hoursAgo) }, "the late transfer to Y");

    private Request CorrectTransferTo(int departmentId, int id) => new(_data.AdminUser, HttpMethod.Post, $"/api/Admission/{id}/correct-transfer",
        new { departmentId, reason = "Moved to the wrong department" }, "the correction");

    private Request WriteRecord(int id, TestUser? caller = null) => new(caller ?? _doctorX, HttpMethod.Post, "/api/MedicalRecord",
        new { patientId = _patient, admissionId = id, notes = "Synthetic note" }, "the new record");

    private async Task<HttpResponseMessage> SendAsync(Request request)
    {
        using var client = _fixture.Factory.ClientFor(request.Caller);
        using var message = new HttpRequestMessage(request.Method, request.Path);
        if (request.Body != null) message.Content = JsonContent.Create(request.Body, options: TestData.Json);
        return await client.SendAsync(message);
    }

    /// <summary>
    /// Sends <paramref name="first"/>, then <paramref name="second"/> once the first waits on the held row, then lets go. The
    /// first gets <paramref name="firstStatus"/>; the second is refused with exactly this status and text.
    /// </summary>
    private async Task RunInOrderAsync(RowLockHolder held, Request first, HttpStatusCode firstStatus,
        Request second, HttpStatusCode secondStatus, string secondRefusal)
    {
        var (firstResponse, secondResponse) = await QueueAsync(held, first, second);
        using (firstResponse)
        using (secondResponse)
        {
            await AssertAnsweredAsync(first, firstStatus, firstResponse);
            await ErrorBody.AssertRefusedAsync(secondResponse, secondStatus, secondRefusal);
        }
    }

    /// <summary>As <see cref="RunInOrderAsync"/>, but the second request is allowed too; the test then reads what was stored (rule 20).</summary>
    private async Task RunBothInOrderAsync(RowLockHolder held, Request first, HttpStatusCode firstStatus, Request second, HttpStatusCode secondStatus)
    {
        var (firstResponse, secondResponse) = await QueueAsync(held, first, second);
        using (firstResponse)
        using (secondResponse)
        {
            await AssertAnsweredAsync(first, firstStatus, firstResponse);
            await AssertAnsweredAsync(second, secondStatus, secondResponse);
        }
    }

    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> QueueAsync(RowLockHolder held, Request first, Request second)
    {
        await using var row = held;
        var sentFirst = SendAsync(first);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, held.ProcessId, 1, TimeSpan.FromSeconds(30), first.What + " to wait on the locked row");
        var sentSecond = SendAsync(second);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, held.ProcessId, 2, TimeSpan.FromSeconds(30), second.What + " to wait behind " + first.What);
        await held.ReleaseAsync();

        return (await sentFirst, await sentSecond);
    }

    private static async Task AssertAnsweredAsync(Request request, HttpStatusCode expected, HttpResponseMessage response) =>
        Assert.True(expected == response.StatusCode,
            $"{request.What} must answer {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

    /// <summary>Every audited action on the patient's stays, oldest stay first, each stay's newest first: a refusal adds none.</summary>
    private async Task<string[]> AuditedAsync()
    {
        var actions = new List<string>();
        foreach (var stay in await _data.StaysInDbAsync(_patient)) actions.AddRange(await _data.AuditActionsAsync("Admission", stay.Id));
        return actions.ToArray();
    }

    private async Task<string[]> StatusesAsync() => (await _data.StaysInDbAsync(_patient)).Select(s => s.Status).ToArray();

    private async Task<bool> IsArchivedAsync()
    {
        using var admin = _data.Admin;
        var patient = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/Patient/{_patient}", TestData.Json);
        return patient.GetProperty("archivedAt").ValueKind != System.Text.Json.JsonValueKind.Null;
    }

    // The patient's row is held without its key (FOR NO KEY UPDATE): behind FOR UPDATE the insert's foreign key would make
    // an admission wait even if the service locked nothing. Two departments, so neither waits on the other's department.
    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task Admission_TwoAtOnce_ExactlyOneOpenStay()
    {
        await RunInOrderAsync(await RowLockHolder.LockPatientExceptKeyAsync(_fixture.ConnectionString, _patient),
            AdmitToX, HttpStatusCode.Created, AdmitToY, HttpStatusCode.Conflict, HasOpen);

        var stay = Assert.Single(await _data.StaysInDbAsync(_patient));
        Assert.Equal(("Admitted", _x), (stay.Status, stay.DepartmentId));
        Assert.Equal(new[] { "Admission.Created" }, await _data.AuditActionsAsync("Admission", stay.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task AdmissionAndReopening_AtOnce_ExactlyOneOpenStay(bool admissionFirst)
    {
        var earlier = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);
        var held = await RowLockHolder.LockPatientExceptKeyAsync(_fixture.ConnectionString, _patient);

        await (admissionFirst
            ? RunInOrderAsync(held, AdmitToY, HttpStatusCode.Created, Reopen(earlier), HttpStatusCode.Conflict, HasOpen)
            : RunInOrderAsync(held, Reopen(earlier), HttpStatusCode.OK, AdmitToY, HttpStatusCode.Conflict, HasOpen));

        Assert.Equal(admissionFirst ? new[] { "Discharged", "Admitted" } : new[] { "Admitted" }, await StatusesAsync());
        Assert.Equal(admissionFirst
            ? new[] { "Admission.Discharged", "Admission.Created", "Admission.Created" }
            : new[] { "Admission.DischargeCorrected", "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-044")]
    [Trait("Scenario", "F-22.15")]
    public async Task AdmissionAndArchive_AtOnce_TheFirstWins(bool admissionFirst)
    {
        var held = await RowLockHolder.LockPatientExceptKeyAsync(_fixture.ConnectionString, _patient);

        await (admissionFirst
            ? RunInOrderAsync(held, AdmitToX, HttpStatusCode.Created, Archive, HttpStatusCode.Conflict, ArchiveOpen)
            : RunInOrderAsync(held, Archive, HttpStatusCode.NoContent, AdmitToX, HttpStatusCode.Conflict, Archived));

        Assert.Equal(admissionFirst ? new[] { "Admitted" } : [], await StatusesAsync());
        Assert.Equal(!admissionFirst, await IsArchivedAsync());
        // A refused admission has no id to look for; that it is audited nowhere is Admit_ArchivedPatient_IsConflict (unit).
        Assert.Equal(admissionFirst ? new[] { "Admission.Created" } : [], await AuditedAsync());
        Assert.Equal(admissionFirst ? new[] { "Patient.Created" } : new[] { "Patient.Archived", "Patient.Created" },
            await _data.AuditActionsAsync("Patient", _patient));
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-044")]
    [Trait("Scenario", "F-22.15")]
    public async Task ArchiveThenReopening_AtOnce_TheStayStaysDischarged()
    {
        var stay = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);

        await RunInOrderAsync(await RowLockHolder.LockPatientExceptKeyAsync(_fixture.ConnectionString, _patient),
            Archive, HttpStatusCode.NoContent, Reopen(stay), HttpStatusCode.Conflict, Archived);

        Assert.Equal(new[] { "Discharged" }, await StatusesAsync());
        Assert.True(await IsArchivedAsync(), "the patient was archived first and must stay archived");
        Assert.Equal(new[] { "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.11")]
    public async Task DischargeAndCancel_AtOnce_TheFirstWins(bool dischargeFirst)
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId, DateTime.UtcNow.AddHours(-1));
        var (first, second) = dischargeFirst ? (Discharge(id), Cancel(id)) : (Cancel(id), Discharge(id));

        await RunInOrderAsync(await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id),
            first, HttpStatusCode.OK, second, HttpStatusCode.Conflict, NotOpen);

        var ended = dischargeFirst ? "Discharged" : "Cancelled";
        Assert.Equal(new[] { ended }, await StatusesAsync());
        Assert.Equal(new[] { "Admission." + ended, "Admission.Created" }, await _data.AuditActionsAsync("Admission", id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.6")]
    public async Task TransferAndDischarge_AtOnce_TheFirstWins(bool transferFirst)
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId, DateTime.UtcNow.AddHours(-1));
        var held = await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id);

        // After the transfer the doctor of X is no longer one of the patient's current department.
        await (transferFirst
            ? RunInOrderAsync(held, TransferToY(id), HttpStatusCode.OK, Discharge(id), HttpStatusCode.Forbidden,
                "Only a doctor of the patient's current department can discharge the patient")
            : RunInOrderAsync(held, Discharge(id), HttpStatusCode.OK, TransferToY(id), HttpStatusCode.Conflict, NotOpen));

        Assert.Equal((id, transferFirst ? "Admitted" : "Discharged", transferFirst ? _y : _x), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(new[] { transferFirst ? "Admission.Transferred" : "Admission.Discharged", "Admission.Created" },
            await _data.AuditActionsAsync("Admission", id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.15")]
    public async Task TransferAndDeletingTheNewDepartment_AtOnce_TheFirstWins(bool transferFirst)
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId, DateTime.UtcNow.AddHours(-1));
        await _data.MoveDoctorAsync(_doctorYId, transferFirst ? _y : null);
        var held = await RowLockHolder.LockDepartmentAsync(_fixture.ConnectionString, _y);

        await (transferFirst
            ? RunInOrderAsync(held, TransferToY(id), HttpStatusCode.OK, DeleteY, HttpStatusCode.Conflict, DepartmentOpen)
            : RunInOrderAsync(held, DeleteY, HttpStatusCode.NoContent, TransferToY(id), HttpStatusCode.BadRequest, $"Department with ID {_y} not found"));

        Assert.Equal((id, "Admitted", transferFirst ? _y : _x), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(transferFirst ? new[] { "Admission.Transferred", "Admission.Created" } : new[] { "Admission.Created" }, await AuditedAsync());
        Assert.Equal(transferFirst ? new[] { "Department.Created" } : new[] { "Department.Deleted", "Department.Created" },
            await _data.AuditActionsAsync("Department", _y));
    }

    [Theory]
    [InlineData(false)] // the same request again
    [InlineData(true)] // another doctor of X, to a third department
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.23")]
    public async Task LateTransfer_TwoAtOnce_IsStoredOnce(bool anotherDoctor)
    {
        var id = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);
        var second = LateTransferToY(id);
        if (anotherDoctor)
        {
            var z = await _data.CreateDepartmentAsync();
            var (colleague, _) = await _data.LinkedDoctorAsync(_x);
            var (_, doctorZId) = await _data.LinkedDoctorAsync(z);
            second = second with { Caller = colleague, Body = new { departmentId = z, responsibleDoctorId = doctorZId, transferredAt = DateTime.UtcNow.AddHours(-2) } };
        }

        await RunInOrderAsync(await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id), LateTransferToY(id), HttpStatusCode.OK,
            second, HttpStatusCode.Forbidden, "Only a doctor of the patient's current department can transfer the patient");

        Assert.Equal((id, "Discharged", _y), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(new[] { (_x, _y, _doctorXId) }, await _data.StayChangesInDbAsync(id));
        Assert.Equal(new[] { "Admission.Transferred", "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }

    // The patient's row is held without its key, as above: only a transfer that locks the patient itself waits.
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // then both are allowed, as for any discharged stay (Q-212)
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-044")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.15")]
    public async Task LateTransferAndArchive_AtOnce_NoTransferAfterTheArchive(bool archiveFirst)
    {
        var id = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);
        var held = await RowLockHolder.LockPatientExceptKeyAsync(_fixture.ConnectionString, _patient);

        await (archiveFirst
            ? RunInOrderAsync(held, Archive, HttpStatusCode.NoContent, LateTransferToY(id), HttpStatusCode.Conflict, Archived)
            : RunBothInOrderAsync(held, LateTransferToY(id), HttpStatusCode.OK, Archive, HttpStatusCode.NoContent));

        Assert.Equal((id, "Discharged", archiveFirst ? _x : _y), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.True(await IsArchivedAsync(), "the archive is allowed whichever comes first");
        Assert.Equal(archiveFirst
            ? new[] { "Admission.Discharged", "Admission.Created" }
            : new[] { "Admission.Transferred", "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // then Y has a doctor and cannot be deleted (R-096, changes that part of Q-212)
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-096")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.15")]
    public async Task LateTransferAndDeletingTheNewDepartment_AtOnce_TheFirstWins(bool deleteFirst)
    {
        var id = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);
        await _data.MoveDoctorAsync(_doctorYId, deleteFirst ? null : _y);
        var held = await RowLockHolder.LockDepartmentAsync(_fixture.ConnectionString, _y);

        await (deleteFirst
            ? RunInOrderAsync(held, DeleteY, HttpStatusCode.NoContent, LateTransferToY(id), HttpStatusCode.BadRequest, $"Department with ID {_y} not found")
            : RunInOrderAsync(held, LateTransferToY(id), HttpStatusCode.OK, DeleteY, HttpStatusCode.Conflict, DepartmentUsed));

        Assert.Equal((id, "Discharged", deleteFirst ? _x : _y), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(deleteFirst
            ? new[] { "Admission.Discharged", "Admission.Created" }
            : new[] { "Admission.Transferred", "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
        Assert.Equal(deleteFirst ? new[] { "Department.Deleted", "Department.Created" } : new[] { "Department.Created" },
            await _data.AuditActionsAsync("Department", _y));
    }

    // The save locks nothing itself: the foreign key makes it wait on the department's row. A nurse, a service and an
    // assignment have the same foreign key, so one of the four is enough.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-096")]
    [Trait("Scenario", "F-15.7")]
    public async Task DoctorMoveAndDepartmentDelete_AtOnce_TheFirstWins(bool moveFirst)
    {
        var z = await _data.CreateDepartmentAsync();
        var doctorId = await _data.CreateDoctorAsync();
        var move = new Request(_data.AdminUser, HttpMethod.Put, $"/api/Doctor/{doctorId}",
            await _data.DoctorInDepartmentAsync(doctorId, z), "moving the doctor to Z");
        var delete = new Request(_data.AdminUser, HttpMethod.Delete, $"/api/Department/{z}", null, "deleting department Z");
        var held = await RowLockHolder.LockDepartmentAsync(_fixture.ConnectionString, z);

        await (moveFirst
            ? RunInOrderAsync(held, move, HttpStatusCode.OK, delete, HttpStatusCode.Conflict, DepartmentUsed)
            : RunInOrderAsync(held, delete, HttpStatusCode.NoContent, move, HttpStatusCode.Conflict,
                "The record is referenced by other data or violates a uniqueness rule."));

        using var admin = _data.Admin;
        var doctor = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);
        Assert.Equal(moveFirst ? z.ToString(CultureInfo.InvariantCulture) : "null", doctor.GetProperty("departmentId").GetRawText());
        Assert.Equal(moveFirst ? new[] { "Doctor.Updated", "Doctor.Created" } : new[] { "Doctor.Created" },
            await _data.AuditActionsAsync("Doctor", doctorId));
        Assert.Equal(moveFirst ? new[] { "Department.Created" } : new[] { "Department.Deleted", "Department.Created" },
            await _data.AuditActionsAsync("Department", z));
    }

    [Theory]
    [InlineData(2)] // before the discharge an hour ago
    [InlineData(0.5)] // after it
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    public async Task DischargeThenTransferWithATime_AtOnce_IsKeptOnlyBeforeTheDischarge(double hoursAgo)
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId, DateTime.UtcNow.AddHours(-3));
        var discharge = Discharge(id) with { Body = new { dischargedAt = DateTime.UtcNow.AddHours(-1) } };
        var held = await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id);
        var kept = hoursAgo > 1;

        await (kept
            ? RunBothInOrderAsync(held, discharge, HttpStatusCode.OK, LateTransferToY(id, hoursAgo), HttpStatusCode.OK)
            : RunInOrderAsync(held, discharge, HttpStatusCode.OK, LateTransferToY(id, hoursAgo), HttpStatusCode.BadRequest,
                "The transfer must be before the discharge"));

        Assert.Equal((id, "Discharged", kept ? _y : _x), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(kept
            ? new[] { "Admission.Transferred", "Admission.Discharged", "Admission.Created" }
            : new[] { "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.11")]
    public async Task Reopening_TwiceAtOnce_IsDoneOnce()
    {
        var id = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);

        await RunInOrderAsync(await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id), Reopen(id), HttpStatusCode.OK,
            Reopen(id), HttpStatusCode.Conflict, NotDischarged);

        Assert.Equal(new[] { "Admitted" }, await StatusesAsync());
        Assert.Equal(new[] { "Admission.DischargeCorrected", "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.23")]
    [Trait("Scenario", "F-22.11")]
    public async Task ReopeningThenLateTransfer_AtOnce_FollowsTheOpenStaysRules()
    {
        // Positive control (rule 4): LateTransfer_BeforeARecordOrAChangeOfDoctor_* (unit) accepts it while the stay is discharged.
        var id = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);
        using (var written = await SendAsync(WriteRecord(id))) Assert.Equal(HttpStatusCode.Created, written.StatusCode); // rule 18

        await RunInOrderAsync(await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id), Reopen(id), HttpStatusCode.OK,
            LateTransferToY(id), HttpStatusCode.BadRequest,
            "The transfer must be after the last change of the responsible doctor and the last medical record of the stay");

        Assert.Equal((id, "Admitted", _x), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(new[] { "Admission.DischargeCorrected", "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }

    [Fact]
    [Trait("Risk", "R-165")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_TwiceAtOnce_UndoesOneTransfer()
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId, DateTime.UtcNow.AddHours(-1));
        await _data.TransferAsync(_doctorX, id, _y, _doctorYId);
        await _data.TransferAsync(_doctorY, id, _x, _doctorXId);
        var held = await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id);

        await RunInOrderAsync(held, CorrectTransferTo(_x, id), HttpStatusCode.OK, CorrectTransferTo(_x, id), HttpStatusCode.Conflict,
            "The patient is not in this department");

        Assert.Equal((id, "Admitted", _y), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(new[] { false, true }, await _data.CorrectedChangesInDbAsync(id));
        Assert.Equal(new[] { "Admission.TransferCorrected", "Admission.Transferred", "Admission.Transferred", "Admission.Created" }, await AuditedAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-165")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectionAndANewTransfer_AtOnce_TheFirstWins(bool transferFirst)
    {
        var z = await _data.CreateDepartmentAsync();
        var (_, doctorZId) = await _data.LinkedDoctorAsync(z);
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId, DateTime.UtcNow.AddHours(-1));
        await _data.TransferAsync(_doctorX, id, _y, _doctorYId);
        var transfer = new Request(_doctorY, HttpMethod.Post, $"/api/Admission/{id}/transfer",
            new { departmentId = z, responsibleDoctorId = doctorZId }, "the transfer to Z");
        var held = await RowLockHolder.LockAdmissionAsync(_fixture.ConnectionString, id);

        await (transferFirst
            ? RunInOrderAsync(held, transfer, HttpStatusCode.OK, CorrectTransferTo(_y, id), HttpStatusCode.Conflict, "The patient is not in this department")
            : RunInOrderAsync(held, CorrectTransferTo(_y, id), HttpStatusCode.OK, transfer, HttpStatusCode.Forbidden,
                "Only a doctor of the patient's current department can transfer the patient"));

        Assert.Equal((id, "Admitted", transferFirst ? z : _x), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(transferFirst ? new[] { false, false } : new[] { true }, await _data.CorrectedChangesInDbAsync(id));
        Assert.Equal(new[] { transferFirst ? "Admission.Transferred" : "Admission.TransferCorrected", "Admission.Transferred", "Admission.Created" }, await AuditedAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.16")]
    [Trait("Scenario", "F-22.15")]
    public async Task CorrectionAndDeletingTheFormerDepartment_AtOnce_TheFirstWins(bool correctionFirst)
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId, DateTime.UtcNow.AddHours(-1));
        await _data.TransferAsync(_doctorX, id, _y, _doctorYId);
        await _data.MoveDoctorAsync(_doctorXId, correctionFirst ? _x : null);
        var held = await RowLockHolder.LockDepartmentAsync(_fixture.ConnectionString, _x);

        await (correctionFirst
            ? RunInOrderAsync(held, CorrectTransferTo(_y, id), HttpStatusCode.OK, DeleteX, HttpStatusCode.Conflict, DepartmentOpen)
            : RunInOrderAsync(held, DeleteX, HttpStatusCode.NoContent, CorrectTransferTo(_y, id), HttpStatusCode.Conflict,
                "The department of this admission no longer exists"));

        Assert.Equal((id, "Admitted", correctionFirst ? _x : _y), Assert.Single(await _data.StaysInDbAsync(_patient)));
        Assert.Equal(new[] { correctionFirst }, await _data.CorrectedChangesInDbAsync(id));
        Assert.Equal(correctionFirst ? new[] { "Department.Created" } : new[] { "Department.Deleted", "Department.Created" },
            await _data.AuditActionsAsync("Department", _x));
    }

    private async Task<string[]> RecordsOnAsync(int stay)
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Data.ApplicationDbContext>();
        return await db.MedicalRecords.AsNoTracking().Where(m => m.AdmissionId == stay).OrderBy(m => m.Id)
            .Select(m => m.DoctorId + " " + m.Status).ToArrayAsync();
    }

    // The stay's row is held without its key, as the patient's above: only a request that locks the stay itself waits.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.4")]
    [Trait("Scenario", "F-22.7")]
    public async Task CancelAndNewRecord_AtOnce_TheFirstWins(bool cancelFirst)
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId);
        var held = await RowLockHolder.LockAdmissionExceptKeyAsync(_fixture.ConnectionString, id);

        await (cancelFirst
            ? RunInOrderAsync(held, Cancel(id), HttpStatusCode.OK, WriteRecord(id), HttpStatusCode.Conflict,
                "A medical record cannot be written on a cancelled admission")
            : RunInOrderAsync(held, WriteRecord(id), HttpStatusCode.Created, Cancel(id), HttpStatusCode.Conflict,
                "The admission has a medical record and cannot be cancelled"));

        Assert.Equal(cancelFirst ? new[] { "Cancelled" } : new[] { "Admitted" }, await StatusesAsync());
        Assert.Equal(cancelFirst ? [] : new[] { $"{_doctorXId} Draft" }, await RecordsOnAsync(id));
        Assert.Equal(cancelFirst ? new[] { "Admission.Cancelled", "Admission.Created" } : new[] { "Admission.Created" }, await AuditedAsync());
    }

    [Fact]
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.8")]
    public async Task TwoDraftsOfOneDoctor_AtOnce_ExactlyOneIsWritten()
    {
        var id = await _data.AdmitAsync(_doctorX, _patient, _x, _doctorXId);
        var (nurse, _) = await _data.LinkedNurseAsync(_x); // her draft would belong to the same, responsible doctor

        await RunInOrderAsync(await RowLockHolder.LockAdmissionExceptKeyAsync(_fixture.ConnectionString, id),
            WriteRecord(id), HttpStatusCode.Created, WriteRecord(id, nurse), HttpStatusCode.Conflict,
            "The doctor already has a draft medical record for this admission");

        Assert.Equal(new[] { $"{_doctorXId} Draft" }, await RecordsOnAsync(id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.15")]
    public async Task AdmissionAndDepartmentDelete_AtOnce_TheFirstWins(bool admissionFirst)
    {
        await _data.MoveDoctorAsync(_doctorXId, admissionFirst ? _x : null);
        var held = await RowLockHolder.LockDepartmentAsync(_fixture.ConnectionString, _x);

        await (admissionFirst
            ? RunInOrderAsync(held, AdmitToX, HttpStatusCode.Created, DeleteX, HttpStatusCode.Conflict, DepartmentOpen)
            : RunInOrderAsync(held, DeleteX, HttpStatusCode.NoContent, AdmitToX, HttpStatusCode.BadRequest, $"Department with ID {_x} not found"));

        Assert.Equal(admissionFirst ? new[] { "Admitted" } : [], await StatusesAsync());
        Assert.Equal(admissionFirst ? new[] { "Admission.Created" } : [], await AuditedAsync());
        Assert.Equal(admissionFirst ? new[] { "Department.Created" } : new[] { "Department.Deleted", "Department.Created" },
            await _data.AuditActionsAsync("Department", _x));
        using var admin = _data.Admin;
        Assert.Equal(admissionFirst ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await admin.GetAsync($"/api/Department/{_x}")).StatusCode);
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.15")]
    public async Task DepartmentDeleteThenReopening_AtOnce_TheStayStaysDischarged()
    {
        var stay = await _data.DischargedStayAsync(_doctorX, _patient, _x, _doctorXId);
        await _data.MoveDoctorAsync(_doctorXId, null);

        await RunInOrderAsync(await RowLockHolder.LockDepartmentAsync(_fixture.ConnectionString, _x),
            DeleteX, HttpStatusCode.NoContent, Reopen(stay), HttpStatusCode.Conflict, "The department of this admission no longer exists");

        Assert.Equal(new[] { "Discharged" }, await StatusesAsync());
        Assert.Equal(new[] { "Admission.Discharged", "Admission.Created" }, await AuditedAsync());
    }
}
