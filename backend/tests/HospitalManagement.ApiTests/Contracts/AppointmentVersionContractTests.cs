using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>
/// R-088 over HTTP: every appointment carries a version, a PUT must send the version it was based on, and a PUT on
/// any other version is refused with 409 and changes nothing (BUSINESS_FLOWS F-04.5).
/// </summary>
[Collection(ApiCollection.Name)]
public class AppointmentVersionContractTests : IAsyncLifetime
{
    private const string Stale = "Someone else changed this appointment in the meantime. Reload it and try again.";

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public AppointmentVersionContractTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task PostAndGetAppointment_New_CarryVersion1()
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;

        using var created = await admin.PostAsJsonAsync("/api/Appointment", new
        {
            patientId, doctorId = await _data.CreateDoctorAsync(), scheduledAt = DateTime.UtcNow.Date.AddDays(11).AddHours(9),
            durationMinutes = 30, reason = "Synthetic check-up"
        }, TestData.Json);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        var id = body.GetProperty("id").GetInt32();
        var byId = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        var list = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?patientId={patientId}", TestData.Json);
        Assert.Equal(new[] { 1, 1, 1 }, new[]
        {
            body.GetProperty("version").GetInt32(), byId.GetProperty("version").GetInt32(),
            list.EnumerateArray().Single().GetProperty("version").GetInt32()
        });
    }

    [Fact]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task PutAppointment_CurrentVersion_Returns200_AndRaisesTheVersion()
    {
        var (id, _) = await BookedAsync();
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var loaded = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal(1, loaded.GetProperty("version").GetInt32()); // precondition (rule 18)

        using var response = await nurse.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(loaded, "Confirmed"), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var returned = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        var stored = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal((2, 2, "Confirmed"),
            (returned.GetProperty("version").GetInt32(), stored.GetProperty("version").GetInt32(), stored.GetProperty("status").GetString()));
        Assert.Equal(new[] { "Appointment.Updated", "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", id));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(0)]
    [InlineData(-1)]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task PutAppointment_StaleVersion_Returns409WithTheReason_AndChangesNothing(int sent)
    {
        var (id, patientId) = await BookedAsync();
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var loaded = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal(HttpStatusCode.OK,
            (await nurse.PutAsJsonAsync($"/api/Appointment/{id}", TestData.UpdateBody(loaded, "Confirmed"), TestData.Json)).StatusCode);
        var before = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal(2, before.GetProperty("version").GetInt32()); // precondition: a colleague's save raised it (rule 18)
        var body = Body(before, "Scheduled");
        body["notes"] = "Overwrite";
        body["version"] = sent;

        using var response = await nurse.PutAsJsonAsync($"/api/Appointment/{id}", body, TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, Stale);
        Assert.Equal(before.GetRawText(), (await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json)).GetRawText());
        Assert.Equal(new[] { "Appointment.Updated", "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", id));
        Assert.Equal(2, await _data.NotificationCountAsync(patientId));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [Trait("Risk", "R-088")]
    [Trait("Scenario", "F-04.5")]
    public async Task PutAppointment_WithoutVersion_Returns400NamingVersion_AndChangesNothing(string kind)
    {
        var (id, patientId) = await BookedAsync();
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var before = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        var body = WithoutVersion(Body(before, "Confirmed"), kind);
        Assert.False(body["version"] is JsonValue, "the body still sends a version"); // precondition (rule 18)

        using var response = await nurse.PutAsJsonAsync($"/api/Appointment/{id}", body, TestData.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(new[] { "Version" }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        Assert.Equal(before.GetRawText(), (await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json)).GetRawText());
        Assert.Equal(new[] { "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", id));
        Assert.Equal(1, await _data.NotificationCountAsync(patientId));
    }

    private async Task<(int Id, int PatientId)> BookedAsync()
    {
        var patientId = await _data.CreatePatientAsync();
        return (await _data.CreateAppointmentAsync(patientId, await _data.CreateDoctorAsync(), daysAhead: 9), patientId);
    }

    private static JsonObject WithoutVersion(JsonObject body, string kind)
    {
        switch (kind)
        {
            case "missing": body.Remove("version"); break;
            case "null": body["version"] = null; break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return body;
    }

    private static JsonObject Body(JsonElement current, string status) =>
        JsonSerializer.SerializeToNode(TestData.UpdateBody(current, status), TestData.Json)!.AsObject();
}
