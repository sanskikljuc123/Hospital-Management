using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Data;
using Domain.Entities;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-164: one sign-in is recorded once, also when its first requests arrive together, and never lost when its audit entry
/// cannot be saved (Q-189). A held row lock makes the requests overlap in every run.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class SignInAuditTests
{
    private const int Parallel = 3;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public SignInAuditTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.12")]
    public async Task GetUserMe_ParallelFirstRequestsOfANewSession_RecordOneLogin()
    {
        var account = TestUser.Nurse();
        var userId = await _data.ProvisionAsync(account); // signs in with session-1
        Assert.Equal(new[] { "session-1" }, await LoginSessionsAsync(account)); // positive control (rule 4)
        await using var locked = await RowLockHolder.LockUserAsync(_fixture.ConnectionString, userId);

        var sending = SendFirstRequests(account, "session-2", "session-2", "session-2");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, Parallel, Timeout,
            "every first request of the new session to wait on the user's row");
        await locked.ReleaseAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(AllOk(Parallel), responses.Select(r => r.StatusCode).ToArray());
        Assert.Equal(new[] { "session-1", "session-2" }, await LoginSessionsAsync(account));
        Assert.Equal("session-2", await LastSessionAsync(account));
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Risk", "R-093")]
    [Trait("Scenario", "F-01.12")]
    [Trait("Scenario", "F-01.9")]
    public async Task GetUserMe_ParallelFirstRequestsOfANewSession_EveryAnswerShowsThePatientLink()
    {
        var account = TestUser.Patient();
        var userId = await _data.ProvisionAsync(account); // email not verified: not linked yet
        var patientId = await _data.CreatePatientAsync(account.Email);
        Assert.Empty(await _data.UsersLinkedToPatientAsync(patientId)); // rule 18
        await using var lockedUser = await RowLockHolder.LockUserAsync(_fixture.ConnectionString, userId);
        await using var lockedPatient = await RowLockHolder.LockPatientAsync(_fixture.ConnectionString, patientId);

        var sending = SendFirstRequests(account with { EmailVerified = true }, "session-2", "session-2", "session-2");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, lockedUser.ProcessId, Parallel, Timeout,
            "every first request to wait on the user's row");
        await lockedUser.ReleaseAsync();
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, lockedPatient.ProcessId, Parallel, Timeout,
            "every first request to wait for the patient link before it answers");
        await lockedPatient.ReleaseAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(AllOk(Parallel), responses.Select(r => r.StatusCode).ToArray());
        Assert.Equal(Enumerable.Repeat((int?)patientId, Parallel).ToArray(), await Task.WhenAll(responses.Select(PatientIdOfAsync)));
        Assert.Equal(new[] { "User.Provisioned", "User.Login", "User.Login", "User.AutoLinked" }, await ActionsAsync(account));
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.12")]
    public async Task GetUserMe_LoginAuditFailsForAKnownAccount_NextRequestRecordsTheLogin()
    {
        var account = TestUser.Nurse();
        await _data.ProvisionAsync(account);
        var failOnce = new FailAuditOnce("User.Login");
        await using var failing = HostWith(failOnce);
        using var client = SignIn(failing, account, "session-2");

        using var first = await client.GetAsync("/api/User/me");
        Assert.True(failOnce.Failed, "the login entry must have been attempted and failed"); // rule 18
        // Not let in, and the session not saved without its entry. 409, not the 500 of ARCHITECTURE, is how the API answers
        // every failed save today (DbUpdateExceptionHandler); not part of R-164.
        Assert.Equal((HttpStatusCode.Conflict, "session-1"), (first.StatusCode, await LastSessionAsync(account)));
        using var second = await client.GetAsync("/api/User/me");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(new[] { "session-1", "session-2" }, await LoginSessionsAsync(account));
    }

    [Theory]
    [InlineData("User.Provisioned")]
    [InlineData("User.Login")]
    [Trait("Risk", "R-164")]
    [Trait("Risk", "R-013")]
    [Trait("Scenario", "F-01.12")]
    [Trait("Scenario", "F-01.1")]
    public async Task GetUserMe_AuditFailsForANewAccount_NextRequestRecordsProfileAndLogin(string failingAction)
    {
        var account = TestUser.Nurse();
        var failOnce = new FailAuditOnce(failingAction);
        await using var failing = HostWith(failOnce);
        using var client = SignIn(failing, account, "session-1");

        using var first = await client.GetAsync("/api/User/me");
        Assert.True(failOnce.Failed, $"the {failingAction} entry must have been attempted and failed"); // rule 18
        Assert.Equal((HttpStatusCode.Conflict, 0), (first.StatusCode, await ProfilesAsync(account)));
        using var second = await client.GetAsync("/api/User/me");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(new[] { "User.Provisioned", "User.Login" }, await ActionsAsync(account));
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Scenario", "F-01.12")]
    [Trait("Scenario", "F-01.1")]
    public async Task GetUserMe_ParallelFirstRequestsOfANewAccount_RecordOneProfileAndOneLogin()
    {
        var account = TestUser.Nurse();
        await using var uncommitted = await RowLockHolder.InsertUserUncommittedAsync(_fixture.ConnectionString, account.Subject);

        var sending = SendFirstRequests(account, "session-1", "session-1", "session-1");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, uncommitted.ProcessId, Parallel, Timeout,
            "every first request to wait to create the profile");
        await uncommitted.RollbackAsync(); // one request creates the profile, the others lose the insert
        var responses = await Task.WhenAll(sending);

        Assert.Equal(AllOk(Parallel), responses.Select(r => r.StatusCode).ToArray());
        Assert.Equal(new[] { "User.Provisioned", "User.Login" }, await ActionsAsync(account));
        Assert.Equal(1, await ProfilesAsync(account));
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Scenario", "F-01.12")]
    public async Task GetUserMe_NewAccountOnTwoDevicesAtOnce_RecordsBothSignIns()
    {
        var account = TestUser.Nurse();
        await using var uncommitted = await RowLockHolder.InsertUserUncommittedAsync(_fixture.ConnectionString, account.Subject);

        var sending = SendFirstRequests(account, "session-1", "session-2");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, uncommitted.ProcessId, 2, Timeout,
            "the first request of each device to wait to create the profile");
        await uncommitted.RollbackAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(AllOk(2), responses.Select(r => r.StatusCode).ToArray());
        // Either device may create the profile, so the order of the two entries is not fixed.
        Assert.Equal(new[] { "session-1", "session-2" }, (await LoginSessionsAsync(account)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "User.Provisioned", "User.Login", "User.Login" }, await ActionsAsync(account));
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-01.12")]
    [Trait("Scenario", "F-12.1")]
    public async Task GetUserMe_AccountDeactivatedWhileTheRequestWaits_IsRefusedAndNotRecorded()
    {
        var account = TestUser.Nurse();
        var userId = await _data.ProvisionAsync(account);
        using var admin = _data.Admin;
        using var warmUp = await admin.GetAsync("/api/User/me"); // the admin's own sign-in must not be what waits below
        Assert.Equal(HttpStatusCode.OK, warmUp.StatusCode);
        await using var locked = await RowLockHolder.LockUserAsync(_fixture.ConnectionString, userId);

        var deactivating = admin.PutAsJsonAsync($"/api/User/{userId}/status", new { isActive = false }, TestData.Json);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 1, Timeout,
            "the deactivation to wait on the user's row");
        var signingIn = SendFirstRequests(account, "session-2")[0];
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, Timeout,
            "the first request to queue behind the deactivation");
        await locked.ReleaseAsync();
        using var deactivated = await deactivating;
        using var refused = await signingIn;

        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Forbidden,
            "This account has been deactivated. Contact an administrator.");
        Assert.Equal(new[] { "session-1" }, await LoginSessionsAsync(account));
        Assert.Equal("session-1", await LastSessionAsync(account));
    }

    [Fact]
    [Trait("Risk", "R-164")]
    [Trait("Risk", "R-093")]
    [Trait("Scenario", "F-01.12")]
    public async Task GetUserMe_WhileAnAdminLinksTheAccount_BothFinish_AndTheLoginIsRecordedOnce()
    {
        var account = TestUser.Patient();
        var userId = await _data.ProvisionAsync(account);
        var patientId = await _data.CreatePatientAsync(account.Email);
        using var admin = _data.Admin;
        await using var locked = await RowLockHolder.LockPatientAsync(_fixture.ConnectionString, patientId);

        var linking = admin.PutAsJsonAsync($"/api/User/{userId}/link", new { patientId }, TestData.Json);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 1, Timeout,
            "the admin's link to wait on the patient's row");
        var signingIn = SendFirstRequests(account with { EmailVerified = true }, "session-2")[0];
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, Timeout,
            "the sign-in to queue behind the admin's link");
        await locked.ReleaseAsync();
        using var link = await linking;
        using var me = await signingIn;

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (link.StatusCode, me.StatusCode));
        Assert.Equal((int?)patientId, await PatientIdOfAsync(me));
        Assert.Equal(new[] { "session-1", "session-2" }, await LoginSessionsAsync(account));
        // Linked by the admin, not a second time by the sign-in.
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToPatientAsync(patientId));
        Assert.Equal(new[] { "User.Provisioned", "User.Login", "User.Login" }, await ActionsAsync(account));
    }

    // ---------- Helpers ----------

    private static HttpClient SignIn(ApiFactory factory, TestUser user, string session) =>
        factory.ClientWithAuthorization("Bearer " + TestTokenIssuer.Issue(user, sessionId: session));

    /// <summary>One request per session id given, all sent at once, each from a client of its own.</summary>
    private Task<HttpResponseMessage>[] SendFirstRequests(TestUser user, params string[] sessions) =>
        sessions.Select(session => SignIn(_factory, user, session).GetAsync("/api/User/me")).ToArray();

    private ApiFactory HostWith(IInterceptor interceptor) => new(_fixture.ConnectionString,
        services => services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(interceptor)));

    private static HttpStatusCode[] AllOk(int count) => Enumerable.Repeat(HttpStatusCode.OK, count).ToArray();

    private async Task<T> QueryAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = _factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    /// <summary>The actions this account itself is recorded for, oldest first.</summary>
    private Task<string[]> ActionsAsync(TestUser user) => QueryAsync(db =>
        db.AuditLogs.AsNoTracking().Where(a => a.UserId == user.Subject).OrderBy(a => a.Id).Select(a => a.Action).ToArrayAsync());

    private async Task<string?[]> LoginSessionsAsync(TestUser user)
    {
        var details = await QueryAsync(db => db.AuditLogs.AsNoTracking()
            .Where(a => a.UserId == user.Subject && a.Action == "User.Login").OrderBy(a => a.Id).Select(a => a.Details).ToArrayAsync());
        return details.Select(d => JsonSerializer.Deserialize<JsonElement>(d!).GetProperty("SessionId").GetString()).ToArray();
    }

    private Task<string?> LastSessionAsync(TestUser user) => QueryAsync(db =>
        db.Users.AsNoTracking().Where(u => u.KeycloakId == user.Subject).Select(u => u.LastSessionId).SingleAsync());

    private Task<int> ProfilesAsync(TestUser user) => QueryAsync(db => db.Users.CountAsync(u => u.KeycloakId == user.Subject));

    private static async Task<int?> PatientIdOfAsync(HttpResponseMessage me)
    {
        var id = (await me.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("patientId");
        return id.ValueKind == JsonValueKind.Number ? id.GetInt32() : null;
    }

    /// <summary>Fails the first save of one audit action, with the exception type a lost profile insert has too.</summary>
    private sealed class FailAuditOnce(string action) : SaveChangesInterceptor
    {
        public bool Failed { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var writesIt = eventData.Context!.ChangeTracker.Entries<AuditLog>()
                .Any(e => e.State == EntityState.Added && e.Entity.Action == action);
            if (Failed || !writesIt) return ValueTask.FromResult(result);
            Failed = true;
            throw new DbUpdateException("Simulated audit store failure");
        }
    }
}
