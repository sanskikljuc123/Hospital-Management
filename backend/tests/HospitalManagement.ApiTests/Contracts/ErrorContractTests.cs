using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>
/// R-061: the API's error responses have one format, described in contracts/openapi.json, so the web frontend can
/// show their message. Every 400, 404 and 409, and a 403 that explains itself, is ProblemDetails
/// (<c>application/problem+json</c>) with the message in <c>detail</c>. A 403 from an ownership or role check stays
/// empty, so it reveals nothing (R-004; asserted in BolaTests). Every error body is also checked for internals and
/// secrets (R-017): only ProblemDetails members, no stack trace, SQL, database error, connection string or token.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Contracts")]
public class ErrorContractTests : IAsyncLifetime
{
    private const int Missing = int.MaxValue;
    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private readonly string[] _secrets;

    public ErrorContractTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(fixture.Factory);
        // The connection string and the database password on its own (random per run, Q-047).
        _secrets = [fixture.ConnectionString, new Npgsql.NpgsqlConnectionStringBuilder(fixture.ConnectionString).Password!];
    }

    [Theory]
    [InlineData("GET", "/api/Doctor/{0}", "Doctor with ID 2147483647 not found")]
    [InlineData("GET", "/api/Patient/{0}", "Patient with ID 2147483647 not found")]
    [InlineData("GET", "/api/Service/{0}", "Service with ID 2147483647 not found")]
    [InlineData("GET", "/api/Department/{0}", "Department with ID 2147483647 not found")]
    [InlineData("GET", "/api/Appointment/{0}", "Appointment with ID 2147483647 not found")]
    [InlineData("DELETE", "/api/Doctor/{0}", "Doctor with ID 2147483647 not found")]
    [InlineData("DELETE", "/api/Service/{0}", "Service with ID 2147483647 not found")]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-017")]
    public async Task MissingRecord_Returns404ProblemDetails_WithMessage(string method, string pathFormat, string detail)
    {
        using var admin = _data.Admin;

        using var request = new HttpRequestMessage(new HttpMethod(method), string.Format(CultureInfo.InvariantCulture, pathFormat, Missing));
        var response = await admin.SendAsync(request);

        var problem = await AssertProblemAsync(response, HttpStatusCode.NotFound);
        Assert.Equal(detail, problem.GetProperty("detail").GetString()); // the exact message names the entity and id (rule 16)
    }

    // The update reads the appointment with a row lock (AppointmentLocking, PostgreSQL only): no row is not found, not
    // a server error.
    [Fact]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-017")]
    public async Task PutMissingAppointment_Returns404ProblemDetails_WithMessage()
    {
        var doctorId = await _data.CreateDoctorAsync();
        using var admin = _data.Admin;

        var response = await admin.PutAsJsonAsync($"/api/Appointment/{Missing}", new
        {
            doctorId, serviceId = default(int?), scheduledAt = DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-ddT09:00:00Z", CultureInfo.InvariantCulture),
            durationMinutes = 30, status = "Confirmed", reason = "Synthetic check-up", notes = default(string)
        }, TestData.Json);

        var problem = await AssertProblemAsync(response, HttpStatusCode.NotFound);
        Assert.Equal("Appointment with ID 2147483647 not found", problem.GetProperty("detail").GetString());
        // Nothing was created under that id (rule 5).
        var stillMissing = await AssertProblemAsync(await admin.GetAsync($"/api/Appointment/{Missing}"), HttpStatusCode.NotFound);
        Assert.Equal("Appointment with ID 2147483647 not found", stillMissing.GetProperty("detail").GetString());
    }

    // Break exception: only the doctor data changed, which now needs the required email and employee number (Q-147); the assertions are unchanged and their breaks still apply.
    [Fact]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-017")]
    public async Task BusinessRuleBroken_Returns400ProblemDetails_WithMessage()
    {
        var (_, existingDoctorId) = await _data.LinkedDoctorAsync(); // the list below is not empty (rule 4)
        using var admin = _data.Admin;
        var lastName = "Doctor " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/Doctor",
            new
            {
                firstName = "Test", lastName, serviceIds = new[] { Missing },
                email = $"refused.{Guid.NewGuid():N}@hospital.test", employeeNumber = "TEST-REFUSED"
            }, TestData.Json);

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("One or more service IDs do not exist", problem.GetProperty("detail").GetString());
        // Rule 5: the refused doctor was not stored.
        var doctors = (await admin.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json)).EnumerateArray().ToList();
        Assert.Contains(doctors, d => d.GetProperty("id").GetInt32() == existingDoctorId);
        Assert.DoesNotContain(doctors, d => d.GetProperty("lastName").GetString() == lastName);
    }

    [Fact]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-017")]
    public async Task InvalidBody_Returns400ProblemDetails_WithFieldErrors()
    {
        using var admin = _data.Admin;
        await _data.ServiceIdAsync(); // the list below is not empty, so the absence can be seen
        var description = "no name " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/Service", new { description }, TestData.Json);

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(new[] { "Name" }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        var services = (await admin.GetFromJsonAsync<JsonElement>("/api/Service", TestData.Json)).EnumerateArray().ToList();
        Assert.NotEmpty(services);
        Assert.DoesNotContain(services, s => s.GetProperty("description").GetString() == description);
    }

    [Fact]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-017")]
    public async Task DeleteServiceStillInUse_Returns409ProblemDetails_WithMessage()
    {
        await _data.CreatePatientAsync(); // registered to the shared test service
        using var admin = _data.Admin;

        var serviceId = await _data.ServiceIdAsync();

        var response = await admin.DeleteAsync($"/api/Service/{serviceId}");

        var problem = await AssertProblemAsync(response, HttpStatusCode.Conflict);
        Assert.Equal("The service is still used by patients or doctors", problem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/Service/{serviceId}")).StatusCode); // rule 5: still there
    }

    [Fact]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-017")]
    public async Task UnlinkedDoctorWritesRecord_Returns403ProblemDetails_WithReason()
    {
        var patientId = await _data.CreatePatientAsync();
        // A complete body (a started visit), so model validation passes and the refusal is the missing link.
        var (_, linkedDoctorId) = await _data.LinkedDoctorAsync();
        var visit = await _data.StartedAppointmentAsync(patientId, linkedDoctorId);
        using var doctor = _factory.ClientFor(TestUser.Doctor());

        var response = await doctor.PostAsJsonAsync("/api/MedicalRecord",
            new { patientId, appointmentId = visit, diagnosis = "Synthetic" }, TestData.Json);

        // Assertion rule 5 exception: this test is about the error contract; RecordAuthorTests.UnlinkedDoctor_CreatesRecord_Returns403 asserts that nothing is stored.
        var problem = await AssertProblemAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal("This account is not linked to a doctor profile", problem.GetProperty("detail").GetString());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-014")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-07.2")]
    public async Task UpdateAppointmentToCompleted_AsNurse_Returns403ProblemDetails_WithReason()
    {
        var (_, doctorId) = await _data.LinkedDoctorAsync();
        var appointmentId = await _data.CreateAppointmentAsync(await _data.CreatePatientAsync(), doctorId);
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        var current = await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json);

        var response = await nurse.PutAsJsonAsync($"/api/Appointment/{appointmentId}", TestData.UpdateBody(current, "Completed"), TestData.Json);

        // A refusal that explains itself keeps its ProblemDetails; only a refusal without a reason is empty (Q-073).
        var problem = await AssertProblemAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal("Only a doctor can mark an appointment as Completed", problem.GetProperty("detail").GetString());
        Assert.Equal("Scheduled", (await nurse.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json)).GetProperty("status").GetString());
    }

    private async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode expected) =>
        ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), expected, _secrets);
}
