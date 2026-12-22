using System.Net;
using System.Net.Http.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-155: two emergency accesses requested at the same moment by a holder who has two already. Each counts the active
/// ones and then inserts, so both could see 2; the holder's doctor or nurse row is locked first, so the second waits and sees 3
/// (Q-173, BUSINESS_FLOWS F-21.8). The holder and an administrator ending one access at once end it once (F-21.6). Real PostgreSQL, requests in parallel.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class EmergencyAccessLimitTests : IAsyncLifetime
{
    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public EmergencyAccessLimitTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Theory]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.8")]
    public async Task Grant_TwoAtOnceWhileTwoAreActive_ExactlyOneIsAccepted_ThreeStayActive(string role)
    {
        var department = await _data.CreateDepartmentAsync();
        var (holder, profileId) = role == "Doctor" ? await _data.LinkedDoctorAsync(department) : await _data.LinkedNurseAsync(department);
        var holderUserId = await _data.ProvisionAsync(holder);
        var patients = new[] { await _data.CreatePatientAsync(), await _data.CreatePatientAsync(), await _data.CreatePatientAsync(), await _data.CreatePatientAsync() };
        var (_, firstEnd) = await _data.GrantEmergencyAccessAsync(holder, patients[0]);
        await _data.GrantEmergencyAccessAsync(holder, patients[1]);
        // Counted at an instant inside every grant of this test: the first one's last microsecond (rule 3).
        var during = firstEnd.AddTicks(-TimeSpan.TicksPerMicrosecond);
        Assert.Equal(2, await _data.ActiveEmergencyGrantsInDbAsync(holderUserId, during)); // rule 18

        await using var locked = role == "Doctor"
            ? await RowLockHolder.LockDoctorAsync(_fixture.ConnectionString, profileId)
            : await RowLockHolder.LockNurseAsync(_fixture.ConnectionString, profileId);
        using var first = _factory.ClientFor(holder);
        using var second = _factory.ClientFor(holder);
        var sending = new[]
        {
            first.PostAsJsonAsync("/api/EmergencyAccess", new { patientId = patients[2], reason = "UrgentConsultation" }, TestData.Json),
            second.PostAsJsonAsync("/api/EmergencyAccess", new { patientId = patients[3], reason = "UrgentConsultation" }, TestData.Json)
        };
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30),
            $"both emergency accesses to wait on the holder's {role.ToLowerInvariant()} row, which keeps the limit of 3");
        await locked.ReleaseAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict,
            "You already have 3 active emergency accesses");
        Assert.Equal(3, await _data.ActiveEmergencyGrantsInDbAsync(holderUserId, during)); // rule 20
        var granted = 0;
        foreach (var patient in patients)
            granted += (await _data.AuditEntriesAsync("Patient", patient)).Count(e => e.GetProperty("action").GetString() == "EmergencyAccess.Granted");
        Assert.Equal(3, granted); // one audit entry per stored grant, none for the refused one (rule 5)
        foreach (var response in responses) response.Dispose();
    }

    [Fact]
    [Trait("Risk", "R-155")]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.6")]
    public async Task End_ByHolderAndAdminAtOnce_EndsItOnce_OneAuditEntry()
    {
        var (holder, _) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
        var patient = await _data.CreatePatientAsync();
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(holder, patient);

        await using var locked = await RowLockHolder.LockEmergencyAccessAsync(_fixture.ConnectionString, grantId);
        using var byHolder = _factory.ClientFor(holder);
        using var byAdmin = _factory.ClientFor(_data.AdminUser);
        var sending = new[]
        {
            byHolder.PostAsync($"/api/EmergencyAccess/{grantId}/end", null),
            byAdmin.PostAsync($"/api/EmergencyAccess/{grantId}/end", null)
        };
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30),
            "both ends to wait on the emergency access row, so the second sees it ended");
        await locked.ReleaseAsync();
        var responses = await Task.WhenAll(sending);

        Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict,
            "This emergency access has already ended");
        var ended = (await _data.AuditEntriesAsync("Patient", patient)).Count(e => e.GetProperty("action").GetString() == "EmergencyAccess.Ended");
        Assert.Equal(1, ended); // rule 20: one end stored and audited
        foreach (var response in responses) response.Dispose();
    }
}
