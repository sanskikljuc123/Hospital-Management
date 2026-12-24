using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>Deactivated accounts, SECURITY_TESTING §5; BUSINESS_FLOWS F-12.1.</summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class AccountStateTests
{
    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public AccountStateTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    [Theory]
    [InlineData("/api/User/me")]
    [InlineData("/api/Doctor")]
    [InlineData("/api/Appointment")]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-12.1")]
    public async Task DeactivatedUser_NextRequest_Returns403AccountDeactivated(string path)
    {
        var nurse = TestUser.Nurse();
        var userId = await _data.ProvisionAsync(nurse);
        using var admin = _data.Admin;
        (await admin.PutAsJsonAsync($"/api/User/{userId}/status", new { isActive = false }, TestData.Json))
            .EnsureSuccessStatusCode();
        using var client = _factory.ClientFor(nurse);

        var response = await client.GetAsync(path);

        var problem = await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Forbidden,
            "This account has been deactivated. Contact an administrator.");
        Assert.Equal("Account deactivated", problem.GetProperty("title").GetString());
    }

    /// <summary>
    /// The first request of a sign-in has recorded the session and waits for its patient link while an administrator
    /// deactivates the account. It must not leave the account marked as active for the requests after it.
    /// </summary>
    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-12.1")]
    public async Task AccountDeactivatedWhileARequestIsStillBeingChecked_NextRequestIsRefused()
    {
        var account = TestUser.Patient();
        var userId = await _data.ProvisionAsync(account); // email not verified: not linked yet
        var patientId = await _data.CreatePatientAsync(account.Email);
        using var admin = _data.Admin;
        using var client = _factory.ClientWithAuthorization(
            "Bearer " + TestTokenIssuer.Issue(account with { EmailVerified = true }, sessionId: "session-2"));
        await using var locked = await RowLockHolder.LockPatientAsync(_fixture.ConnectionString, patientId);

        var early = client.GetAsync("/api/User/me");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 1, TimeSpan.FromSeconds(30),
            "the first request to wait for its patient link");
        using var deactivated = await admin.PutAsJsonAsync($"/api/User/{userId}/status", new { isActive = false }, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode); // deactivated before the first request has finished (rule 18)
        await locked.ReleaseAsync();
        using var finished = await early;
        using var next = await client.GetAsync("/api/User/me");

        await ErrorBody.AssertRefusedAsync(next, HttpStatusCode.Forbidden,
            "This account has been deactivated. Contact an administrator.");
        await ErrorBody.AssertRefusedAsync(finished, HttpStatusCode.Forbidden,
            "This account has been deactivated. Contact an administrator.");
    }

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-12.1")]
    public async Task DeactivationSavedWhileTheCheckEnds_TheRequestWaitsAndIsRefused()
    {
        await using var staged = await FirstRequestWaitingForAnUnsavedDeactivationAsync();

        await staged.Deactivation.ReleaseAsync();
        using var finished = await staged.Early;
        using var next = await staged.Client.GetAsync("/api/User/me");

        await ErrorBody.AssertRefusedAsync(finished, HttpStatusCode.Forbidden,
            "This account has been deactivated. Contact an administrator.");
        await ErrorBody.AssertRefusedAsync(next, HttpStatusCode.Forbidden,
            "This account has been deactivated. Contact an administrator.");
    }

    [Fact]
    [Trait("Risk", "R-007")]
    [Trait("Scenario", "F-12.1")]
    public async Task DeactivationUndoneWhileTheCheckEnds_TheRequestIsLetIn()
    {
        await using var staged = await FirstRequestWaitingForAnUnsavedDeactivationAsync();

        await staged.Deactivation.RollbackAsync();
        using var finished = await staged.Early;

        Assert.Equal(HttpStatusCode.OK, finished.StatusCode);
        Assert.Equal(staged.UserId, (await finished.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32());
    }

    /// <summary>
    /// The first request of a sign-in has recorded the session; a deactivation is written but not committed when its
    /// check ends, and the request waits for it.
    /// </summary>
    private async Task<StagedDeactivation> FirstRequestWaitingForAnUnsavedDeactivationAsync()
    {
        var account = TestUser.Patient();
        var userId = await _data.ProvisionAsync(account);
        var patientId = await _data.CreatePatientAsync(account.Email);
        var client = _factory.ClientWithAuthorization(
            "Bearer " + TestTokenIssuer.Issue(account with { EmailVerified = true }, sessionId: "session-2"));
        await using var locked = await RowLockHolder.LockPatientAsync(_fixture.ConnectionString, patientId);

        var early = client.GetAsync("/api/User/me");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 1, TimeSpan.FromSeconds(30),
            "the first request to wait for its patient link");
        var deactivation = await RowLockHolder.DeactivateUserUncommittedAsync(_fixture.ConnectionString, userId);
        await locked.ReleaseAsync();
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, deactivation.ProcessId, 1, TimeSpan.FromSeconds(30),
            "the first request to wait for the deactivation");
        return new StagedDeactivation(userId, client, early, deactivation);
    }

    private sealed record StagedDeactivation(int UserId, HttpClient Client, Task<HttpResponseMessage> Early, RowLockHolder Deactivation)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Deactivation.DisposeAsync();
        }
    }
}
