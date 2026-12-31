using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// Two administrators change a nurse's temporary assignment at the same moment: the nurse's row lock lets one of them
/// win, and the other one sees what the first saved (R-109, BUSINESS_FLOWS F-17.9, F-17.10).
/// </summary>
[Collection(ApiCollection.Name)]
public class ConcurrentNurseAssignmentTests
{
    private readonly ApiFixture _fixture;
    private readonly TestData _data;

    public ConcurrentNurseAssignmentTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _data = new TestData(fixture.Factory);
    }

    private static object Assignment(int departmentId) => new
    {
        departmentId,
        endsAt = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
    };

    /// <summary>Sends both requests while the nurse's row is locked, so both have started before either can finish.</summary>
    private async Task<HttpResponseMessage[]> AtOnceAsync(int nurseId, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        await using var locked = await RowLockHolder.LockNurseAsync(_fixture.ConnectionString, nurseId);
        var sending = new[] { first(), second() };
        await RowLocks.WaitUntilWaitingAsync(_fixture.ConnectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30),
            "both requests to wait on the nurse's row");
        await locked.ReleaseAsync();
        return await Task.WhenAll(sending);
    }

    private static async Task<int?> AssignedDepartmentAsync(HttpClient admin, int nurseId)
    {
        var assigned = (await admin.GetFromJsonAsync<JsonElement>($"/api/Nurse/{nurseId}", TestData.Json)).GetProperty("assignedDepartmentId");
        return assigned.ValueKind == JsonValueKind.Null ? null : assigned.GetInt32();
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.9")]
    public async Task Assign_TwoAtOnce_OneIsSaved_TheOtherGets409()
    {
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync());
        var departments = new[] { await _data.CreateDepartmentAsync(), await _data.CreateDepartmentAsync() };
        using var admin = _data.Admin;
        Assert.Null(await AssignedDepartmentAsync(admin, nurseId)); // rule 18

        var responses = await AtOnceAsync(nurseId,
            () => admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment", Assignment(departments[0]), TestData.Json),
            () => admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment", Assignment(departments[1]), TestData.Json));

        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict,
            "The nurse already has an active assignment; end it before making a new one");
        var winner = departments.Where((_, i) => responses[i].StatusCode == HttpStatusCode.Created).Single();
        Assert.Equal(winner, await AssignedDepartmentAsync(admin, nurseId)); // rule 20
        Assert.Equal(new[] { "Nurse.Assigned", "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", nurseId));
        foreach (var r in responses) r.Dispose();
    }

    [Fact]
    [Trait("Risk", "R-109")]
    [Trait("Scenario", "F-17.10")]
    public async Task EndAssignment_TwoAtOnce_OneEndsIt_TheOtherGets404_AndOneEndIsAudited()
    {
        var nurseId = await _data.CreateNurseAsync(await _data.CreateDepartmentAsync());
        var department = await _data.CreateDepartmentAsync();
        using var admin = _data.Admin;
        using var assigned = await admin.PostAsJsonAsync($"/api/Nurse/{nurseId}/assignment", Assignment(department), TestData.Json);
        Assert.Equal(department, await AssignedDepartmentAsync(admin, nurseId)); // rule 18

        var responses = await AtOnceAsync(nurseId,
            () => admin.DeleteAsync($"/api/Nurse/{nurseId}/assignment"),
            () => admin.DeleteAsync($"/api/Nurse/{nurseId}/assignment"));

        Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.NotFound), HttpStatusCode.NotFound,
            "The nurse has no active assignment");
        Assert.Null(await AssignedDepartmentAsync(admin, nurseId)); // rule 20
        Assert.Equal(new[] { "Nurse.AssignmentEnded", "Nurse.Assigned", "Nurse.Created" }, await _data.AuditActionsAsync("Nurse", nurseId));
        foreach (var r in responses) r.Dispose();
    }
}
