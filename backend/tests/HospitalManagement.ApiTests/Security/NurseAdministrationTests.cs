using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// The administrator keeps the nurse profiles and assigns a nurse to another department for at most 14 days (Q-140,
/// BUSINESS_FLOWS F-17.8 … F-17.10). The service rules are unit tested (NurseServiceTests); these tests check what
/// only the API sees: the DTO attributes, the time zone of a JSON date and the answers of the whole request.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class NurseAdministrationTests
{
    private readonly ApiFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public NurseAdministrationTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    private static string Utc(DateTime at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string UniqueEmail() => $"nurse.{Guid.NewGuid():N}@hospital.test";

    private static string UniqueNumber() => "TEST-" + Guid.NewGuid().ToString("N")[..12];

    private async Task<JsonElement> NurseAsync(int nurseId)
    {
        using var admin = _data.Admin;
        return await admin.GetFromJsonAsync<JsonElement>($"/api/Nurse/{nurseId}", TestData.Json);
    }

    [Theory]
    [InlineData("departmentId", "DepartmentId")]
    [InlineData("endsAt", "EndsAt")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    public async Task Assign_WithoutDepartmentOrEnd_Returns400NamingTheField_AndAssignsNothing(string left, string field)
    {
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync());
        var otherDepartment = await _data.CreateDepartmentAsync();
        var body = new Dictionary<string, object> { ["departmentId"] = otherDepartment, ["endsAt"] = Utc(DateTime.UtcNow.AddDays(1)) };
        body.Remove(left);
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment", body, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal(new[] { field }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, (await NurseAsync(nurseId)).GetProperty("assignedDepartmentId").ValueKind);
        Assert.Equal(new[] { "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", nurseId));
    }

    [Theory]
    [InlineData("no time zone", "endsAt must include a time zone: end it with Z (UTC) or an offset such as +01:00")]
    [InlineData("in the past", "An assignment must end in the future")]
    [InlineData("15 days away", "An assignment ends at most 14 days after it starts")]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    public async Task Assign_WithAWrongEnd_Returns400WithTheReason_AndAssignsNothing(string end, string detail)
    {
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync());
        var otherDepartment = await _data.CreateDepartmentAsync();
        var endsAt = end switch
        {
            "no time zone" => DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
            "in the past" => Utc(DateTime.UtcNow.AddMinutes(-1)),
            "15 days away" => Utc(DateTime.UtcNow.AddDays(15)),
            _ => throw new ArgumentOutOfRangeException(nameof(end))
        };
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment",
            new { departmentId = otherDepartment, endsAt }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        Assert.Equal(JsonValueKind.Null, (await NurseAsync(nurseId)).GetProperty("assignedDepartmentId").ValueKind);
        Assert.Equal(new[] { "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", nurseId));
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.8")]
    [Trait("Scenario", "F-17.9")]
    [Trait("Scenario", "F-17.3")]
    public async Task Assign_Returns201AndShowsOnTheNurse_ASecondWhileItIsActiveIs409()
    {
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync());
        var first = await _data.CreateDepartmentAsync();
        var second = await _data.CreateDepartmentAsync();
        var endsAt = DateTime.UtcNow.AddDays(14).AddMinutes(-1);
        using var admin = _data.Admin;

        using var assigned = await admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment",
            new { departmentId = first, endsAt = Utc(endsAt) }, TestData.Json);
        using var again = await admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment",
            new { departmentId = second, endsAt = Utc(DateTime.UtcNow.AddDays(1)) }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);
        var assignment = await assigned.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal((nurseId, first), (assignment.GetProperty("nurseId").GetInt32(), assignment.GetProperty("departmentId").GetInt32()));
        var problem = ErrorBody.AssertRevealsNothing(again, await again.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, []);
        Assert.Equal("The nurse already has an active assignment; end it before making a new one", problem.GetProperty("detail").GetString());
        var nurse = await NurseAsync(nurseId);
        Assert.Equal(first, nurse.GetProperty("assignedDepartmentId").GetInt32());
        Assert.Equal(Utc(endsAt), Utc(nurse.GetProperty("assignmentEndsAt").GetDateTime().ToUniversalTime()));
        Assert.Equal(new[] { "Nurse.Assigned", "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", nurseId));
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.10")]
    public async Task EndAssignment_WithoutAnActiveOne_Returns404_AndAuditsNothing()
    {
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync());
        using var admin = _data.Admin;

        using var response = await admin.DeleteAsync($"/api/Nurse/{nurseId}/assignment");

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.NotFound, []);
        Assert.Equal("The nurse has no active assignment", problem.GetProperty("detail").GetString());
        Assert.Equal(new[] { "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", nurseId));
    }

    [Fact]
    [Trait("Risk", "R-128")]
    [Trait("Scenario", "F-17.25")]
    public async Task UpdateNurse_EmailWhileTheAccountIsBeingLinked_Returns409_AndTheEmailStays()
    {
        var account = TestUser.Nurse();
        var userId = await _data.ProvisionAsync(account);
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync(), account.Email);
        using var admin = _data.Admin;
        var before = await NurseAsync(nurseId);
        var body = new
        {
            firstName = "Test", lastName = "Nurse", departmentId = before.GetProperty("departmentId").GetInt32(),
            email = UniqueEmail(), employeeNumber = before.GetProperty("employeeNumber").GetString()
        };

        HttpResponseMessage response;
        await using (var linking = await RowLockHolder.LinkNurseUncommittedAsync(_fixture.ConnectionString, nurseId, userId))
        {
            var saving = admin.PutAsJsonAsync($"/api/Nurse/{nurseId}", body, TestData.Json);
            await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, linking.ProcessId, 1, TimeSpan.FromSeconds(30),
                "the email change to wait on the nurse's row");
            await linking.ReleaseAsync();
            response = await saving;
        }

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict,
            "The email of a nurse who is linked to an account cannot be changed. Remove the link first.");
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToNurseAsync(nurseId)); // rule 18: the link was saved first
        Assert.Equal(account.Email, (await NurseAsync(nurseId)).GetProperty("email").GetString());
        Assert.Equal(new[] { "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", nurseId));
        response.Dispose();
    }

    [Theory]
    [InlineData(101, "FirstName")]
    [InlineData(0, "FirstName")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.1")]
    public async Task CreateNurse_NameBlankOrOver100Characters_Returns400NamingTheField(int length, string field)
    {
        var lastName = "Limit " + Guid.NewGuid().ToString("N")[..8];
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync("/api/Nurse",
            new { firstName = new string('a', length), lastName, email = UniqueEmail(), employeeNumber = UniqueNumber() }, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal(new[] { field }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        var nurses = await admin.GetFromJsonAsync<JsonElement>("/api/Nurse", TestData.Json);
        Assert.DoesNotContain(nurses.EnumerateArray(), n => n.GetProperty("lastName").GetString() == lastName);
    }

    [Fact]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.1")]
    public async Task CreateNurse_NameOfExactly100Characters_Returns201_AndIsListed()
    {
        var firstName = new string('a', 100);
        var lastName = "Limit " + Guid.NewGuid().ToString("N")[..8];
        using var admin = _data.Admin;

        using var response = await admin.PostAsJsonAsync("/api/Nurse",
            new { firstName, lastName, email = UniqueEmail(), employeeNumber = UniqueNumber() }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var nurses = await admin.GetFromJsonAsync<JsonElement>("/api/Nurse", TestData.Json);
        var listed = Assert.Single(nurses.EnumerateArray(), n => n.GetProperty("id").GetInt32() == id);
        Assert.Equal((firstName, lastName), (listed.GetProperty("firstName").GetString(), listed.GetProperty("lastName").GetString()));
    }

    [Theory]
    [InlineData("email", null, "Email")]
    [InlineData("email", "   ", "Email")]
    [InlineData("email", "no-at-sign", "Email")]
    [InlineData("email", "321", "Email")]
    [InlineData("employeeNumber", null, "EmployeeNumber")]
    [InlineData("employeeNumber", "", "EmployeeNumber")]
    [InlineData("employeeNumber", "21", "EmployeeNumber")]
    [Trait("Risk", "R-127")]
    [Trait("Scenario", "F-17.24")]
    public async Task CreateNurse_EmailOrEmployeeNumberMissingBlankMalformedOrTooLong_Returns400NamingTheField(
        string member, string? value, string field)
    {
        var lastName = "Contact " + Guid.NewGuid().ToString("N")[..8];
        var body = new Dictionary<string, object?>
        {
            ["firstName"] = "Test", ["lastName"] = lastName, ["email"] = UniqueEmail(), ["employeeNumber"] = UniqueNumber()
        };
        // "321" and "21" stand for one character over the limit (Q-146 1: 320 and 20).
        body[member] = value switch
        {
            "321" => new string('a', 307) + "@hospital.test",
            "21" => new string('N', 21),
            _ => value
        };
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync("/api/Nurse", body, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal(new[] { field }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        var nurses = await admin.GetFromJsonAsync<JsonElement>("/api/Nurse", TestData.Json);
        Assert.DoesNotContain(nurses.EnumerateArray(), n => n.GetProperty("lastName").GetString() == lastName);
    }

    [Fact]
    [Trait("Risk", "R-127")]
    [Trait("Scenario", "F-17.24")]
    public async Task CreateNurse_EmailOf320AndNumberOf20Characters_Returns201_AndIsListedNormalised()
    {
        var local = "N" + Guid.NewGuid().ToString("N") + new string('A', 320 - 33 - "@HOSPITAL.TEST".Length);
        var email = local + "@HOSPITAL.TEST"; // exactly 320: the length limit applies to the text as sent
        var number = "T" + Guid.NewGuid().ToString("N")[..19];
        using var admin = _data.Admin;

        using var response = await admin.PostAsJsonAsync("/api/Nurse",
            new { firstName = "Test", lastName = "Limit", email, employeeNumber = number }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var listed = await NurseAsync(id);
        Assert.Equal((email.ToLowerInvariant(), number, 320, JsonValueKind.Null),
            (listed.GetProperty("email").GetString(), listed.GetProperty("employeeNumber").GetString(),
                listed.GetProperty("email").GetString()!.Length, listed.GetProperty("linkedUserName").ValueKind));
    }

    [Theory]
    [InlineData("email", "An employee with this email already exists.")]
    [InlineData("employeeNumber", "An employee with this employee number already exists.")]
    [Trait("Risk", "R-127")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-17.24")]
    public async Task CreateNurse_EmailOrNumberAlreadyUsed_Returns409WithTheFixedDetail_RevealingNothing(string member, string detail)
    {
        var email = UniqueEmail();
        var number = UniqueNumber();
        using var admin = _data.Admin;
        using var first = await admin.PostAsJsonAsync("/api/Nurse",
            new { firstName = "Test", lastName = "First", email, employeeNumber = number }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var body = new Dictionary<string, object>
        {
            ["firstName"] = "Test", ["lastName"] = "Second", ["email"] = UniqueEmail(), ["employeeNumber"] = UniqueNumber()
        };
        // The same value in another letter case and with spaces around it, for the email (Q-146 1).
        body[member] = member == "email" ? "  " + email.ToUpperInvariant() + " " : number;

        var response = await admin.PostAsJsonAsync("/api/Nurse", body, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [email, number]);
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        var nurses = await admin.GetFromJsonAsync<JsonElement>("/api/Nurse", TestData.Json);
        Assert.Single(nurses.EnumerateArray(), n => n.GetProperty("email").GetString() == email);
        Assert.Single(nurses.EnumerateArray(), n => n.GetProperty("employeeNumber").GetString() == number);
    }

    [Fact]
    [Trait("Risk", "R-129")]
    [Trait("Scenario", "F-17.3")]
    public async Task NurseList_ShowsTheLinkedAccountsUserName_OrNullBeforeTheFirstSignIn()
    {
        var (account, linkedId) = await _data.LinkedNurseAsync(null);
        var waitingId = await _data.CreateNurseAsync(null);
        using var admin = _data.Admin;

        var nurses = await admin.GetFromJsonAsync<JsonElement>("/api/Nurse", TestData.Json);

        JsonElement LinkedUserNameOf(int id) =>
            Assert.Single(nurses.EnumerateArray(), n => n.GetProperty("id").GetInt32() == id).GetProperty("linkedUserName");
        var linked = LinkedUserNameOf(linkedId);
        var waiting = LinkedUserNameOf(waitingId);
        // The linked nurse shows her account's user name; the waiting one a JSON null, not an empty text or a missing field.
        Assert.Equal<(JsonValueKind, string?, JsonValueKind)>(
            (JsonValueKind.String, account.UserName, JsonValueKind.Null),
            (linked.ValueKind, linked.GetString(), waiting.ValueKind));
    }
}
