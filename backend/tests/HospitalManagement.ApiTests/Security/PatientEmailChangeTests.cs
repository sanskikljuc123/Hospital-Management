using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// R-082 and R-008 on PUT /api/Patient/{id} (RISK_REGISTER Q-073 … Q-075, Q-079, Q-081, Q-085; BUSINESS_FLOWS F-02.7,
/// F-02.10, F-02.11): only Admin changes a patient's email; a Nurse's change is an empty 403; a linked patient's email
/// is a 409 with a fixed text until the link is removed; a link and an email change of the same patient never both win.
/// No appointments are created, so there are no notifications to remove.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class PatientEmailChangeTests
{
    // Q-079 and Q-066. Pinned on purpose: an echo of an email, a name or an id must fail (rules 2, 11).
    private const string LinkedDetail = "The email of a patient who is linked to an account cannot be changed. Remove the link first.";
    private const string Mismatch = "The account's email does not match the patient's email.";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private readonly string[] _secrets;

    public PatientEmailChangeTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
        _secrets = [fixture.ConnectionString, new Npgsql.NpgsqlConnectionStringBuilder(fixture.ConnectionString).Password!];
    }

    // ---------- F-02.10 ----------

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-069")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsNurse_ChangedEmail_Returns403WithEmptyBody_AndChangesNothing()
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var before = await PatientAsync(admin, patientId);
        var body = TestData.PatientBody(before, userName: $"Renamed {Tag()}", email: $"changed.{Tag()}@hospital.test");
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        using var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // Q-073: empty, as a role check (rule 8)
        Assert.Equal(before.GetRawText(), (await PatientAsync(admin, patientId)).GetRawText()); // the new name is not saved either
        Assert.Equal(new[] { "Patient.Created" }, await _data.AuditActionsAsync("Patient", patientId));
        // Positive control (rules 4, 18): the same body from an administrator is saved and audited.
        using var saved = await admin.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(new[] { "Patient.Updated", "Patient.Created" }, await _data.AuditActionsAsync("Patient", patientId));
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsNurse_MissingIdWithAnEmail_Returns404ProblemDetails()
    {
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        using var response = await nurse.PutAsJsonAsync($"/api/Patient/{TestData.MissingId}",
            new { userName = "Missing Patient", phone = 10000000, email = $"missing.{Tag()}@hospital.test", serviceId = await _data.ServiceIdAsync() },
            TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.NotFound, _secrets);
        Assert.Equal("Patient with ID 2147483647 not found", problem.GetProperty("detail").GetString()); // 404 before 403 (Q-073)
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-076")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsNurse_UnknownServiceAndChangedEmail_Returns400()
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var before = await PatientAsync(admin, patientId);
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        using var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(before, email: $"changed.{Tag()}@hospital.test", serviceId: TestData.MissingId), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, _secrets);
        Assert.Equal("Service with ID 2147483647 not found", problem.GetProperty("detail").GetString()); // 400 before 403 (Q-073)
        Assert.Equal(before.GetRawText(), (await PatientAsync(admin, patientId)).GetRawText());
        Assert.Equal(new[] { "Patient.Created" }, await _data.AuditActionsAsync("Patient", patientId));
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsNurse_EmailOfLinkedPatient_Returns403Empty_NotTheLink409()
    {
        var (account, patientId) = await _data.LinkedPatientAsync();
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        var before = await PatientAsync(admin, patientId);
        var body = TestData.PatientBody(before, email: $"changed.{Tag()}@hospital.test");
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        using var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // tells nothing about the link (Q-073)
        // Precondition (rule 18): the patient is linked; the same body from an administrator gets the link's 409.
        using var asAdmin = await admin.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json);
        Assert.Equal(HttpStatusCode.Conflict, asAdmin.StatusCode);
        Assert.Equal(LinkedDetail, (await asAdmin.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("detail").GetString());
        Assert.Equal(before.GetRawText(), (await PatientAsync(admin, patientId)).GetRawText());
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToPatientAsync(patientId));
        Assert.Equal(new[] { "Patient.Created" }, await _data.AuditActionsAsync("Patient", patientId));
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsAdminAndNurse_ChangedEmail_Returns200_AndStoresIt()
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var email = $"changed.{Tag()}@hospital.test";
        using var client = _factory.ClientFor(TestUser.Create("adminnurse", "Admin", "Nurse"));

        using var response = await client.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(await PatientAsync(admin, patientId), email: email), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // Q-081: holding Admin is enough
        Assert.Equal(email, (await PatientAsync(admin, patientId)).GetProperty("email").GetString());
        Assert.Equal(new[] { "Email" }, await NewestChangedFieldsAsync(patientId));
    }

    // ---------- F-02.11 ----------

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.11")]
    public async Task UpdatePatient_AsAdmin_EmailOfLinkedPatient_Returns409WithTheFixedDetail_AndChangesNothing()
    {
        var (account, patientId) = await _data.LinkedPatientAsync();
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        var before = await PatientAsync(admin, patientId);
        var newEmail = $"changed.{Tag()}@hospital.test";

        using var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(before, userName: $"Renamed {Tag()}", email: newEmail), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(LinkedDetail, problem.GetProperty("detail").GetString());
        // Positive control for this text search: UserLinkTests.AssertAlreadyLinkedAsync finds a patient id in ReadableText.
        var readable = ErrorBody.ReadableText(problem);
        Assert.All(new[] { account.Email!, account.UserName, newEmail, before.GetProperty("userName").GetString()!,
                patientId.ToString(CultureInfo.InvariantCulture) },
            value => Assert.DoesNotContain(value, readable, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before.GetRawText(), (await PatientAsync(admin, patientId)).GetRawText());
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToPatientAsync(patientId));
        Assert.Equal(new[] { "Patient.Created" }, await _data.AuditActionsAsync("Patient", patientId));
    }

    [Theory]
    [InlineData("upper")]
    [InlineData("spaces")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.11")]
    public async Task UpdatePatient_AsAdmin_LinkedPatientKeepsOwnEmailInOtherCase_Returns200_AndStaysLinked(string shape)
    {
        var (account, patientId) = await _data.LinkedPatientAsync();
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        var before = await PatientAsync(admin, patientId);
        var email = before.GetProperty("email").GetString()!;
        var newName = $"Renamed {Tag()}";
        var sent = new Dictionary<string, string> { ["upper"] = email.ToUpperInvariant(), ["spaces"] = $"  {email} " }[shape];

        using var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(before, userName: newName, email: sent), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await PatientAsync(admin, patientId);
        Assert.Equal((newName, email), (after.GetProperty("userName").GetString(), after.GetProperty("email").GetString()));
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToPatientAsync(patientId));
        Assert.Equal(new[] { "UserName" }, await NewestChangedFieldsAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.11")]
    public async Task UpdatePatient_AsAdmin_LinkedPatientToAnotherPatientsEmail_Returns409Linked_NotDuplicate()
    {
        var otherId = await _data.CreatePatientAsync();
        var (account, patientId) = await _data.LinkedPatientAsync();
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        var other = await PatientAsync(admin, otherId);
        var before = await PatientAsync(admin, patientId);

        using var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(before, email: other.GetProperty("email").GetString()), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(LinkedDetail, problem.GetProperty("detail").GetString()); // Q-079: checked before the duplicate
        Assert.Equal((before.GetRawText(), other.GetRawText()),
            ((await PatientAsync(admin, patientId)).GetRawText(), (await PatientAsync(admin, otherId)).GetRawText()));
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToPatientAsync(patientId)); // rule 5: the link stays
        Assert.Equal(new[] { "Patient.Created" }, await _data.AuditActionsAsync("Patient", patientId)); // and nothing is audited
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-082")]
    [Trait("Scenario", "F-02.11")]
    public async Task UpdatePatient_AsAdmin_EmailAfterTheLinkWasRemoved_Returns200_AndStoresIt()
    {
        var (account, patientId) = await _data.LinkedPatientAsync();
        await _data.LinkAsync(account); // no ids: the link is removed (Q-080)
        using var admin = _data.Admin;
        var email = $"changed.{Tag()}@hospital.test";

        using var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(await PatientAsync(admin, patientId), email: email), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(email, (await PatientAsync(admin, patientId)).GetProperty("email").GetString());
        Assert.Empty(await _data.UsersLinkedToPatientAsync(patientId)); // positive control: UpdatePatient_AsAdmin_EmailOfLinkedPatient_… finds the user
        Assert.Equal(new[] { "Email" }, await NewestChangedFieldsAsync(patientId));
    }

    // ---------- F-02.7 and Q-075 ----------

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-069")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-02.7")]
    public async Task UpdatePatient_AsNurse_KeepingTheEmail_ChangesNamePhoneAndService_Returns200_AndAuditListsNoEmail()
    {
        var patientId = await _data.CreatePatientAsync();
        var otherServiceId = await _data.CreateServiceAsync();
        using var admin = _data.Admin;
        var before = await PatientAsync(admin, patientId);
        var newName = $"Renamed {Tag()}";
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        using var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(before, userName: newName, phone: 40000000, serviceId: otherServiceId), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await PatientAsync(admin, patientId);
        Assert.Equal((newName, 40000000, before.GetProperty("email").GetString(), otherServiceId),
            (after.GetProperty("userName").GetString(), after.GetProperty("phone").GetInt32(),
             after.GetProperty("email").GetString(), after.GetProperty("serviceId").GetInt32()));
        Assert.Equal(new[] { "UserName", "Phone", "ServiceId" }, await NewestChangedFieldsAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-013")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsAdmin_ChangedEmail_AuditNamesTheFieldButHoldsNoAddress()
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var oldEmail = (await PatientAsync(admin, patientId)).GetProperty("email").GetString()!;
        var newEmail = $"changed.{Tag()}@hospital.test";

        using var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            TestData.PatientBody(await PatientAsync(admin, patientId), email: newEmail), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // otherwise the absence checks below prove nothing (rule 18)
        Assert.Equal(newEmail, (await PatientAsync(admin, patientId)).GetProperty("email").GetString()); // the address the audit must not hold
        Assert.Equal(new[] { "Email" }, await NewestChangedFieldsAsync(patientId)); // allowlist: only the field name (rule 4)
        var raw = string.Join("\n", (await _data.AuditEntriesAsync("Patient", patientId)).Select(e => e.GetRawText()));
        Assert.DoesNotContain(oldEmail, raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(newEmail, raw, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Q-085: a link and an email change of the same patient at the same moment ----------

    // The test connection holds the patient's row, so both requests queue in a known order (first, then second) and
    // meet the lock at the same moment it is released. Without the services' row lock both pass their check before
    // saving and both succeed; with it, the second sees the first's result. Each attempt must end in one of the two
    // allowed states, read back from what was stored (assertion rule 20).
    [Theory]
    [InlineData("link", "emailChange")]
    [InlineData("emailChange", "link")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-082")]
    [Trait("Scenario", "F-02.11")]
    public async Task LinkAndEmailChange_SamePatientAtTheSameMoment_NeverLeaveTheLinkWithAnotherEmail(string first, string second)
    {
        const int Attempts = 3;
        var outcomes = new List<(int Attempt, string Actual, string[] Allowed)>();
        using var admin = _data.Admin;

        for (var i = 0; i < Attempts; i++)
        {
            var account = TestUser.Patient();
            var patientId = await _data.CreatePatientAsync(account.Email);
            var userId = await _data.ProvisionAsync(account);
            var current = await PatientAsync(admin, patientId);
            var newEmail = $"moved.{Tag()}@hospital.test";
            var send = new Dictionary<string, Func<Task<HttpResponseMessage>>>
            {
                ["link"] = () => admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId }, TestData.Json),
                ["emailChange"] = () => admin.PutAsJsonAsync($"/api/Patient/{patientId}", TestData.PatientBody(current, email: newEmail), TestData.Json),
            };

            await using var holder = await RowLockHolder.LockPatientAsync(_fixture.ConnectionString, patientId);
            var sent = new Dictionary<string, Task<HttpResponseMessage>> { [first] = send[first]() };
            await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, holder.ProcessId, 1, Timeout, $"the {first} request to wait on the patient's row");
            sent[second] = send[second]();
            await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, holder.ProcessId, 2, Timeout, $"the {second} request to queue behind it");
            await holder.ReleaseAsync();
            using var link = await sent["link"];
            using var change = await sent["emailChange"];

            var linkedTo = string.Join(",", await _data.UsersLinkedToPatientAsync(patientId));
            var stored = (await PatientAsync(admin, patientId)).GetProperty("email").GetString();
            outcomes.Add((i,
                $"link {(int)link.StatusCode} {await DetailAsync(link)}; change {(int)change.StatusCode} {await DetailAsync(change)}; linked [{linkedTo}]; email {stored}",
                [
                    $"link 200 -; change 409 {LinkedDetail}; linked [{userId}]; email {account.Email}",
                    $"link 409 {Mismatch}; change 200 -; linked []; email {newEmail}",
                ]));
        }

        var wrong = outcomes.Where(o => !o.Allowed.Contains(o.Actual)).Select(o => $"attempt {o.Attempt}: {o.Actual}").ToList();
        Assert.Equal(Attempts, outcomes.Count);
        Assert.Empty(wrong);
    }

    private static async Task<JsonElement> PatientAsync(HttpClient admin, int id) =>
        await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{id}", TestData.Json);

    /// <summary>The ChangedFields of the newest audit entry about the patient, after checking it is the only member.</summary>
    private async Task<string[]> NewestChangedFieldsAsync(int patientId)
    {
        var newest = (await _data.AuditEntriesAsync("Patient", patientId))[0];
        Assert.Equal("Patient.Updated", newest.GetProperty("action").GetString());
        using var details = JsonDocument.Parse(newest.GetProperty("details").GetString()!);
        Assert.Equal(new[] { "ChangedFields" }, details.RootElement.EnumerateObject().Select(p => p.Name).ToArray()); // no address (Q-075)
        return details.RootElement.GetProperty("ChangedFields").EnumerateArray().Select(f => f.GetString()!).ToArray();
    }

    /// <summary>The ProblemDetails detail of an error answer, "-" for a success (part of the outcome text, not an assertion).</summary>
    private static async Task<string> DetailAsync(HttpResponseMessage response) =>
        response.Content.Headers.ContentType?.MediaType == "application/problem+json"
            ? (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("detail").GetString()!
            : "-";

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
}
