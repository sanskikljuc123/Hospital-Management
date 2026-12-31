using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>R-139 over HTTP and on PostgreSQL: the refusal a patient reads, and a doctor's removed service leaving visits alone.</summary>
[Collection(ApiCollection.Name)]
public class ServiceNotOfferedTests : IAsyncLifetime
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public ServiceNotOfferedTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private static object Booking(int patientId, int doctorId, int serviceId) => new
    {
        patientId, doctorId, serviceId, durationMinutes = 30, reason = "Synthetic check-up",
        scheduledAt = DateTime.UtcNow.Date.AddDays(7).AddHours(9).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
    };

    [Fact]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-03.17")]
    public async Task PostAppointment_ServiceTheDoctorDoesNotOffer_Returns409WithTheReason_AndBooksNothing()
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        var (offered, other) = (await _data.CreateServiceAsync(), await _data.CreateServiceAsync());
        var doctorId = await _data.CreateDoctorAsync(serviceIds: [offered]);
        await _data.CreateDoctorAsync(serviceIds: [other]); // a real service, which another doctor offers
        using var client = _factory.ClientFor(patient);
        using var admin = _data.Admin;
        var own = $"/api/Appointment?patientId={patientId}";

        using var response = await client.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, other), TestData.Json);

        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict,
            "This doctor does not offer this service. Choose another service or another doctor.");
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>(own, TestData.Json)).GetArrayLength());
        Assert.Equal(0, await _data.NotificationCountAsync(patientId));
        // Positive control (rule 4): the same booking with the service the doctor offers is stored and announced.
        using var accepted = await client.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, offered), TestData.Json);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var stored = Assert.Single((await admin.GetFromJsonAsync<JsonElement>(own, TestData.Json)).EnumerateArray());
        Assert.Equal((doctorId, offered), (stored.GetProperty("doctorId").GetInt32(), stored.GetProperty("serviceId").GetInt32()));
        Assert.Equal(1, await _data.NotificationCountAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-139")]
    [Trait("Scenario", "F-05.9")]
    public async Task PutDoctor_ServiceRemovedWithAFutureVisit_Returns200_AndLeavesTheVisitAsItWas()
    {
        var patientId = await _data.CreatePatientAsync();
        var serviceId = await _data.CreateServiceAsync();
        var doctorId = await _data.CreateDoctorAsync(serviceIds: [serviceId]);
        using var admin = _data.Admin;
        using var booked = await admin.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, serviceId), TestData.Json);
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode); // setup (rule 18)
        var id = (await booked.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var before = await admin.GetStringAsync($"/api/Appointment/{id}");
        var doctor = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);

        using var response = await admin.PutAsJsonAsync($"/api/Doctor/{doctorId}", new
        {
            firstName = doctor.GetProperty("firstName").GetString(), lastName = doctor.GetProperty("lastName").GetString(),
            birthday = doctor.GetProperty("birthday").GetString(), address = doctor.GetProperty("address").GetString(),
            email = doctor.GetProperty("email").GetString(), employeeNumber = doctor.GetProperty("employeeNumber").GetString(),
            serviceIds = Array.Empty<int>()
        }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);
        Assert.Equal(0, after.GetProperty("serviceIds").GetArrayLength()); // the removal really happened (rule 18)
        Assert.Equal(before, await admin.GetStringAsync($"/api/Appointment/{id}"));
        Assert.Equal(new[] { "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", id));
        Assert.Equal(1, await _data.NotificationCountAsync(patientId));
    }
}
