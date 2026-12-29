using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>A patient gets their own appointment without the staff's note (RISK_REGISTER Q-209).</summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
[Trait("Risk", "R-168")]
[Trait("Scenario", "F-10.8")]
public class AppointmentNotesTests : IAsyncLifetime
{
    private const string Note = "Synthetic staff note";
    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private TestUser _patient = null!;
    private int _id;

    public AppointmentNotesTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public async Task InitializeAsync()
    {
        (_patient, var patientId) = await _data.LinkedPatientAsync();
        _id = await _data.CreateAppointmentAsync(patientId, await _data.CreateDoctorAsync());
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var body = JsonSerializer.SerializeToNode(TestData.UpdateBody(await ReadAsync(nurse), "Scheduled"), TestData.Json)!.AsObject();
        body["notes"] = Note;
        using var saved = await nurse.PutAsJsonAsync($"/api/Appointment/{_id}", body, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    // TEST_STRATEGY §8, rule 4.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    public async Task GetOwnAppointment_WithStaffNote_ReturnsNotesNull_AndEveryOtherField()
    {
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var asStaff = await ReadAsync(nurse);
        Assert.Equal(Note, asStaff.GetProperty("notes").GetString()); // positive control (rule 4)
        var expected = JsonNode.Parse(asStaff.GetRawText())!.AsObject();
        expected["notes"] = null;
        using var patient = _factory.ClientFor(_patient);

        var list = await patient.GetFromJsonAsync<JsonElement>("/api/Appointment", TestData.Json);
        var byId = await ReadAsync(patient);

        var listed = Assert.Single(list.EnumerateArray().ToArray());
        Assert.Equal(expected.ToJsonString(), JsonNode.Parse(listed.GetRawText())!.ToJsonString());
        Assert.Equal(expected.ToJsonString(), JsonNode.Parse(byId.GetRawText())!.ToJsonString());
    }

    [Fact]
    public async Task CancelOwnAppointment_WithStaffNote_ReturnsNotesNull_AndKeepsTheStoredNote()
    {
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        Assert.Equal(Note, (await ReadAsync(nurse)).GetProperty("notes").GetString()); // precondition (rule 18)
        using var patient = _factory.ClientFor(_patient);

        using var response = await patient.PostAsync($"/api/Appointment/{_id}/cancel", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json);
        Assert.Equal(("Cancelled", null), (answer.GetProperty("status").GetString(), answer.GetProperty("notes").GetString()));
        var stored = await ReadAsync(nurse);
        Assert.Equal(("Cancelled", Note), (stored.GetProperty("status").GetString(), stored.GetProperty("notes").GetString()));
    }

    private Task<JsonElement> ReadAsync(HttpClient client) =>
        client.GetFromJsonAsync<JsonElement>($"/api/Appointment/{_id}", TestData.Json);
}
