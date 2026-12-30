using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Stays in the hospital through the API (BUSINESS_FLOWS F-22; RISK_REGISTER Q-177 … Q-185, R-160, R-162, R-163): what each
/// role reads, the exact fields, the input checks and the database's own rules. Who may write and the time limits are in
/// AdmissionServiceTests, the role matrix in <see cref="AuthorizationMatrix"/>, another patient's stay in
/// <see cref="BolaTests"/> and the races in AdmissionRaceTests. Department X: doctor <c>_doctor</c> and nurse <c>_nurse</c>.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class AdmissionTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private TestUser _doctor = null!, _nurse = null!, _patient = null!;
    private int _department, _doctorId, _nurseId, _patientId;

    public AdmissionTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        _department = await _data.CreateDepartmentAsync();
        (_doctor, _doctorId) = await _data.LinkedDoctorAsync(_department);
        (_nurse, _nurseId) = await _data.LinkedNurseAsync(_department);
        (_patient, _patientId) = await _data.LinkedPatientAsync();
    }

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    /// <summary>A valid admission, with the given members changed; <c>null</c> leaves a member out.</summary>
    private Dictionary<string, object> Body(params (string Member, object? Value)[] changes)
    {
        var body = new Dictionary<string, object>
        {
            ["patientId"] = _patientId, ["departmentId"] = _department, ["responsibleDoctorId"] = _doctorId, ["type"] = "Planned"
        };
        foreach (var (member, value) in changes)
            if (value == null) body.Remove(member);
            else body[member] = value;
        return body;
    }

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(TestUser caller, string path)
    {
        using var client = _factory.ClientFor(caller);
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpResponseMessage> PostAsync(TestUser caller, string path, object body)
    {
        using var client = _factory.ClientFor(caller);
        return await client.PostAsJsonAsync(path, body, TestData.Json);
    }

    private static int[] Ids(string listBody) =>
        JsonDocument.Parse(listBody).RootElement.EnumerateArray().Select(a => a.GetProperty("id").GetInt32()).ToArray();

    /// <summary>The same stay as someone who did not admit the patient reads it; the text must say yes before (rule 4).</summary>
    private static string NotByMe(string stay)
    {
        Assert.Contains("\"admittedByMe\":true", stay, StringComparison.Ordinal);
        return stay.Replace("\"admittedByMe\":true", "\"admittedByMe\":false", StringComparison.Ordinal);
    }

    // ---------- Reading ----------

    [Fact]
    [Trait("Risk", "R-162")]
    [Trait("Risk", "R-004")]
    [Trait("Scenario", "F-22.13")]
    public async Task Patient_CancelledStay_IsNotListed_AndByIdIsTheSameEmpty403AsUnknown()
    {
        var cancelled = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId);
        // Control: while it is open the patient reads it, in the list and by id.
        Assert.Equal(new[] { cancelled }, Ids((await GetAsync(_patient, "/api/Admission")).Body));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_patient, $"/api/Admission/{cancelled}")).Status);
        using (var response = await PostAsync(_nurse, $"/api/Admission/{cancelled}/cancel", new { }))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var open = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId);

        Assert.Equal(new[] { open }, Ids((await GetAsync(_patient, "/api/Admission")).Body));
        Assert.Equal((HttpStatusCode.Forbidden, ""), await GetAsync(_patient, $"/api/Admission/{cancelled}"));
        Assert.Equal((HttpStatusCode.Forbidden, ""), await GetAsync(_patient, $"/api/Admission/{TestData.MissingId}"));
        // Staff keep seeing it (Q-181).
        Assert.Equal(new[] { open, cancelled }, Ids((await GetAsync(_nurse, $"/api/Admission?patientId={_patientId}")).Body));
        var read = await GetAsync(_nurse, $"/api/Admission/{cancelled}");
        Assert.Equal((HttpStatusCode.OK, "Cancelled"), (read.Status, JsonDocument.Parse(read.Body).RootElement.GetProperty("status").GetString()));
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-22.1")]
    public async Task Admit_Returns201_ReadBackByAdminAndAnotherDepartment()
    {
        // Two hours ago in whole seconds, sent as the clock on a wall in UTC+01:00 shows it.
        var now = DateTime.UtcNow;
        var admittedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)).AddHours(-2);
        OutsideUtc.Require(admittedAt);
        var sent = admittedAt.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss'+01:00'", CultureInfo.InvariantCulture);
        var stored = admittedAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var (outsider, _) = await _data.LinkedNurseAsync(await _data.CreateDepartmentAsync());

        using var response = await PostAsync(_nurse, "/api/Admission", Body(("admittedAt", sent)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadAsStringAsync();
        var stay = JsonDocument.Parse(created).RootElement;
        var id = stay.GetProperty("id").GetInt32();
        Assert.Equal($"/api/Admission/{id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal((_patientId, _department, _doctorId, "Planned", "Admitted", stored),
            (stay.GetProperty("patientId").GetInt32(), stay.GetProperty("departmentId").GetInt32(), stay.GetProperty("responsibleDoctorId").GetInt32(),
                stay.GetProperty("type").GetString(), stay.GetProperty("status").GetString(), stay.GetProperty("admittedAt").GetString()));
        Assert.Equal((HttpStatusCode.OK, created), await GetAsync(_nurse, $"/api/Admission/{id}"));
        // For the others only "admitted by me" differs (Q-205).
        Assert.Equal((HttpStatusCode.OK, NotByMe(created)), await GetAsync(_data.AdminUser, $"/api/Admission/{id}"));
        Assert.Equal((HttpStatusCode.OK, NotByMe(created)), await GetAsync(outsider, $"/api/Admission/{id}"));
    }

    [Theory]
    [InlineData("Admin", false)]
    [InlineData("Doctor", false)]
    [InlineData("Nurse", true)] // she admitted (Q-205)
    [InlineData("Patient", false)]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.13")]
    [Trait("Scenario", "F-22.19")]
    public async Task Stay_HasExactlyTheAllowedFields(string role, bool admittedByMe)
    {
        // An allowlist (rule 4): no clinical content, no name of who admitted, no reason of a correction (Q-181, Q-185).
        string[] allowed = ["admittedAt", "admittedByMe", "departmentId", "dischargedAt", "id", "patientId", "patientName", "responsibleDoctorId",
            "responsibleDoctorName", "status", "transfers", "type"];
        string[] allowedOfATransfer = ["fromDepartmentId", "toDepartmentId", "transferredAt"];
        var id = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId);
        var other = await _data.CreateDepartmentAsync();
        await _data.TransferAsync(_doctor, id, other, (await _data.LinkedDoctorAsync(other)).DoctorId);
        var reader = role switch { "Admin" => _data.AdminUser, "Doctor" => _doctor, "Nurse" => _nurse, _ => _patient };

        var byId = JsonDocument.Parse((await GetAsync(reader, $"/api/Admission/{id}")).Body).RootElement;
        var listed = JsonDocument.Parse((await GetAsync(reader, $"/api/Admission?patientId={_patientId}")).Body).RootElement;

        Assert.Equal(allowed, byId.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(allowed, Assert.Single(listed.EnumerateArray()).EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal((admittedByMe, admittedByMe),
            (byId.GetProperty("admittedByMe").GetBoolean(), listed[0].GetProperty("admittedByMe").GetBoolean()));
        // The history of the stay's departments shows both (Q-178), without the doctors.
        var transfer = Assert.Single(byId.GetProperty("transfers").EnumerateArray());
        Assert.Equal(allowedOfATransfer, transfer.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal((_department, other), (transfer.GetProperty("fromDepartmentId").GetInt32(), transfer.GetProperty("toDepartmentId").GetInt32()));
    }

    // ---------- Writing ----------

    [Theory]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [Trait("Risk", "R-157")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.2")]
    [Trait("Scenario", "F-22.4")]
    public async Task StaffOfAnotherDepartment_AdmitOrCancel_Get403WithTheReason_NothingChanges(string role)
    {
        var otherDepartment = await _data.CreateDepartmentAsync();
        var (outsider, _) = role == "Doctor" ? await _data.LinkedDoctorAsync(otherDepartment) : await _data.LinkedNurseAsync(otherDepartment);
        using (var admitted = await PostAsync(outsider, "/api/Admission", Body()))
            await ErrorBody.AssertRefusedAsync(admitted, HttpStatusCode.Forbidden, "You can admit a patient only to your own department");
        Assert.Equal(0, await StaysInDbAsync());

        var id = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId); // the same body from the department (rule 4)
        using var cancelled = await PostAsync(outsider, $"/api/Admission/{id}/cancel", new { });

        await ErrorBody.AssertRefusedAsync(cancelled, HttpStatusCode.Forbidden,
            "Only a doctor of the current department or the nurse who admitted the patient can cancel the admission");
        Assert.Equal((1, 0), (await StaysInDbAsync("Admitted"), await AuditedByAsync(outsider)));
        Assert.Equal(new[] { "Admission.Created" }, await _data.AuditActionsAsync("Admission", id));
    }

    [Fact]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.11")]
    public async Task DoctorOfAnotherDepartment_Discharges_Gets403WithTheReason_TheStayStaysOpen()
    {
        var (outsider, _) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
        var id = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId);

        using var refused = await PostAsync(outsider, $"/api/Admission/{id}/discharge", new { });

        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Forbidden, "Only a doctor of the patient's current department can discharge the patient");
        Assert.Equal(1, await StaysInDbAsync("Admitted"));
        Assert.Equal(new[] { "Admission.Created" }, await _data.AuditActionsAsync("Admission", id));
        using var discharged = await PostAsync(_doctor, $"/api/Admission/{id}/discharge", new { }); // a doctor of the department (rule 4)
        Assert.Equal((HttpStatusCode.OK, 1), (discharged.StatusCode, await StaysInDbAsync("Discharged")));
    }

    [Theory]
    [InlineData("transfer", "Only a doctor of the patient's current department can transfer the patient")]
    [InlineData("responsible-doctor", "Only a doctor of the patient's current department can change the responsible doctor")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.6")]
    public async Task DoctorOfAnotherDepartment_TransfersOrChangesTheDoctor_Gets403WithTheReason_NothingChanges(string action, string reason)
    {
        var otherDepartment = await _data.CreateDepartmentAsync();
        var (outsider, outsiderId) = await _data.LinkedDoctorAsync(otherDepartment);
        var (_, colleagueId) = await _data.LinkedDoctorAsync(_department);
        var id = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId);
        object body = action == "transfer" ? new { departmentId = otherDepartment, responsibleDoctorId = outsiderId } : new { responsibleDoctorId = colleagueId };
        var before = await GetAsync(_nurse, $"/api/Admission/{id}");

        using var refused = await PostAsync(outsider, $"/api/Admission/{id}/{action}", body);

        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Forbidden, reason);
        Assert.Equal(before, await GetAsync(_nurse, $"/api/Admission/{id}"));
        Assert.Equal(new[] { "Admission.Created" }, await _data.AuditActionsAsync("Admission", id));
        using var accepted = await PostAsync(_doctor, $"/api/Admission/{id}/{action}", body); // a doctor of the department (rule 4)
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(new[] { action == "transfer" ? "Admission.Transferred" : "Admission.ResponsibleDoctorChanged", "Admission.Created" },
            await _data.AuditActionsAsync("Admission", id));
    }

    // ---------- Input ----------

    [Theory]
    [InlineData("transfer", "departmentId", "DepartmentId")]
    [InlineData("transfer", "responsibleDoctorId", "ResponsibleDoctorId")]
    [InlineData("responsible-doctor", "responsibleDoctorId", "ResponsibleDoctorId")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.6")]
    public async Task TransferOrChangeOfDoctor_MissingField_Returns400NamingTheField_NothingChanges(string action, string missing, string field)
    {
        var otherDepartment = await _data.CreateDepartmentAsync();
        var (_, newDoctorId) = await _data.LinkedDoctorAsync(action == "transfer" ? otherDepartment : _department);
        var id = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId);
        var body = new Dictionary<string, int> { ["departmentId"] = otherDepartment, ["responsibleDoctorId"] = newDoctorId };
        var incomplete = body.Where(m => m.Key != missing).ToDictionary();
        var before = await GetAsync(_nurse, $"/api/Admission/{id}");

        using var refused = await PostAsync(_doctor, $"/api/Admission/{id}/{action}", incomplete);

        var problem = ErrorBody.AssertRevealsNothing(refused, await refused.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        var error = Assert.Single(problem.GetProperty("errors").EnumerateObject());
        Assert.Equal((field, $"The {field} field is required."), (error.Name, Assert.Single(error.Value.EnumerateArray()).GetString()));
        Assert.Equal(before, await GetAsync(_nurse, $"/api/Admission/{id}"));
        Assert.Equal(new[] { "Admission.Created" }, await _data.AuditActionsAsync("Admission", id));
        using var accepted = await PostAsync(_doctor, $"/api/Admission/{id}/{action}", body); // the same body, complete (rule 4)
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // discharged an hour ago
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-22.6")]
    [Trait("Scenario", "F-22.23")]
    public async Task Transfer_TimeWithoutAZone_Returns400_NothingChanges_WithAnOffset_IsStoredInUtc(bool discharged)
    {
        var other = await _data.CreateDepartmentAsync();
        var (_, newDoctorId) = await _data.LinkedDoctorAsync(other);
        var id = discharged
            ? await _data.DischargedStayAsync(_doctor, _patientId, _department, _doctorId)
            : await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId, DateTime.UtcNow.AddHours(-3));
        // Read as the server's local time it would lie an hour earlier, still after the admission, so nothing else refuses it.
        var transferredAt = DateTime.UtcNow.AddMinutes(-90);
        OutsideUtc.Require(transferredAt);
        string Clock(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        object WithTime(string time) => new { departmentId = other, responsibleDoctorId = newDoctorId, transferredAt = time };
        var before = await GetAsync(_nurse, $"/api/Admission/{id}");

        using var refused = await PostAsync(_doctor, $"/api/Admission/{id}/transfer", WithTime(Clock(transferredAt)));

        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.BadRequest,
            "transferredAt must include a time zone: end it with Z (UTC) or an offset such as +01:00");
        Assert.Equal(before, await GetAsync(_nurse, $"/api/Admission/{id}"));
        Assert.Equal(discharged ? new[] { "Admission.Discharged", "Admission.Created" } : new[] { "Admission.Created" },
            await _data.AuditActionsAsync("Admission", id));
        // The same moment as the clock on a wall in UTC+01:00 shows it (rules 4 and 17).
        using var accepted = await PostAsync(_doctor, $"/api/Admission/{id}/transfer", WithTime(Clock(transferredAt.AddHours(1)) + "+01:00"));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var transfer = Assert.Single(JsonDocument.Parse(await accepted.Content.ReadAsStringAsync()).RootElement.GetProperty("transfers").EnumerateArray());
        Assert.Equal(Clock(transferredAt) + "Z", transfer.GetProperty("transferredAt").GetString());
    }

    [Theory]
    [InlineData("patientId", null, "PatientId", "The PatientId field is required.")]
    [InlineData("departmentId", null, "DepartmentId", "The DepartmentId field is required.")]
    [InlineData("responsibleDoctorId", null, "ResponsibleDoctorId", "The ResponsibleDoctorId field is required.")]
    [InlineData("type", null, "Type", "The Type field is required.")]
    [InlineData("type", 99, "Type", "The field Type is invalid.")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.2")]
    public async Task Admit_MissingFieldOrUnknownType_Returns400NamingTheField_NothingStored(string member, object? value, string field, string message)
    {
        using var response = await PostAsync(_nurse, "/api/Admission", Body((member, value)));

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        var error = Assert.Single(problem.GetProperty("errors").EnumerateObject());
        Assert.Equal((field, message), (error.Name, Assert.Single(error.Value.EnumerateArray()).GetString()));
        Assert.Equal((0, 0), (await StaysInDbAsync(), await AuditedByAsync(_nurse)));
        await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId); // the same body, complete (rule 4)
        Assert.Equal(1, await AuditedByAsync(_nurse));
    }

    [Theory]
    [InlineData("admit")]
    [InlineData("discharge")]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-051")]
    [Trait("Scenario", "F-22.2")]
    [Trait("Scenario", "F-22.11")]
    public async Task AdmitOrDischarge_TimeWithoutAZone_Returns400_NothingStored(string action)
    {
        var admits = action == "admit";
        var member = admits ? "admittedAt" : "dischargedAt";
        var time = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        var path = "/api/Admission";
        if (!admits) path += $"/{await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId, DateTime.UtcNow.AddHours(-3))}/discharge";
        object WithTime(string value) => admits ? Body((member, value)) : new { dischargedAt = value };
        var before = await StaysInDbAsync();

        using var refused = await PostAsync(_doctor, path, WithTime(time));
        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.BadRequest,
            member + " must include a time zone: end it with Z (UTC) or an offset such as +01:00");
        Assert.Equal((before, 0, 0), (await StaysInDbAsync(), await StaysInDbAsync("Discharged"), await AuditedByAsync(_doctor)));

        using var accepted = await PostAsync(_doctor, path, WithTime(time + "Z")); // the same time in UTC (rule 4)
        Assert.Equal(admits ? HttpStatusCode.Created : HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(1, await AuditedByAsync(_doctor));
        Assert.Equal(time + "Z", JsonDocument.Parse(await accepted.Content.ReadAsStringAsync()).RootElement.GetProperty(member).GetString());
    }

    [Theory]
    [InlineData(0, "The Reason field is required.")]
    [InlineData(9, "The field Reason must be a string or array type with a minimum length of '10'.")]
    [InlineData(501, "The field Reason must be a string or array type with a maximum length of '500'.")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_ReasonOutsideTheLimits_Returns400_TheStayStaysDischarged(int length, string message)
    {
        var id = await _data.DischargedStayAsync(_doctor, _patientId, _department, _doctorId);

        using var refused = await PostAsync(_data.AdminUser, $"/api/Admission/{id}/correct-discharge",
            length == 0 ? new { } : new { reason = new string('r', length) });

        var problem = ErrorBody.AssertRevealsNothing(refused, await refused.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        var error = Assert.Single(problem.GetProperty("errors").EnumerateObject());
        Assert.Equal("Reason", error.Name);
        Assert.Contains(message, error.Value.EnumerateArray().Select(m => m.GetString()));
        // Control (rule 4): CorrectDischarge_ReasonAtTheLimits_* reopens the same stay with 10 and with 500 characters.
        Assert.Equal(1, await StaysInDbAsync("Discharged"));
        Assert.Equal(new[] { "Admission.Discharged", "Admission.Created" }, await _data.AuditActionsAsync("Admission", id));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(500)]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.11")]
    public async Task CorrectDischarge_ReasonAtTheLimits_ReopensTheStay_TheReasonIsOnlyInTheAudit(int length)
    {
        var id = await _data.DischargedStayAsync(_doctor, _patientId, _department, _doctorId);
        var reason = new string('r', length);

        using var reopened = await PostAsync(_data.AdminUser, $"/api/Admission/{id}/correct-discharge", new { reason });

        var body = await reopened.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        Assert.DoesNotContain(reason, body, StringComparison.Ordinal); // control: the audit entry below holds it
        Assert.Equal("Admitted", JsonDocument.Parse(body).RootElement.GetProperty("status").GetString());
        var entry = (await _data.AuditEntriesAsync("Admission", id))[0];
        Assert.Equal(("Admission.DischargeCorrected", reason), (entry.GetProperty("action").GetString(),
            JsonDocument.Parse(entry.GetProperty("details").GetString()!).RootElement.GetProperty("Reason").GetString()));
    }

    [Theory]
    [InlineData(false, 20, ' ', "DepartmentId", "The DepartmentId field is required.")]
    [InlineData(true, 0, ' ', "Reason", "The Reason field is required.")]
    [InlineData(true, 10, ' ', "Reason", "The Reason field is required.")]
    [InlineData(true, 9, 'r', "Reason", "The field Reason must be a string or array type with a minimum length of '10'.")]
    [InlineData(true, 501, 'r', "Reason", "The field Reason must be a string or array type with a maximum length of '500'.")]
    [Trait("Risk", "R-163")]
    [Trait("Risk", "R-165")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_MissingDepartmentOrReasonOutsideTheLimits_Returns400_NothingChanges(bool withDepartment, int length,
        char letter, string field, string message)
    {
        var (id, wrong) = await TransferredStayAsync();
        var before = await GetAsync(_nurse, $"/api/Admission/{id}");
        var body = new Dictionary<string, object> { ["reason"] = withDepartment ? new string(letter, length) : "Moved to the wrong department" };
        if (withDepartment) body["departmentId"] = wrong;

        using var refused = await PostAsync(_data.AdminUser, $"/api/Admission/{id}/correct-transfer", body);

        var problem = ErrorBody.AssertRevealsNothing(refused, await refused.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        var error = Assert.Single(problem.GetProperty("errors").EnumerateObject());
        Assert.Equal(field, error.Name);
        Assert.Contains(message, error.Value.EnumerateArray().Select(m => m.GetString()));
        // Control (rule 4): CorrectTransfer_ReasonAtTheLimits_* corrects the same transfer with 10 and with 500 characters.
        Assert.Equal(before, await GetAsync(_nurse, $"/api/Admission/{id}"));
        Assert.Equal(new[] { "Admission.Transferred", "Admission.Created" }, await _data.AuditActionsAsync("Admission", id));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(500)]
    [Trait("Risk", "R-162")]
    [Trait("Risk", "R-163")]
    [Trait("Scenario", "F-22.16")]
    public async Task CorrectTransfer_ReasonAtTheLimits_NobodyOnTheStaySeesItOrTheMove(int length)
    {
        var (id, wrong) = await TransferredStayAsync();
        Assert.Single(Transfers((await GetAsync(_patient, $"/api/Admission/{id}")).Body)); // shown until it is corrected (rule 4)
        var reason = new string('r', length);

        using var corrected = await PostAsync(_data.AdminUser, $"/api/Admission/{id}/correct-transfer", new { departmentId = wrong, reason });

        var body = await corrected.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        Assert.DoesNotContain(reason, body, StringComparison.Ordinal); // control: the audit entry below holds it
        Assert.Equal(_department, JsonDocument.Parse(body).RootElement.GetProperty("departmentId").GetInt32());
        Assert.Empty(Transfers(body));
        Assert.Equal((HttpStatusCode.OK, body), await GetAsync(_patient, $"/api/Admission/{id}"));
        var nurses = await GetAsync(_nurse, $"/api/Admission/{id}"); // she admitted; everything else is the same
        Assert.Equal((HttpStatusCode.OK, body), (nurses.Status, NotByMe(nurses.Body)));
        Assert.Equal((HttpStatusCode.OK, body), await GetAsync(_data.AdminUser, $"/api/Admission/{id}"));
        var entry = (await _data.AuditEntriesAsync("Admission", id))[0];
        Assert.Equal(("Admission.TransferCorrected", reason), (entry.GetProperty("action").GetString(),
            JsonDocument.Parse(entry.GetProperty("details").GetString()!).RootElement.GetProperty("Reason").GetString()));
    }

    private static JsonElement[] Transfers(string stay) => JsonDocument.Parse(stay).RootElement.GetProperty("transfers").EnumerateArray().ToArray();

    /// <summary>A stay transferred to another department, the wrong one.</summary>
    private async Task<(int Id, int WrongDepartment)> TransferredStayAsync()
    {
        var wrong = await _data.CreateDepartmentAsync();
        var id = await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId);
        await _data.TransferAsync(_doctor, id, wrong, (await _data.LinkedDoctorAsync(wrong)).DoctorId);
        return (id, wrong);
    }

    // ---------- The database's own rules ----------

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task OpenStayIndex_SecondOpenStayInsertedDirectly_IsRefused_ClosedStaysAreNot()
    {
        await InsertStayAsync("Admitted", null);
        await InsertStayAsync("Discharged", "now()"); // closed stays beside the open one
        await InsertStayAsync("Cancelled", null);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => InsertStayAsync("Admitted", null));

        Assert.Equal((PostgresErrorCodes.UniqueViolation, "IX_Admissions_PatientId_Open"), (refused.SqlState, refused.ConstraintName));
        Assert.Equal((1, 3), (await StaysInDbAsync("Admitted"), await StaysInDbAsync()));
    }

    [Theory]
    [InlineData("Discharged", "now() - interval '2 hours'", true, false, "CK_Admissions_DischargeAfterAdmission")] // the time of admission
    [InlineData("Discharged", null, true, false, "CK_Admissions_DischargedHasTime")]
    [InlineData("Admitted", "now()", true, false, "CK_Admissions_DischargedHasTime")]
    [InlineData("Admitted", null, true, true, "CK_Admissions_OneAdmitter")]
    [InlineData("Admitted", null, false, false, "CK_Admissions_OneAdmitter")]
    [Trait("Risk", "R-160")]
    [Trait("Scenario", "F-22.3")]
    public async Task StayConstraints_ImpossibleStayInsertedDirectly_IsRefused(string status, string? dischargedAt, bool byNurse, bool byDoctor,
        string constraint)
    {
        // Control (rule 4): OpenStayIndex_* inserts possible stays with the same statement.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => InsertStayAsync(status, dischargedAt, byNurse, byDoctor));

        Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (refused.SqlState, refused.ConstraintName));
        Assert.Equal(0, await StaysInDbAsync());
    }

    [Theory]
    [InlineData("responsible", "open")]
    [InlineData("responsible", "discharged")]
    [InlineData("admitting", "cancelled")]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-019")]
    [Trait("Scenario", "F-22.15")]
    public async Task DeleteDoctor_NamedOnAStay_Returns409_BothStay(string named, string state)
    {
        var colleague = await _data.LinkedDoctorAsync(_department);
        var id = named == "responsible"
            ? await _data.AdmitAsync(_nurse, _patientId, _department, _doctorId, DateTime.UtcNow.AddHours(-1))
            : await _data.AdmitAsync(_doctor, _patientId, _department, colleague.DoctorId, DateTime.UtcNow.AddHours(-1));
        if (state != "open")
            using (var closed = await PostAsync(_doctor, $"/api/Admission/{id}/{(state == "discharged" ? "discharge" : "cancel")}", new { }))
                Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        var before = await GetAsync(_nurse, $"/api/Admission/{id}");
        var stayAudit = await _data.AuditActionsAsync("Admission", id);
        using var admin = _data.Admin;

        using var deleted = await admin.DeleteAsync($"/api/Doctor/{_doctorId}");

        await ErrorBody.AssertRefusedAsync(deleted, HttpStatusCode.Conflict, "The record is referenced by other data or violates a uniqueness rule.");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_nurse, $"/api/Doctor/{_doctorId}")).Status);
        Assert.Equal((HttpStatusCode.OK, before.Body), await GetAsync(_nurse, $"/api/Admission/{id}"));
        Assert.DoesNotContain("Doctor.Deleted", await _data.AuditActionsAsync("Doctor", _doctorId));
        Assert.Equal(stayAudit, await _data.AuditActionsAsync("Admission", id));
    }

    [Fact]
    [Trait("Risk", "R-160")]
    [Trait("Risk", "R-019")]
    [Trait("Scenario", "F-22.15")]
    public async Task DeleteDoctor_FormerlyResponsibleForAStay_Returns409_TheHistoryStays()
    {
        // Named only in the stay's history: the nurse admitted and another doctor is responsible now.
        var (_, formerId) = await _data.LinkedDoctorAsync(_department);
        var id = await _data.AdmitAsync(_nurse, _patientId, _department, formerId);
        using (var changed = await PostAsync(_doctor, $"/api/Admission/{id}/responsible-doctor", new { responsibleDoctorId = _doctorId }))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(new[] { (_department, _department, formerId) }, await _data.StayChangesInDbAsync(id));
        using var admin = _data.Admin;

        using var deleted = await admin.DeleteAsync($"/api/Doctor/{formerId}");

        await ErrorBody.AssertRefusedAsync(deleted, HttpStatusCode.Conflict, "The record is referenced by other data or violates a uniqueness rule.");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(_nurse, $"/api/Doctor/{formerId}")).Status);
        Assert.DoesNotContain("Doctor.Deleted", await _data.AuditActionsAsync("Doctor", formerId));
        Assert.Equal(new[] { (_department, _department, formerId) }, await _data.StayChangesInDbAsync(id));
        // Control (rule 4): a doctor no stay names is deleted.
        var (_, unnamedId) = await _data.LinkedDoctorAsync(_department);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/Doctor/{unnamedId}")).StatusCode);
        Assert.Contains("Doctor.Deleted", await _data.AuditActionsAsync("Doctor", unnamedId));
    }

    /// <summary>The audit entries about stays that this caller made: a refusal adds none (rule 5).</summary>
    private async Task<int> AuditedByAsync(TestUser caller)
    {
        using var admin = _data.Admin;
        return (await admin.GetFromJsonAsync<JsonElement>($"/api/AuditLog?userId={caller.Subject}&entityType=Admission", TestData.Json)).GetArrayLength();
    }

    private async Task<int> StaysInDbAsync(string? status = null) =>
        (await _data.StaysInDbAsync(_patientId)).Count(s => status == null || s.Status == status);

    /// <summary>A stay admitted two hours ago, written past the API; <paramref name="dischargedAt"/> is SQL.</summary>
    private async Task InsertStayAsync(string status, string? dischargedAt, bool byNurse = true, bool byDoctor = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var insert = new NpgsqlCommand($"""
            INSERT INTO "Admissions" ("PatientId", "DepartmentId", "ResponsibleDoctorId", "Type", "Status", "AdmittedAt", "DischargedAt",
                "AdmittedByDoctorId", "AdmittedByNurseId", "CreatedAt")
            VALUES (@patient, @department, @doctor, 'Planned', @status, now() - interval '2 hours', {dischargedAt ?? "NULL"},
                @byDoctor, @byNurse, now())
            """, connection);
        insert.Parameters.AddWithValue("patient", _patientId);
        insert.Parameters.AddWithValue("department", _department);
        insert.Parameters.AddWithValue("doctor", _doctorId);
        insert.Parameters.AddWithValue("status", status);
        insert.Parameters.Add(new NpgsqlParameter<int?>("byDoctor", byDoctor ? _doctorId : null));
        insert.Parameters.Add(new NpgsqlParameter<int?>("byNurse", byNurse ? _nurseId : null));
        await insert.ExecuteNonQueryAsync();
    }
}
