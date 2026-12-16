using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// A patient account is linked to its patient record at sign-in, by email (RISK_REGISTER Q-105; BUSINESS_FLOWS F-01.9,
/// F-01.10): only with a verified email (R-094), never again after an admin removed the link (R-091), and a link that
/// cannot be saved leaves neither a link nor an audit entry (R-093). The unit tests in <c>UserServiceTests</c> cover
/// every other condition; these prove what needs the real token, transaction and audit store.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class UserAutoLinkTests : IAsyncLifetime
{
    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public UserAutoLinkTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created (the signed record's visit).
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private static HttpClient SignIn(ApiFactory factory, TestUser user, string session) =>
        factory.ClientWithAuthorization("Bearer " + TestTokenIssuer.Issue(user, sessionId: session));

    private static async Task<JsonElement> MeAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/User/me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
    }

    [Fact]
    [Trait("Risk", "R-094")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.9")]
    public async Task GetUserMe_VerifiedPatientFirstSignIn_LinksAndPersonSeesOwnPatient()
    {
        var account = TestUser.Patient() with { EmailVerified = true };
        var patientId = await _data.CreatePatientAsync(account.Email);
        using var client = SignIn(_factory, account, "session-1");

        var me = await MeAsync(client);

        Assert.Equal(patientId, me.GetProperty("patientId").GetInt32());
        using var own = await client.GetAsync($"/api/Patient/{patientId}");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(patientId, (await own.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32());
        var userId = me.GetProperty("id").GetInt32();
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToPatientAsync(patientId));
        var newest = (await _data.AuditEntriesAsync("User", userId))[0];
        Assert.Equal("User.AutoLinked", newest.GetProperty("action").GetString());
        Assert.Equal($"{{\"PatientId\":{patientId}}}", newest.GetProperty("details").GetString()); // no email (Q-075)
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    [Trait("Risk", "R-094")]
    [Trait("Scenario", "F-01.9")]
    public async Task GetUserMe_EmailVerifiedFalseOrMissing_DoesNotLink(bool? emailVerified)
    {
        // Positive control (rule 4): GetUserMe_VerifiedPatientFirstSignIn_LinksAndPersonSeesOwnPatient, same arrange.
        var account = TestUser.Patient() with { EmailVerified = emailVerified };
        var patientId = await _data.CreatePatientAsync(account.Email);
        using var client = SignIn(_factory, account, "session-1");

        var me = await MeAsync(client);

        Assert.Equal(JsonValueKind.Null, me.GetProperty("patientId").ValueKind);
        using var refused = await client.GetAsync($"/api/Patient/{patientId}");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Empty(await refused.Content.ReadAsStringAsync());
        Assert.Empty(await _data.UsersLinkedToPatientAsync(patientId));
        Assert.DoesNotContain("User.AutoLinked", await _data.AuditActionsAsync("User", me.GetProperty("id").GetInt32()));
    }

    [Fact]
    [Trait("Risk", "R-091")]
    [Trait("Scenario", "F-01.10")]
    public async Task GetUserMe_AdminRemovedLink_NewSession_StaysUnlinked()
    {
        var account = TestUser.Patient() with { EmailVerified = true };
        var patientId = await _data.CreatePatientAsync(account.Email);
        using (var first = SignIn(_factory, account, "session-1"))
            Assert.Equal(patientId, (await MeAsync(first)).GetProperty("patientId").GetInt32()); // linked at sign-in (rule 18)
        var userId = (await _data.UsersLinkedToPatientAsync(patientId)).Single();
        using (var admin = _data.Admin)
        {
            using var unlink = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { }, TestData.Json);
            Assert.Equal(HttpStatusCode.OK, unlink.StatusCode);
        }

        using var again = SignIn(_factory, account, "session-2");
        var me = await MeAsync(again);

        Assert.Equal(JsonValueKind.Null, me.GetProperty("patientId").ValueKind);
        Assert.Empty(await _data.UsersLinkedToPatientAsync(patientId));
        // Newest first: the second sign-in is recorded, with no new link after it.
        Assert.Equal(new[] { "User.Login", "User.Linked", "User.AutoLinked" },
            (await _data.AuditActionsAsync("User", userId)).Take(3).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-093")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.9")]
    public async Task GetUserMe_AutoLinkSaveFails_StaysUnlinkedWithoutAudit_LinksNextSession()
    {
        var failOnce = new FailAuditOfAutoLinkOnce();
        await using var failing = new ApiFactory(_fixture.ConnectionString,
            services => services.ConfigureDbContext<Data.ApplicationDbContext>(options => options.AddInterceptors(failOnce)));
        var account = TestUser.Patient() with { EmailVerified = true };
        var patientId = await _data.CreatePatientAsync(account.Email);

        using (var first = SignIn(failing, account, "session-1"))
            Assert.Equal(JsonValueKind.Null, (await MeAsync(first)).GetProperty("patientId").ValueKind);

        Assert.True(failOnce.Failed, "the audit entry of the link must have been attempted and failed"); // rule 18
        Assert.Empty(await _data.UsersLinkedToPatientAsync(patientId)); // the saved link was rolled back
        var userId = await _data.ProvisionAsync(account with { EmailVerified = null }); // same subject: reads the id only
        Assert.DoesNotContain("User.AutoLinked", await _data.AuditActionsAsync("User", userId));
        using var next = SignIn(_factory, account, "session-2");
        Assert.Equal(patientId, (await MeAsync(next)).GetProperty("patientId").GetInt32()); // tried again at the next sign-in
        // Positive control (rule 4): the same query finds the entry of the successful link, and only that one.
        Assert.Single(await _data.AuditActionsAsync("User", userId), action => action == "User.AutoLinked");
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-128")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-17.21")]
    public async Task GetMedicalRecord_VerifiedNurseFirstRequestOfNewSignIn_LinksAndListsTheCareTeamsRecord()
    {
        var department = await _data.CreateDepartmentAsync();
        var (doctor, _) = await _data.LinkedDoctorAsync(department);
        var patientId = await _data.CreatePatientAsync();
        var recordId = await _data.CreateSignedRecordAsync(doctor, patientId, "Auto-linked nurse diagnosis");
        var account = TestUser.Nurse() with { EmailVerified = true };
        // The admin, as HR, entered the email in another letter case (Q-146 1).
        var nurseId = await _data.CreateNurseAsync(department, account.Email!.ToUpperInvariant());
        using var client = SignIn(_factory, account, "session-1");

        using var list = await client.GetAsync($"/api/MedicalRecord?patientId={patientId}");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(new[] { recordId }, (await list.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).EnumerateArray()
            .Select(r => r.GetProperty("id").GetInt32()).ToArray());
        var userId = (await MeAsync(client)).GetProperty("id").GetInt32();
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToNurseAsync(nurseId));
        var autoLinked = (await _data.AuditEntriesAsync("User", userId)).Single(e => e.GetProperty("action").GetString() == "User.AutoLinked");
        Assert.Equal($"{{\"NurseId\":{nurseId}}}", autoLinked.GetProperty("details").GetString()); // no email (R-017)
    }

    [Theory]
    [InlineData("email not verified")]
    [InlineData("Nurse and Doctor roles")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.21")]
    public async Task GetUserMe_NurseNotEligible_DoesNotLink(string why)
    {
        // Positive control (rule 4): GetMedicalRecord_VerifiedNurseFirstRequestOfNewSignIn_LinksAndListsTheCareTeamsRecord.
        var account = why == "email not verified"
            ? TestUser.Nurse()
            : TestUser.Create("nurse", "Nurse", "Doctor") with { EmailVerified = true };
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync(), account.Email);
        using var client = SignIn(_factory, account, "session-1");

        var me = await MeAsync(client);

        Assert.Equal(JsonValueKind.Null, me.GetProperty("nurseId").ValueKind);
        Assert.Empty(await _data.UsersLinkedToNurseAsync(nurseId));
        Assert.DoesNotContain("User.AutoLinked", await _data.AuditActionsAsync("User", me.GetProperty("id").GetInt32()));
    }

    [Fact]
    [Trait("Risk", "R-126")]
    [Trait("Scenario", "F-17.22")]
    public async Task GetUserMe_AdminRemovedNurseLink_NewSession_StaysUnlinked()
    {
        var account = TestUser.Nurse() with { EmailVerified = true };
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync(), account.Email);
        using (var first = SignIn(_factory, account, "session-1"))
            Assert.Equal(nurseId, (await MeAsync(first)).GetProperty("nurseId").GetInt32()); // linked at sign-in (rule 18)
        var userId = (await _data.UsersLinkedToNurseAsync(nurseId)).Single();
        using (var admin = _data.Admin)
        {
            using var unlink = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { }, TestData.Json);
            Assert.Equal(HttpStatusCode.OK, unlink.StatusCode);
        }

        using var again = SignIn(_factory, account, "session-2");
        var me = await MeAsync(again);

        Assert.Equal(JsonValueKind.Null, me.GetProperty("nurseId").ValueKind);
        Assert.Empty(await _data.UsersLinkedToNurseAsync(nurseId));
        // Newest first: the second sign-in is recorded, with no new link after it.
        Assert.Equal(new[] { "User.Login", "User.Linked", "User.AutoLinked" },
            (await _data.AuditActionsAsync("User", userId)).Take(3).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-17.23")]
    public async Task LinkNurse_AccountEmailDiffers_Returns409WithTheFixedDetail_AndLinksNothing()
    {
        var account = TestUser.Nurse();
        var nurseId = await _data.CreateNurseAsync(null);
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;

        var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { nurseId }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [account.Email!]);
        Assert.Equal("The account's email does not match the nurse's email.", problem.GetProperty("detail").GetString());
        Assert.Empty(await _data.UsersLinkedToNurseAsync(nurseId));
        Assert.DoesNotContain("User.Linked", await _data.AuditActionsAsync("User", userId));
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.23")]
    public async Task LinkNurse_DoctorAccount_Returns409WithTheFixedDetail_AndLinksNothing()
    {
        var account = TestUser.Doctor();
        var nurseId = await _data.CreateNurseAsync(null, account.Email); // same email: only the role differs
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;

        var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { nurseId }, TestData.Json);

        // Positive control (rule 4): CareTeamAccessTests.LinkedNurse_ShowsOnTheAccount_AndTheLinkIsAudited.
        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [account.Email!]);
        Assert.Equal("Only an account with the Nurse role can be linked to a nurse.", problem.GetProperty("detail").GetString());
        Assert.Empty(await _data.UsersLinkedToNurseAsync(nurseId));
        Assert.DoesNotContain("User.Linked", await _data.AuditActionsAsync("User", userId));
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-18.6")]
    public async Task GetMedicalRecord_VerifiedDoctorFirstRequestOfNewSignIn_LinksAndListsTheDepartmentsRecord()
    {
        var department = await _data.CreateDepartmentAsync();
        var (colleague, _) = await _data.LinkedDoctorAsync(department);
        var patientId = await _data.CreatePatientAsync();
        var recordId = await _data.CreateSignedRecordAsync(colleague, patientId, "Auto-linked doctor diagnosis");
        var account = TestUser.Doctor() with { EmailVerified = true };
        // The admin, as HR, entered the email in another letter case (Q-147).
        var doctorId = await _data.CreateDoctorAsync(department, account.Email!.ToUpperInvariant());
        using var client = SignIn(_factory, account, "session-1");

        using var list = await client.GetAsync($"/api/MedicalRecord?patientId={patientId}");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(new[] { recordId }, (await list.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).EnumerateArray()
            .Select(r => r.GetProperty("id").GetInt32()).ToArray());
        var userId = (await MeAsync(client)).GetProperty("id").GetInt32();
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToDoctorAsync(doctorId));
        var autoLinked = (await _data.AuditEntriesAsync("User", userId)).Single(e => e.GetProperty("action").GetString() == "User.AutoLinked");
        Assert.Equal($"{{\"DoctorId\":{doctorId}}}", autoLinked.GetProperty("details").GetString()); // no email (R-017)
    }

    [Theory]
    [InlineData("email not verified")]
    [InlineData("Doctor and Nurse roles")]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.6")]
    public async Task GetUserMe_DoctorNotEligible_DoesNotLink(string why)
    {
        // Positive control (rule 4): GetMedicalRecord_VerifiedDoctorFirstRequestOfNewSignIn_LinksAndListsTheDepartmentsRecord.
        var account = why == "email not verified"
            ? TestUser.Doctor()
            : TestUser.Create("doctor", "Doctor", "Nurse") with { EmailVerified = true };
        var doctorId = await _data.CreateDoctorAsync(await _data.CreateDepartmentAsync(), account.Email);
        using var client = SignIn(_factory, account, "session-1");

        var me = await MeAsync(client);

        Assert.Equal(JsonValueKind.Null, me.GetProperty("doctorId").ValueKind);
        Assert.Empty(await _data.UsersLinkedToDoctorAsync(doctorId));
        Assert.DoesNotContain("User.AutoLinked", await _data.AuditActionsAsync("User", me.GetProperty("id").GetInt32()));
    }

    [Fact]
    [Trait("Risk", "R-131")]
    [Trait("Scenario", "F-18.5")]
    public async Task GetUserMe_AdminRemovedDoctorLink_NewSession_StaysUnlinked()
    {
        var account = TestUser.Doctor() with { EmailVerified = true };
        var doctorId = await _data.CreateDoctorAsync(await _data.CreateDepartmentAsync(), account.Email);
        using (var first = SignIn(_factory, account, "session-1"))
            Assert.Equal(doctorId, (await MeAsync(first)).GetProperty("doctorId").GetInt32()); // linked at sign-in (rule 18)
        var userId = (await _data.UsersLinkedToDoctorAsync(doctorId)).Single();
        using (var admin = _data.Admin)
        {
            using var unlink = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { }, TestData.Json);
            Assert.Equal(HttpStatusCode.OK, unlink.StatusCode);
        }

        using var again = SignIn(_factory, account, "session-2");
        var me = await MeAsync(again);

        Assert.Equal(JsonValueKind.Null, me.GetProperty("doctorId").ValueKind);
        Assert.Empty(await _data.UsersLinkedToDoctorAsync(doctorId));
        // Newest first: the second sign-in is recorded, with no new link after it.
        Assert.Equal(new[] { "User.Login", "User.Linked", "User.AutoLinked" },
            (await _data.AuditActionsAsync("User", userId)).Take(3).ToArray());
    }

    // Break exception: the unit test Sync_DoctorAutoLinkSaveFails_StaysUnlinkedWithoutAudit breaks the rollback of a failed doctor link (B-0399); here it is the same control over PostgreSQL, where no single line holds the rollback.
    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-18.6")]
    public async Task GetUserMe_DoctorAutoLinkAuditFails_StaysUnlinkedWithoutAudit_LinksNextSession()
    {
        var failOnce = new FailAuditOfAutoLinkOnce();
        await using var failing = new ApiFactory(_fixture.ConnectionString,
            services => services.ConfigureDbContext<Data.ApplicationDbContext>(options => options.AddInterceptors(failOnce)));
        var account = TestUser.Doctor() with { EmailVerified = true };
        var doctorId = await _data.CreateDoctorAsync(null, account.Email);

        using (var first = SignIn(failing, account, "session-1"))
            Assert.Equal(JsonValueKind.Null, (await MeAsync(first)).GetProperty("doctorId").ValueKind);

        Assert.True(failOnce.Failed, "the audit entry of the link must have been attempted and failed"); // rule 18
        Assert.Empty(await _data.UsersLinkedToDoctorAsync(doctorId)); // the saved link was rolled back
        var userId = await _data.ProvisionAsync(account with { EmailVerified = null }); // same subject: reads the id only
        Assert.DoesNotContain("User.AutoLinked", await _data.AuditActionsAsync("User", userId));
        using var next = SignIn(_factory, account, "session-2");
        Assert.Equal(doctorId, (await MeAsync(next)).GetProperty("doctorId").GetInt32()); // tried again at the next sign-in
        Assert.Single(await _data.AuditActionsAsync("User", userId), action => action == "User.AutoLinked");
    }

    [Fact]
    [Trait("Risk", "R-130")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.4")]
    public async Task LinkDoctor_AccountEmailDiffers_Returns409WithTheFixedDetail_AndLinksNothing()
    {
        var account = TestUser.Doctor();
        var doctorId = await _data.CreateDoctorAsync();
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;

        var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { doctorId }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [account.Email!]);
        Assert.Equal("The account's email does not match the doctor's email.", problem.GetProperty("detail").GetString());
        Assert.Empty(await _data.UsersLinkedToDoctorAsync(doctorId));
        Assert.DoesNotContain("User.Linked", await _data.AuditActionsAsync("User", userId));
    }

    // An account without a hospital role cannot sign in to the API at all (403 on /api/User/me): UserServiceTests covers it.
    public static TheoryData<string> OtherRoles => new() { "Nurse", "Patient", "Admin" };

    [Theory]
    [MemberData(nameof(OtherRoles))]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.4")]
    public async Task LinkDoctor_AccountOfAnotherRole_Returns409WithTheFixedDetail_AndLinksNothing(string role)
    {
        var account = role switch
        {
            "Nurse" => TestUser.Nurse(),
            "Patient" => TestUser.Patient(),
            _ => TestUser.Admin()
        };
        var doctorId = await _data.CreateDoctorAsync(null, account.Email); // same email: only the role differs
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;

        var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { doctorId }, TestData.Json);

        // Positive control (rule 4): LinkDoctor_DoctorAccountWithTheProfilesEmail_Returns200_AndIsAudited.
        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [account.Email!]);
        Assert.Equal("Only an account with the Doctor role can be linked to a doctor.", problem.GetProperty("detail").GetString());
        Assert.Empty(await _data.UsersLinkedToDoctorAsync(doctorId));
        Assert.DoesNotContain("User.Linked", await _data.AuditActionsAsync("User", userId));
    }

    [Fact]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.4")]
    public async Task LinkDoctor_DoctorAccountWithTheProfilesEmail_Returns200_AndIsAudited()
    {
        var account = TestUser.Doctor();
        var doctorId = await _data.CreateDoctorAsync(null, account.Email);
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;

        using var response = await admin.PutAsJsonAsync($"/api/User/{userId}/link", new { doctorId }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(doctorId, (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("doctorId").GetInt32());
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToDoctorAsync(doctorId));
        Assert.Equal("User.Linked", (await _data.AuditActionsAsync("User", userId))[0]);
    }

    /// <summary>
    /// Fails the save of the first <c>User.AutoLinked</c> audit entry, after the link itself was saved in the same
    /// transaction: only a rollback removes the link again.
    /// </summary>
    private sealed class FailAuditOfAutoLinkOnce : SaveChangesInterceptor
    {
        public bool Failed { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var auditsAutoLink = eventData.Context!.ChangeTracker.Entries<Domain.Entities.AuditLog>()
                .Any(e => e.State == EntityState.Added && e.Entity.Action == "User.AutoLinked");
            if (Failed || !auditsAutoLink) return ValueTask.FromResult(result);
            Failed = true;
            throw new DbUpdateException("Simulated audit store failure");
        }
    }
}
