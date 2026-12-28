using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-048: bookings that arrive at the same moment. The service checks "is the slot free?" and then inserts; two
/// requests can both pass the check before either inserts. Only the database can decide between them, so this
/// runs against real PostgreSQL with requests in parallel (BUSINESS_FLOWS F-03.9). R-089: one patient's bookings at
/// the same moment are counted under the patient's row lock, so the limit of 3 upcoming holds (F-03.15).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class ConcurrentBookingTests : IAsyncLifetime
{
    private const int Parallel = 10;

    private readonly ApiFactory _factory;
    private readonly TestData _data;
    private readonly string _connectionString;

    public ConcurrentBookingTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _connectionString = fixture.ConnectionString;
        _data = new TestData(_factory);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    [Fact]
    [Trait("Risk", "R-048")]
    [Trait("Scenario", "F-03.9")]
    public async Task SameSlotBookedInParallel_ExactlyOneSucceeds_TheOthersGet409()
    {
        var (_, doctorId) = await _data.LinkedDoctorAsync();
        var patientIds = new List<int>();
        for (var i = 0; i < Parallel; i++) patientIds.Add(await _data.CreatePatientAsync());
        var slot = DateTime.UtcNow.Date.AddDays(40).AddHours(9).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var clients = patientIds.Select(_ => _factory.ClientFor(TestUser.Admin())).ToList();

        var responses = await Task.WhenAll(clients.Select((client, i) => client.PostAsJsonAsync("/api/Appointment",
            new { patientId = patientIds[i], doctorId, scheduledAt = slot, durationMinutes = 30 }, TestData.Json)));

        var statuses = string.Join(", ", responses.Select(r => (int)r.StatusCode).OrderBy(s => s));
        Assert.Equal("201, " + string.Join(", ", Enumerable.Repeat("409", Parallel - 1)), statuses);
        using var admin = _data.Admin;
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?doctorId={doctorId}", TestData.Json);
        Assert.Equal(1, stored.GetArrayLength());
        clients.ForEach(c => c.Dispose());
    }

    [Fact]
    [Trait("Risk", "R-048")]
    [Trait("Scenario", "F-03.9")]
    public async Task OverlappingSlotsBookedInParallel_ExactlyOneSucceeds()
    {
        // 09:00–09:30 and 09:15–09:45 overlap without starting at the same time.
        var (_, doctorId) = await _data.LinkedDoctorAsync();
        var first = await _data.CreatePatientAsync();
        var second = await _data.CreatePatientAsync();
        var day = DateTime.UtcNow.Date.AddDays(41).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var a = _factory.ClientFor(TestUser.Admin());
        using var b = _factory.ClientFor(TestUser.Admin());

        var responses = await Task.WhenAll(
            a.PostAsJsonAsync("/api/Appointment",
                new { patientId = first, doctorId, scheduledAt = $"{day}T09:00:00Z", durationMinutes = 30 }, TestData.Json),
            b.PostAsJsonAsync("/api/Appointment",
                new { patientId = second, doctorId, scheduledAt = $"{day}T09:15:00Z", durationMinutes = 30 }, TestData.Json));

        var statuses = string.Join(", ", responses.Select(r => (int)r.StatusCode).OrderBy(s => s));
        Assert.Equal("201, 409", statuses);
        // The invariant is in the database, not in the status codes (assertion rule 20).
        using var admin = _data.Admin;
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?doctorId={doctorId}", TestData.Json);
        Assert.Equal(1, stored.GetArrayLength());
    }

    [Fact]
    [Trait("Risk", "R-089")]
    [Trait("Scenario", "F-03.15")]
    public async Task PatientBookingsInParallel_AtTwoUpcoming_ExactlyOneIsBooked_TheOtherGets409()
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        var seedDoctor = await _data.CreateDoctorAsync();
        await _data.CreateAppointmentAsync(patientId, seedDoctor, daysAhead: 7);
        await _data.CreateAppointmentAsync(patientId, seedDoctor, daysAhead: 8);
        // Two free doctors: the diary cannot refuse either booking (rule 21 b).
        var (doctorA, doctorB) = (await _data.CreateDoctorAsync(), await _data.CreateDoctorAsync());
        using var first = _factory.ClientFor(patient);
        using var second = _factory.ClientFor(patient);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK),
            ((await first.GetAsync("/api/Appointment")).StatusCode, (await second.GetAsync("/api/Appointment")).StatusCode));
        var slot = DateTime.UtcNow.Date.AddDays(12).AddHours(9).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        HttpResponseMessage[] responses;
        await using (var locked = await RowLockHolder.LockPatientAsync(_connectionString, patientId))
        {
            var sending = new[]
            {
                first.PostAsJsonAsync("/api/Appointment", new { patientId, doctorId = doctorA, scheduledAt = slot, durationMinutes = 30 }, TestData.Json),
                second.PostAsJsonAsync("/api/Appointment", new { patientId, doctorId = doctorB, scheduledAt = slot, durationMinutes = 30 }, TestData.Json),
            };
            await RowLocks.WaitUntilWaitingAsync(_connectionString, locked.ProcessId, 2, TimeSpan.FromSeconds(30),
                "both bookings to wait on the patient row, so the second counts the first");
            await locked.ReleaseAsync();
            responses = await Task.WhenAll(sending);
        }

        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).Order().ToArray());
        await ErrorBody.AssertRefusedAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict,
            "You already have 3 upcoming appointments. Cancel one before booking another.");
        using var admin = _data.Admin; // rule 20: three stored, not four
        Assert.Equal(3, (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?patientId={patientId}", TestData.Json)).GetArrayLength());
        foreach (var r in responses) r.Dispose();
    }
}
