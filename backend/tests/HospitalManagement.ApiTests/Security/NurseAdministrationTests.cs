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
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public NurseAdministrationTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    private static string Utc(DateTime at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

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

    [Theory]
    [InlineData(101, "FirstName")]
    [InlineData(0, "FirstName")]
    [Trait("Risk", "R-112")]
    [Trait("Scenario", "F-17.1")]
    public async Task CreateNurse_NameBlankOrOver100Characters_Returns400NamingTheField(int length, string field)
    {
        var lastName = "Limit " + Guid.NewGuid().ToString("N")[..8];
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync("/api/Nurse", new { firstName = new string('a', length), lastName }, TestData.Json);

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

        using var response = await admin.PostAsJsonAsync("/api/Nurse", new { firstName, lastName }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var nurses = await admin.GetFromJsonAsync<JsonElement>("/api/Nurse", TestData.Json);
        var listed = Assert.Single(nurses.EnumerateArray(), n => n.GetProperty("id").GetInt32() == id);
        Assert.Equal((firstName, lastName), (listed.GetProperty("firstName").GetString(), listed.GetProperty("lastName").GetString()));
    }
}
