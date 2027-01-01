using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// The email of a doctor or nurse profile changes while an account is being linked to it. The profile's row is locked first, so
/// whichever comes second sees the first, and no account ends linked to a profile with another email (R-128, R-134; BUSINESS_FLOWS
/// F-17.21, F-17.23, F-18.3, F-18.4, F-18.6). The change that comes first is held uncommitted by the test on real PostgreSQL.
/// A nurse's email change during a link is tested in NurseAdministrationTests.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class StaffLinkRaceTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public StaffLinkRaceTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    private static string NewEmail() => $"moved.{Guid.NewGuid():N}@hospital.test";

    private async Task<int> ProfileAsync(string role, string? email)
    {
        var department = await _data.CreateDepartmentAsync();
        return role == "Doctor" ? await _data.CreateDoctorAsync(department, email) : await _data.CreateNurseAsync(department, email);
    }

    private Task<RowLockHolder> ChangeEmailAsync(string role, int profileId) => role == "Doctor"
        ? RowLockHolder.ChangeDoctorEmailUncommittedAsync(_fixture.ConnectionString, profileId, NewEmail())
        : RowLockHolder.ChangeNurseEmailUncommittedAsync(_fixture.ConnectionString, profileId, NewEmail());

    private Task<int[]> LinkedUsersAsync(string role, int profileId) =>
        role == "Doctor" ? _data.UsersLinkedToDoctorAsync(profileId) : _data.UsersLinkedToNurseAsync(profileId);

    [Theory]
    [InlineData("Doctor", "doctorId")]
    [InlineData("Nurse", "nurseId")]
    [Trait("Risk", "R-128")]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-17.21")]
    [Trait("Scenario", "F-18.6")]
    public async Task GetUserMe_FirstSignInWhileTheProfilesEmailChanges_DoesNotLink(string role, string field)
    {
        // Positive controls (rule 4): UserAutoLinkTests, the first sign-in of a verified nurse and of a verified doctor.
        var account = TestUser.Create(role.ToLowerInvariant(), role) with { EmailVerified = true };
        var profileId = await ProfileAsync(role, account.Email);
        using var client = _factory.ClientFor(account);

        await using var change = await ChangeEmailAsync(role, profileId);
        var signingIn = client.GetAsync("/api/User/me");
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, change.ProcessId, 1, Timeout, "the sign-in to wait on the profile's row");
        await change.ReleaseAsync();
        using var response = await signingIn;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(JsonValueKind.Null, me.GetProperty(field).ValueKind);
        Assert.Empty(await LinkedUsersAsync(role, profileId)); // rule 20
        Assert.DoesNotContain("User.AutoLinked", await _data.AuditActionsAsync("User", me.GetProperty("id").GetInt32()));
    }

    [Theory]
    [InlineData("Doctor", "The account's email does not match the doctor's email.")]
    [InlineData("Nurse", "The account's email does not match the nurse's email.")]
    [Trait("Risk", "R-128")]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-17.23")]
    [Trait("Scenario", "F-18.4")]
    public async Task PutUserLink_WhileTheProfilesEmailChanges_Returns409_AndLinksNothing(string role, string mismatch)
    {
        // The email is not verified, so the sign-in itself does not link.
        var account = TestUser.Create(role.ToLowerInvariant(), role);
        var userId = await _data.ProvisionAsync(account);
        var profileId = await ProfileAsync(role, account.Email);
        object body = role == "Doctor" ? new { doctorId = profileId } : new { nurseId = profileId };
        using var admin = _data.Admin;

        await using var change = await ChangeEmailAsync(role, profileId);
        var linking = admin.PutAsJsonAsync($"/api/User/{userId}/link", body, TestData.Json);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, change.ProcessId, 1, Timeout, "the link to wait on the profile's row");
        await change.ReleaseAsync();
        using var response = await linking;

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, mismatch);
        Assert.Empty(await LinkedUsersAsync(role, profileId)); // rule 20
        Assert.DoesNotContain("User.Linked", await _data.AuditActionsAsync("User", userId));
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.3")]
    public async Task UpdateDoctor_EmailWhileTheAccountIsBeingLinked_Returns409_AndTheEmailStays()
    {
        var account = TestUser.Doctor();
        var userId = await _data.ProvisionAsync(account);
        var doctorId = await ProfileAsync("Doctor", account.Email);
        using var admin = _data.Admin;
        var before = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);
        var auditBefore = await _data.AuditActionsAsync("Doctor", doctorId);
        var body = new
        {
            firstName = before.GetProperty("firstName").GetString(), lastName = before.GetProperty("lastName").GetString(),
            birthday = before.GetProperty("birthday").GetString(), address = before.GetProperty("address").GetString(),
            departmentId = before.GetProperty("departmentId").GetInt32(), serviceIds = Array.Empty<int>(),
            email = NewEmail(), employeeNumber = before.GetProperty("employeeNumber").GetString()
        };

        await using var link = await RowLockHolder.LinkDoctorUncommittedAsync(_fixture.ConnectionString, doctorId, userId);
        var saving = admin.PutAsJsonAsync($"/api/Doctor/{doctorId}", body, TestData.Json);
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, link.ProcessId, 1, Timeout, "the email change to wait on the doctor's row");
        await link.ReleaseAsync();
        using var response = await saving;

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict,
            "The email of a doctor who is linked to an account cannot be changed. Remove the link first.");
        Assert.Equal(new[] { userId }, await LinkedUsersAsync("Doctor", doctorId)); // rule 18: the link was saved first
        var after = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);
        Assert.Equal(account.Email, after.GetProperty("email").GetString());
        Assert.Equal(auditBefore, await _data.AuditActionsAsync("Doctor", doctorId));
    }
}
