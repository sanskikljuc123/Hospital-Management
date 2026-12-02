using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Contracts;

/// <summary>
/// Request rules that live only in the DTO attributes (AppointmentDtos.cs), so no service unit test sees them: the
/// booking duration (5 to 480 minutes) and the reason of a status correction (at least 10 characters, counted as
/// typed, Q-062).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Contracts")]
public class AppointmentValidationTests : IAsyncLifetime
{
    private readonly TestData _data;
    private readonly string[] _secrets;

    public AppointmentValidationTests(ApiFixture fixture)
    {
        _data = new TestData(fixture.Factory);
        // The connection string and the database password on its own (random per run, Q-047).
        _secrets = [fixture.ConnectionString, new Npgsql.NpgsqlConnectionStringBuilder(fixture.ConnectionString).Password!];
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created.
    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    // ---------- Duration (Q-061: R-061 and R-017) ----------

    [Theory]
    [InlineData(4)]
    [InlineData(481)]
    [Trait("Risk", "R-061")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-03.6")]
    public async Task PostAppointment_DurationOutsideFiveTo480Minutes_Returns400_AndBooksNothing(int minutes)
    {
        var doctorId = await _data.CreateDoctorAsync();
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, minutes), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(),
            HttpStatusCode.BadRequest, _secrets);
        Assert.Equal(new[] { "DurationMinutes" }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        // Positive control for the three checks below: PostAppointment_DurationAtTheLimits_Returns201_AndStoresIt.
        Assert.Equal(0, (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?doctorId={doctorId}", TestData.Json)).GetArrayLength());
        Assert.Empty((await CreatedByThisAdminAsync(admin)).EnumerateArray());
        Assert.Equal(0, await _data.NotificationCountAsync(patientId));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(480)]
    [Trait("Risk", "R-061")]
    [Trait("Scenario", "F-03.6")]
    public async Task PostAppointment_DurationAtTheLimits_Returns201_AndStoresIt(int minutes)
    {
        var doctorId = await _data.CreateDoctorAsync();
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync("/api/Appointment", Booking(patientId, doctorId, minutes), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{id}", TestData.Json);
        Assert.Equal(minutes, stored.GetProperty("durationMinutes").GetInt32());
        var booked = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment?doctorId={doctorId}", TestData.Json);
        Assert.Equal(id, Assert.Single(booked.EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Single((await CreatedByThisAdminAsync(admin)).EnumerateArray());
        Assert.Equal(1, await _data.NotificationCountAsync(patientId));
    }

    // ---------- Correction reason ----------

    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("nineCharacters")]
    [InlineData("paddedNineCharacters")] // Q-062: spaces count, so "a" and eight spaces is 9 characters, one short
    [Trait("Risk", "R-022")]
    [Trait("Scenario", "F-11.4")]
    public async Task CorrectStatus_ReasonMissingOrShorterThan10_Returns400_AndChangesNothing(string kind)
    {
        var (appointmentId, patientId) = await CancelledAppointmentAsync();
        using var admin = _data.Admin;
        var before = (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json)).GetRawText();

        var response = await admin.PostAsJsonAsync($"/api/Appointment/{appointmentId}/correct-status", CorrectionBody(kind), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(),
            HttpStatusCode.BadRequest, _secrets);
        Assert.Equal(new[] { "Reason" }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        Assert.Equal(before, (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json)).GetRawText());
        // Positive control: CorrectStatus_ReasonOfExactly10Characters_… finds Appointment.StatusCorrected with this query.
        Assert.Equal(new[] { "Appointment.Updated", "Appointment.Created" }, await _data.AuditActionsAsync("Appointment", appointmentId));
        Assert.Equal(2, await _data.NotificationCountAsync(patientId));
    }

    [Fact]
    [Trait("Risk", "R-022")]
    [Trait("Scenario", "F-11.4")]
    public async Task CorrectStatus_ReasonOfExactly10Characters_Returns200_AndIsAuditedWithTheReason()
    {
        const string reason = "Wrong slot";
        Assert.Equal(10, reason.Length); // the boundary value itself (rule 6)
        var (appointmentId, patientId) = await CancelledAppointmentAsync();
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync($"/api/Appointment/{appointmentId}/correct-status",
            new { status = "Scheduled", reason }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Scheduled", (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json))
            .GetProperty("status").GetString());
        Assert.Equal(new[] { "Appointment.StatusCorrected", "Appointment.Updated", "Appointment.Created" },
            await _data.AuditActionsAsync("Appointment", appointmentId));
        var corrected = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=Appointment.StatusCorrected&entityType=Appointment&entityId={appointmentId}", TestData.Json);
        using var details = JsonDocument.Parse(Assert.Single(corrected.EnumerateArray()).GetProperty("details").GetString()!);
        Assert.Equal("Wrong slot", details.RootElement.GetProperty("Reason").GetString());
        Assert.Equal(3, await _data.NotificationCountAsync(patientId));
    }

    // A deliberate pin of R-022 under Q-062 (rule 11; product owner, 2026-12-02): the length is counted as typed,
    // spaces included, so a reason padded to 10 characters is accepted and kept as sent. Trimming before counting, or
    // before storing, is a change of that decision and must fail here.
    [Fact]
    [Trait("Risk", "R-022")]
    [Trait("Scenario", "F-11.4")]
    public async Task CorrectStatus_ReasonPaddedWithSpacesTo10Characters_Returns200_AndKeepsItAsTyped()
    {
        const string reason = "a         ";
        Assert.Equal(10, reason.Length); // the boundary value itself (rule 6)
        var (appointmentId, patientId) = await CancelledAppointmentAsync();
        using var admin = _data.Admin;

        var response = await admin.PostAsJsonAsync($"/api/Appointment/{appointmentId}/correct-status",
            new { status = "Scheduled", reason }, TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Scheduled", (await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json))
            .GetProperty("status").GetString());
        Assert.Equal(new[] { "Appointment.StatusCorrected", "Appointment.Updated", "Appointment.Created" },
            await _data.AuditActionsAsync("Appointment", appointmentId));
        var corrected = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=Appointment.StatusCorrected&entityType=Appointment&entityId={appointmentId}", TestData.Json);
        using var details = JsonDocument.Parse(Assert.Single(corrected.EnumerateArray()).GetProperty("details").GetString()!);
        Assert.Equal("a         ", details.RootElement.GetProperty("Reason").GetString());
        Assert.Equal(3, await _data.NotificationCountAsync(patientId));
    }

    private static object Booking(int patientId, int doctorId, int minutes) => new
    {
        patientId, doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(14).AddHours(9), durationMinutes = minutes,
        reason = "Synthetic check-up TEST-000306"
    };

    private Task<JsonElement> CreatedByThisAdminAsync(HttpClient admin) => admin.GetFromJsonAsync<JsonElement>(
        $"/api/AuditLog?action=Appointment.Created&userId={Uri.EscapeDataString(_data.AdminUser.Subject)}", TestData.Json);

    /// <summary>Booked 7 days ahead and cancelled before its start: a final status an administrator may reopen.</summary>
    private async Task<(int AppointmentId, int PatientId)> CancelledAppointmentAsync()
    {
        var patientId = await _data.CreatePatientAsync();
        var appointmentId = await _data.CreateAppointmentAsync(patientId, await _data.CreateDoctorAsync(), daysAhead: 7);
        using var admin = _data.Admin;
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/Appointment/{appointmentId}/cancel", null)).StatusCode);
        return (appointmentId, patientId);
    }

    private static object CorrectionBody(string kind) => kind switch
    {
        "missing" => new { status = "Scheduled" },
        "null" => new { status = "Scheduled", reason = (string?)null },
        "empty" => new { status = "Scheduled", reason = "" },
        "whitespace" => new { status = "Scheduled", reason = new string(' ', 10) },
        "nineCharacters" => new { status = "Scheduled", reason = "Wrong day" },
        "paddedNineCharacters" => new { status = "Scheduled", reason = "a        " },
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
