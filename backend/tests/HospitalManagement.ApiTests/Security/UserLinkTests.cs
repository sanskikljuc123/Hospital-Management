using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// R-008: a patient link needs the account's email to match the patient's (RISK_REGISTER Q-065 … Q-069, Q-080; BUSINESS_FLOWS
/// F-01.4, F-01.5, F-01.8). A refusal is ProblemDetails with a fixed text that names nobody (R-017), changes no link and
/// writes no audit entry (R-013). No appointments are created, so there are no notifications to remove.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class UserLinkTests
{
    // Q-066. Pinned on purpose: an echo of an email, a name or an id must fail (rules 2, 11; R-008).
    private const string Mismatch = "The account's email does not match the patient's email.";

    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private readonly string[] _secrets;

    public UserLinkTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
        // The connection string and the database password on its own (random per run, Q-047).
        _secrets = [fixture.ConnectionString, new Npgsql.NpgsqlConnectionStringBuilder(fixture.ConnectionString).Password!];
    }

    // Break exception: only the setup changed: a new doctor link needs a Doctor account with the profile's email (Q-147); the assertions are unchanged and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-017")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.8")]
    public async Task PutUserLink_PatientEmailDiffers_Returns409WithTheFixedDetail_AndChangesNothing()
    {
        // A doctor who is a patient too: only a doctor's account with the profile's email takes a doctor profile (Q-147).
        var account = TestUser.Doctor();
        var ownId = await _data.CreatePatientAsync(account.Email);
        var doctorId = await _data.CreateDoctorAsync(email: account.Email);
        await _data.LinkAsync(account, doctorId: doctorId, patientId: ownId);
        var userId = await _data.ProvisionAsync(account);
        var otherId = await _data.CreatePatientAsync(); // registered with another email
        using var admin = _data.Admin;
        var other = await GetAsync(admin, $"/api/Patient/{otherId}");
        var auditBefore = await _data.AuditActionsAsync("User", userId);

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId = otherId }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(Mismatch, problem.GetProperty("detail").GetString());
        var readable = ErrorBody.ReadableText(problem);
        // Positive control (rule 4): PutUserLink_PatientLinkedToAnotherAccount_EmailAlsoDiffers_Returns409AlreadyLinked
        // finds the patient id in the same readable text.
        Assert.All(new[] { account.Email!, account.UserName, other.GetProperty("email").GetString()!,
                TestData.FullName(other), otherId.ToString(CultureInfo.InvariantCulture) },
            value => Assert.DoesNotContain(value, readable, StringComparison.OrdinalIgnoreCase));
        var user = await GetAsync(admin, $"/api/User/{userId}");
        Assert.Equal((ownId, doctorId), (user.GetProperty("patientId").GetInt32(), user.GetProperty("doctorId").GetInt32()));
        Assert.Equal(new[] { userId }, await UsersLinkedToAsync(admin, "patientId", ownId)); // positive control for the next line
        Assert.Empty(await UsersLinkedToAsync(admin, "patientId", otherId));
        Assert.Equal(auditBefore, await _data.AuditActionsAsync("User", userId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-01.8")]
    public async Task PutUserLink_AccountWithoutEmail_Returns409WithTheSameDetail_AndLinksNothing(string? tokenEmail)
    {
        var account = TestUser.Patient() with { Email = tokenEmail };
        var userId = await _data.ProvisionAsync(account);
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        Assert.Equal(tokenEmail, (await GetAsync(admin, $"/api/User/{userId}")).GetProperty("email").GetString()); // precondition (rule 18)

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(Mismatch, problem.GetProperty("detail").GetString()); // Q-067: the same text as a mismatch
        Assert.Equal(JsonValueKind.Null, (await GetAsync(admin, $"/api/User/{userId}")).GetProperty("patientId").ValueKind);
        // Positive control for this query: PutUserLink_AccountEmailInOtherCaseWithSpaces_Returns200_AndThePersonSeesTheirPatient.
        Assert.Empty(await UsersLinkedToAsync(admin, "patientId", patientId));
        // Positive control (rule 4): PutUserLink_AccountEmailInOtherCaseWithSpaces_… finds User.Linked with the same query.
        Assert.DoesNotContain("User.Linked", await _data.AuditActionsAsync("User", userId));
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.8")]
    public async Task PutUserLink_AccountEmailInOtherCaseWithSpaces_Returns200_AndThePersonSeesTheirPatient()
    {
        var plain = TestUser.Patient();
        var patientId = await _data.CreatePatientAsync(plain.Email);
        var account = plain with { Email = $"  {plain.Email!.ToUpperInvariant()} " };
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        var auditBefore = await _data.AuditActionsAsync("User", userId);

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(patientId, (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("patientId").GetInt32());
        Assert.Equal(new[] { userId }, await UsersLinkedToAsync(admin, "patientId", patientId));
        Assert.Equal(new[] { "User.Linked" }.Concat(auditBefore).ToArray(), await _data.AuditActionsAsync("User", userId)); // newest first
        using var person = _factory.ClientFor(account);
        using var own = await person.GetAsync($"/api/Patient/{patientId}");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(patientId, (await own.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32());
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.4")]
    public async Task PutUserLink_PatientLinkedToAnotherAccountWithTheSameEmail_Returns409AlreadyLinked_AndKeepsTheOwner()
    {
        var owner = TestUser.Patient();
        await AssertAlreadyLinkedAsync(owner, TestUser.Patient() with { Email = owner.Email }); // only the already-linked rule can refuse
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-01.4")]
    public async Task PutUserLink_PatientLinkedToAnotherAccount_EmailAlsoDiffers_Returns409AlreadyLinked()
    {
        await AssertAlreadyLinkedAsync(TestUser.Patient(), TestUser.Patient()); // both rules apply; Q-066: already-linked wins
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.5")]
    public async Task PutUserLink_WrongPatientCorrected_UnlinkCorrectAndLinkAgain_ReplacesTheLink_AndAuditsEachLink()
    {
        var account = TestUser.Patient();
        var wrongId = await _data.CreatePatientAsync(account.Email); // registered by mistake with this person's email
        await _data.LinkAsync(account, patientId: wrongId);
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        using var person = _factory.ClientFor(account);
        // Q-080, step 1: remove the link. From here the person sees no patient.
        await _data.LinkAsync(account);
        using (var between = await person.GetAsync($"/api/Patient/{wrongId}"))
            Assert.Equal(HttpStatusCode.Forbidden, between.StatusCode);
        // Step 2: correct the wrong patient's email; allowed now that it is unlinked (Q-074).
        var wrong = await GetAsync(admin, $"/api/Patient/{wrongId}");
        using (var corrected = await admin.PutAsJsonAsync($"/api/Patient/{wrongId}",
                   TestData.PatientBody(wrong, email: $"corrected.{Guid.NewGuid():N}@hospital.test"), TestData.Json))
            Assert.Equal(HttpStatusCode.OK, corrected.StatusCode); // precondition (rule 18)
        // Step 3: register the right patient with the person's email.
        var rightId = await _data.CreatePatientAsync(account.Email);

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId = rightId }, TestData.Json); // step 4

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { userId }, await UsersLinkedToAsync(admin, "patientId", rightId));
        Assert.Empty(await UsersLinkedToAsync(admin, "patientId", wrongId));
        Assert.Equal(new[] { "User.Linked", "User.Linked", "User.Linked" }, // link, remove, link again: each audited
            (await _data.AuditActionsAsync("User", userId)).Where(a => a == "User.Linked").ToArray());
        using var own = await person.GetAsync($"/api/Patient/{rightId}");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        using var refused = await person.GetAsync($"/api/Patient/{wrongId}");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Empty(await refused.Content.ReadAsStringAsync());
    }

    // Break exception: only the setup changed: a new doctor link needs a Doctor account with the profile's email (Q-147); the assertions are unchanged and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.8")]
    public async Task PutUserLink_DoctorAndMismatchingPatientInOneBody_Returns409_AndNeitherLinkChanges()
    {
        // A doctor who is a patient too (Q-147). The new doctor profile carries the account's email of a later sign-in, so
        // the doctor part of the body passes and only the patient's email can refuse it.
        var account = TestUser.Doctor();
        var ownId = await _data.CreatePatientAsync(account.Email);
        var oldDoctorId = await _data.CreateDoctorAsync(email: account.Email);
        await _data.LinkAsync(account, doctorId: oldDoctorId, patientId: ownId);
        var userId = await _data.ProvisionAsync(account);
        var changed = account with { Email = $"changed.{Guid.NewGuid():N}@hospital.test" };
        using (var client = _factory.ClientWithAuthorization("Bearer " + TestTokenIssuer.Issue(changed, sessionId: "session-2")))
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/User/me")).StatusCode);
        var newDoctorId = await _data.CreateDoctorAsync(email: changed.Email);
        var otherId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var auditBefore = await _data.AuditActionsAsync("User", userId);

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link",
            new { doctorId = newDoctorId, patientId = otherId }, TestData.Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Mismatch, (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("detail").GetString());
        Assert.Equal(new[] { userId }, await UsersLinkedToAsync(admin, "doctorId", oldDoctorId)); // positive controls (rule 4)
        Assert.Equal(new[] { userId }, await UsersLinkedToAsync(admin, "patientId", ownId));
        Assert.Empty(await UsersLinkedToAsync(admin, "doctorId", newDoctorId));
        Assert.Empty(await UsersLinkedToAsync(admin, "patientId", otherId));
        Assert.Equal(auditBefore, await _data.AuditActionsAsync("User", userId));
    }

    [Fact]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.8")]
    public async Task PutUserLink_SameLinkAfterTheAccountEmailChanged_Returns409_AndKeepsTheLink()
    {
        var account = TestUser.Patient();
        var patientId = await _data.CreatePatientAsync(account.Email);
        await _data.LinkAsync(account, patientId: patientId);
        var userId = await _data.ProvisionAsync(account);
        // The person signs in again (a new session, so the profile is synced, not served from the cache) with another email.
        var changed = account with { Email = $"changed.{Guid.NewGuid():N}@hospital.test" };
        using (var client = _factory.ClientWithAuthorization("Bearer " + TestTokenIssuer.Issue(changed, sessionId: "session-2")))
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/User/me")).StatusCode);
        using var admin = _data.Admin;
        var before = await GetAsync(admin, $"/api/User/{userId}");
        Assert.Equal((changed.Email, patientId), (before.GetProperty("email").GetString(), before.GetProperty("patientId").GetInt32())); // rule 18
        var auditBefore = await _data.AuditActionsAsync("User", userId);

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId }, TestData.Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(Mismatch, (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("detail").GetString());
        Assert.Equal(new[] { userId }, await UsersLinkedToAsync(admin, "patientId", patientId)); // Q-069: the existing link stays
        Assert.Equal(auditBefore, await _data.AuditActionsAsync("User", userId));
    }

    [Fact]
    [Trait("Risk", "R-076")]
    [Trait("Risk", "R-008")]
    [Trait("Risk", "R-017")]
    public async Task PutUserLink_UnknownPatient_Returns400_EvenForAnAccountWithoutEmail()
    {
        var account = TestUser.Patient() with { Email = null };
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        var auditBefore = await _data.AuditActionsAsync("User", userId);

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId = TestData.MissingId }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, _secrets);
        Assert.Equal("Patient with ID 2147483647 not found", problem.GetProperty("detail").GetString()); // checked before the email (Q-066)
        Assert.Equal(JsonValueKind.Null, (await GetAsync(admin, $"/api/User/{userId}")).GetProperty("patientId").ValueKind);
        Assert.Equal(auditBefore, await _data.AuditActionsAsync("User", userId)); // rule 5: no User.Linked entry
    }

    private async Task AssertAlreadyLinkedAsync(TestUser owner, TestUser other)
    {
        var patientId = await _data.CreatePatientAsync(owner.Email);
        await _data.LinkAsync(owner, patientId: patientId);
        var ownerId = await _data.ProvisionAsync(owner);
        var otherId = await _data.ProvisionAsync(other);
        using var admin = _data.Admin;
        var auditBefore = await _data.AuditActionsAsync("User", otherId);

        using var response = await admin.PutAsJsonAsync($"/api/User/{otherId}/link", new { patientId }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal($"Patient with ID {patientId} is already linked to another user", problem.GetProperty("detail").GetString());
        // Positive control for the text check of PutUserLink_PatientEmailDiffers_…: the id is found where it is meant to be.
        Assert.Contains(patientId.ToString(CultureInfo.InvariantCulture), ErrorBody.ReadableText(problem), StringComparison.Ordinal);
        Assert.Equal(new[] { ownerId }, await UsersLinkedToAsync(admin, "patientId", patientId));
        Assert.Equal(auditBefore, await _data.AuditActionsAsync("User", otherId));
    }

    // ---------- The caller's own departments (Q-204) ----------

    [Fact]
    [Trait("Risk", "R-157")]
    [Trait("Scenario", "F-22.19")]
    public async Task Me_DepartmentIds_FollowTheAssignment_OthersHaveNone()
    {
        var (own, assigned) = (await _data.CreateDepartmentAsync(), await _data.CreateDepartmentAsync());
        var (nurse, nurseId) = await _data.LinkedNurseAsync(own);
        var (doctor, _) = await _data.LinkedDoctorAsync(own);
        var (patient, _) = await _data.LinkedPatientAsync();
        using var admin = _data.Admin;
        Assert.Equal(new[] { own }, await MyDepartmentsAsync(nurse));

        using var assignment = await admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment",
            new { departmentId = assigned, endsAt = DateTime.UtcNow.AddDays(1) }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, assignment.StatusCode);
        Assert.Equal(new[] { own, assigned }, await MyDepartmentsAsync(nurse));
        using var ended = await admin.DeleteAsync($"/api/Nurse/{nurseId}/assignment");
        Assert.True(ended.IsSuccessStatusCode, $"the assignment must end, got {(int)ended.StatusCode}");

        Assert.Equal(new[] { own }, await MyDepartmentsAsync(nurse));
        Assert.Equal(new[] { own }, await MyDepartmentsAsync(doctor));
        Assert.Empty(await MyDepartmentsAsync(patient));
        Assert.Empty(await MyDepartmentsAsync(_data.AdminUser));
    }

    [Fact]
    [Trait("Risk", "R-162")]
    [Trait("Scenario", "F-22.19")]
    public async Task UserAnswers_HaveExactlyTheAllowedFields_DepartmentsOnlyInTheCallersOwn()
    {
        string[] allowed = ["createdAt", "doctorId", "email", "firstName", "id", "isActive", "keycloakId", "lastLoginAt", "lastName", "nurseId",
            "patientId", "role", "userName"];
        var (nurse, nurseId) = await _data.LinkedNurseAsync(await _data.CreateDepartmentAsync());
        var id = await _data.ProvisionAsync(nurse);
        using var admin = _data.Admin;
        using var own = _factory.ClientFor(nurse);
        using var status = await admin.PutAsJsonAsync($"/api/User/{id}/status", new { isActive = true }, TestData.Json);
        using var link = await admin.PutAsJsonAsync($"/api/User/{id}/link", new { nurseId }, TestData.Json);

        Assert.Equal(allowed, FieldsOf(await GetAsync(admin, $"/api/User/{id}")));
        Assert.Equal(allowed, FieldsOf((await GetAsync(admin, "/api/User")).EnumerateArray().Single(u => u.GetProperty("id").GetInt32() == id)));
        Assert.Equal(allowed.Append("futureAppointments").Order(StringComparer.Ordinal), // for the administrator who deactivates (R-055)
            FieldsOf(JsonDocument.Parse(await status.Content.ReadAsStringAsync()).RootElement));
        Assert.Equal(allowed, FieldsOf(JsonDocument.Parse(await link.Content.ReadAsStringAsync()).RootElement));
        Assert.Equal(allowed.Append("departmentIds").Order(StringComparer.Ordinal), FieldsOf(await GetAsync(own, "/api/User/me"))); // rule 4
    }

    private static string[] FieldsOf(JsonElement user) =>
        user.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private async Task<int[]> MyDepartmentsAsync(TestUser user)
    {
        using var client = _factory.ClientFor(user);
        return (await GetAsync(client, "/api/User/me")).GetProperty("departmentIds").EnumerateArray().Select(d => d.GetInt32()).ToArray();
    }

    private static async Task<JsonElement> GetAsync(HttpClient admin, string path) =>
        await admin.GetFromJsonAsync<JsonElement>(path, TestData.Json);

    /// <summary>Ids of the users whose doctorId or patientId is the given record: filtered on this test's own record (§8 rule 3).</summary>
    private static async Task<int[]> UsersLinkedToAsync(HttpClient admin, string property, int recordId) =>
        (await GetAsync(admin, "/api/User")).EnumerateArray()
            .Where(u => u.GetProperty(property).ValueKind == JsonValueKind.Number && u.GetProperty(property).GetInt32() == recordId)
            .Select(u => u.GetProperty("id").GetInt32()).ToArray();
}
