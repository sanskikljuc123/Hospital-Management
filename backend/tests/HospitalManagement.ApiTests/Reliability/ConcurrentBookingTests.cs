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
/// the same moment are counted under the patient's row lock, so the limit of 3 upcoming holds (F-03.15). R-174: a booking
/// and the doctor's deactivation at the same moment (F-12.6).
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

    // ---------- A booking and the doctor's deactivation at the same moment (F-12.6) ----------

    private const string DoctorTakesNoAppointments = "This doctor takes no new appointments. Choose another doctor.";
    private static readonly TimeSpan QueueTimeout = TimeSpan.FromSeconds(30);

    private static object BookingOf(int patientId, int doctorId) => new
    {
        patientId, doctorId, durationMinutes = 30,
        scheduledAt = DateTime.UtcNow.Date.AddDays(12).AddHours(9).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
    };

    /// <summary>A client whose sign-in is already recorded, so its next request takes only the locks under test.</summary>
    private async Task<HttpClient> SignedInAsync(TestUser user)
    {
        var client = _factory.ClientFor(user);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/User/me")).StatusCode); // setup (rule 18)
        return client;
    }

    private static Task<HttpResponseMessage> DeactivateAsync(HttpClient admin, int userId) =>
        admin.PutAsJsonAsync($"/api/User/{userId}/status", new { isActive = false }, TestData.Json);

    private static async Task<int> CountedAsync(HttpResponseMessage status)
    {
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        return (await status.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("futureAppointments").GetInt32();
    }

    private async Task<int> StoredVisitsAsync(int patientId)
    {
        using var admin = _data.Admin;
        return (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?patientId={patientId}", TestData.Json)).GetArrayLength();
    }

    [Fact]
    [Trait("Risk", "R-055")]
    [Trait("Risk", "R-174")]
    [Trait("Scenario", "F-12.6")]
    public async Task PostAppointment_DeactivationArrivesWhileItIsSaved_Returns201_AndIsCounted()
    {
        var (doctor, doctorId) = await _data.LinkedDoctorAsync();
        var userId = await _data.ProvisionAsync(doctor);
        var patientId = await _data.CreatePatientAsync();
        using var admin = await SignedInAsync(_data.AdminUser);
        using var nurse = await SignedInAsync(TestUser.Nurse());

        HttpResponseMessage booked, status;
        // The insert refers to the doctor's row, so it waits here after the booking has checked the account.
        await using (var locked = await RowLockHolder.LockDoctorAsync(_connectionString, doctorId))
        {
            var booking = nurse.PostAsJsonAsync("/api/Appointment", BookingOf(patientId, doctorId), TestData.Json);
            await RowLocks.WaitUntilWaitingAsync(_connectionString, locked.ProcessId, 1, QueueTimeout, "the booking to wait at its insert");
            var deactivation = DeactivateAsync(admin, userId);
            await RowLocks.WaitUntilWaitingAsync(_connectionString, locked.ProcessId, 2, QueueTimeout, "the deactivation to queue behind the booking");
            await locked.ReleaseAsync();
            (booked, status) = (await booking, await deactivation);
        }

        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        Assert.Equal(1, await CountedAsync(status));
        Assert.Equal(1, await StoredVisitsAsync(patientId));
        booked.Dispose();
        status.Dispose();
    }

    [Fact]
    [Trait("Risk", "R-055")]
    [Trait("Risk", "R-174")]
    [Trait("Scenario", "F-12.6")]
    public async Task PostAppointment_QueuedBehindTheDeactivation_Returns409_AndStoresNothing()
    {
        var (doctor, doctorId) = await _data.LinkedDoctorAsync();
        var userId = await _data.ProvisionAsync(doctor);
        var patientId = await _data.CreatePatientAsync();
        using var admin = await SignedInAsync(_data.AdminUser);
        using var nurse = await SignedInAsync(TestUser.Nurse());

        HttpResponseMessage booked, status;
        await using (var locked = await RowLockHolder.LockUserAsync(_connectionString, userId))
        {
            var deactivation = DeactivateAsync(admin, userId);
            await RowLocks.WaitUntilWaitingAsync(_connectionString, locked.ProcessId, 1, QueueTimeout, "the deactivation to wait on the account");
            var booking = nurse.PostAsJsonAsync("/api/Appointment", BookingOf(patientId, doctorId), TestData.Json);
            await RowLocks.WaitUntilWaitingAsync(_connectionString, locked.ProcessId, 2, QueueTimeout, "the booking to queue behind the deactivation");
            await locked.ReleaseAsync();
            (booked, status) = (await booking, await deactivation);
        }

        Assert.Equal(0, await CountedAsync(status));
        await ErrorBody.AssertRefusedAsync(booked, HttpStatusCode.Conflict, DoctorTakesNoAppointments);
        Assert.Equal((0, 0), (await StoredVisitsAsync(patientId), await _data.NotificationCountAsync(patientId)));
        booked.Dispose();
        status.Dispose();
    }

    [Fact]
    [Trait("Risk", "R-055")]
    [Trait("Risk", "R-007")]
    [Trait("Risk", "R-174")]
    [Trait("Scenario", "F-12.6")]
    public async Task PostAppointment_DoctorDeactivatedDuringTheirOwnRequest_Returns409_AndStoresNothing()
    {
        var (doctor, doctorId) = await _data.LinkedDoctorAsync();
        var userId = await _data.ProvisionAsync(doctor);
        var patientId = await _data.CreatePatientAsync();
        using var admin = await SignedInAsync(_data.AdminUser);
        // A new session: the request itself reads the account, still active, before it books.
        using var own = _factory.CreateClient();
        own.DefaultRequestHeaders.Authorization = new("Bearer", TestTokenIssuer.Issue(doctor, sessionId: "session-2"));

        HttpResponseMessage booked;
        await using (var locked = await RowLockHolder.LockPatientAsync(_connectionString, patientId))
        {
            var booking = own.PostAsJsonAsync("/api/Appointment", BookingOf(patientId, doctorId), TestData.Json);
            await RowLocks.WaitUntilWaitingAsync(_connectionString, locked.ProcessId, 1, QueueTimeout, "the booking to wait on the patient");
            using var status = await DeactivateAsync(admin, userId);
            Assert.Equal(0, await CountedAsync(status));
            await locked.ReleaseAsync();
            booked = await booking;
        }

        await ErrorBody.AssertRefusedAsync(booked, HttpStatusCode.Conflict, DoctorTakesNoAppointments);
        Assert.Equal((0, 0), (await StoredVisitsAsync(patientId), await _data.NotificationCountAsync(patientId)));
        booked.Dispose();
    }
}
