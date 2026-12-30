using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Services.AuditService;
using Services.EmergencyAccessService;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Emergency access on hosts of their own (BUSINESS_FLOWS F-21; Q-170, Q-172): an audit store that fails for one action,
/// a log capture, and a clock the test moves. The data is built on the shared host; team doctor <c>_d1</c> (department X)
/// wrote draft R2 of patient P; <c>_d2</c> (department Y) is outside the team.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class EmergencyAccessHostTests : IAsyncLifetime
{
    private const string DraftDiagnosis = "Host test draft diagnosis";
    private static readonly (HttpStatusCode, string) EmptyForbidden = (HttpStatusCode.Forbidden, "");

    private readonly ApiFixture _fixture;
    private readonly TestData _data;
    private TestUser _d1 = null!, _d2 = null!;
    private int _y, _d2Id, _p, _r2;

    public EmergencyAccessHostTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _data = new TestData(fixture.Factory);
    }

    public async Task InitializeAsync()
    {
        (_d1, _) = await _data.LinkedDoctorAsync(await _data.CreateDepartmentAsync());
        _y = await _data.CreateDepartmentAsync();
        (_d2, _d2Id) = await _data.LinkedDoctorAsync(_y);
        _p = await _data.CreatePatientAsync();
        _r2 = await _data.CreateRecordAsync(_d1, _p, DraftDiagnosis);
    }

    public Task DisposeAsync() => _data.RemoveOwnNotificationsAsync();

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(ApiFactory host, TestUser caller, string path)
    {
        using var client = host.ClientFor(caller);
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private ApiFactory FailingHost(string action, FailingAudit.Log log) => new(_fixture.ConnectionString, services =>
    {
        services.AddSingleton(log);
        services.AddSingleton(new FailingAudit.Action(action));
        services.RemoveAll<IAuditService>();
        services.AddScoped<IAuditService, FailingAudit>();
    });

    [Theory]
    [InlineData("list")]
    [InlineData("record")]
    [InlineData("history")]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.10")]
    public async Task EmergencyRead_AuditFails_Returns500WithoutContent_TheTeamStillReads(string read)
    {
        var path = read switch
        {
            "list" => $"/api/MedicalRecord?patientId={_p}",
            "record" => $"/api/MedicalRecord/{_r2}",
            _ => $"/api/MedicalRecord/{_r2}/history"
        };
        await _data.GrantEmergencyAccessAsync(_d2, _p);
        var log = new FailingAudit.Log();
        await using var failing = FailingHost("EmergencyAccess.Read", log);

        using var client = failing.ClientFor(_d2);
        using var response = await client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        var team = await GetAsync(failing, _d1, path);

        ErrorBody.AssertRevealsNothing(response, body, HttpStatusCode.InternalServerError, [DraftDiagnosis]);
        Assert.Equal(new[] { "EmergencyAccess.Read" }, log.Thrown.ToArray()); // the double threw once, for this read (rule 10)
        // The same host serves the team's read with the content, so the 500 is the audit's (rule 21 c).
        Assert.Equal(HttpStatusCode.OK, team.Status);
        Assert.Contains(DraftDiagnosis, team.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Risk", "R-156")]
    [Trait("Scenario", "F-21.10")]
    public async Task EmergencyCorrectionRequests_AuditFails_Returns500WithoutTheText()
    {
        const string text = "Host test correction request";
        var (patient, patientId) = await _data.LinkedPatientAsync();
        var record = await _data.CreateSignedRecordAsync(_d1, patientId);
        using (var patientClient = _fixture.Factory.ClientFor(patient))
        using (var created = await patientClient.PostAsJsonAsync($"/api/MedicalRecord/{record}/correction-requests", new { text }, TestData.Json))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await _data.GrantEmergencyAccessAsync(_d2, patientId);
        var log = new FailingAudit.Log();
        await using var failing = FailingHost("EmergencyAccess.Read", log);

        using var client = failing.ClientFor(_d2);
        using var response = await client.GetAsync($"/api/MedicalRecord/correction-requests?patientId={patientId}");
        var body = await response.Content.ReadAsStringAsync();
        var team = await GetAsync(failing, _d1, "/api/MedicalRecord/correction-requests");

        ErrorBody.AssertRevealsNothing(response, body, HttpStatusCode.InternalServerError, [text]);
        Assert.Equal(new[] { "EmergencyAccess.Read" }, log.Thrown.ToArray()); // the double threw once, for this read (rule 10)
        // The same host serves the team's list with the text, so the 500 is the audit's (rule 21 c).
        Assert.Equal(HttpStatusCode.OK, team.Status);
        Assert.Contains(text, team.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Scenario", "F-21.10")]
    public async Task Grant_AuditFails_Returns500_AndNoAccessIsStored()
    {
        var log = new FailingAudit.Log();
        await using var failing = FailingHost("EmergencyAccess.Granted", log);
        using var client = failing.ClientFor(_d2);

        using var response = await client.PostAsJsonAsync("/api/EmergencyAccess", new { patientId = _p, reason = "UrgentConsultation" }, TestData.Json);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(new[] { "EmergencyAccess.Granted" }, log.Thrown.ToArray());
        Assert.Equal(0, await _data.EmergencyGrantCountInDbAsync(_p));
        Assert.Equal(EmptyForbidden, await GetAsync(_fixture.Factory, _d2, $"/api/MedicalRecord/{_r2}"));
    }

    // Break exception: no code logs the reason today, so there is no line to break; the test guards against one being added (Q-171).
    [Fact]
    [Trait("Risk", "R-152")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-21.11")]
    public async Task EmergencyReason_NeverReachesTheLog()
    {
        var marker = "reasonmarker" + Guid.NewGuid().ToString("N")[..12];
        var logs = new LogCapture();
        await using var host = new ApiFactory(_fixture.ConnectionString, logs.Register);

        await _data.GrantEmergencyAccessAsync(_d2, _p, "Other", $"Called in by {marker}", host);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, _d2, $"/api/MedicalRecord/{_r2}")).Status);

        // Positive controls (rule 4): the request was logged, and the description was stored where it belongs.
        Assert.Contains(logs.Entries, e => e.Text.Contains("/api/EmergencyAccess", StringComparison.Ordinal));
        Assert.Contains(await _data.AuditEntriesAsync("Patient", _p),
            e => e.GetProperty("details").GetString()!.Contains(marker, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, e => e.Text.Contains(marker, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.5")]
    public async Task EmergencyAccess_1MicrosecondBefore24Hours_Reads_At24Hours_EmptyForbidden_ANewOneNeedsANewReason()
    {
        // A whole second, so the stored microseconds are the clock's (PostgreSQL keeps microseconds).
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new FakeTimeProvider(start);
        // Only the emergency-access rules read this clock; tokens and the rest of the host keep the real one.
        await using var host = new ApiFactory(_fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEmergencyAccessService>();
            services.AddScoped<IEmergencyAccessService>(sp => ActivatorUtilities.CreateInstance<EmergencyAccessService>(sp, clock));
        });
        var (_, endsAt) = await _data.GrantEmergencyAccessAsync(_d2, _p, "PatientUnconscious", host: host);
        Assert.Equal(start.UtcDateTime.AddHours(24), endsAt);

        clock.SetUtcNow(start.AddHours(24).AddTicks(-TimeSpan.TicksPerMicrosecond));
        var lastMicrosecond = await GetAsync(host, _d2, $"/api/MedicalRecord/{_r2}");
        clock.SetUtcNow(start.AddHours(24));
        var atTheEnd = await GetAsync(host, _d2, $"/api/MedicalRecord/{_r2}");

        Assert.Equal(HttpStatusCode.OK, lastMicrosecond.Status);
        Assert.Contains(DraftDiagnosis, lastMicrosecond.Body, StringComparison.Ordinal);
        Assert.Equal(EmptyForbidden, atTheEnd);

        var (_, secondEnd) = await _data.GrantEmergencyAccessAsync(_d2, _p, "Other", "Second look after the first ended", host);
        Assert.Equal(start.UtcDateTime.AddHours(48), secondEnd);
        var reasons = (await _data.AuditEntriesAsync("Patient", _p))
            .Where(e => e.GetProperty("action").GetString() == "EmergencyAccess.Granted")
            .Select(e => JsonDocument.Parse(e.GetProperty("details").GetString()!).RootElement.GetProperty("Reason").GetString())
            .ToArray();
        Assert.Equal(new[] { "Other", "PatientUnconscious" }, reasons); // newest first
    }

    [Fact]
    [Trait("Risk", "R-158")]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-22.14")]
    public async Task Holder_AdmissionCancelledAfter24Hours_Empty403()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new FakeTimeProvider(start);
        // Only the emergency-access rules read this clock; the stay is entered on the shared host with the real one.
        await using var host = new ApiFactory(_fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEmergencyAccessService>();
            services.AddScoped<IEmergencyAccessService>(sp => ActivatorUtilities.CreateInstance<EmergencyAccessService>(sp, clock));
        });
        await _data.GrantEmergencyAccessAsync(_d2, _p, host: host);
        var stay = await _data.AdmitAsync(_d2, _p, _y, _d2Id);
        clock.SetUtcNow(start.AddHours(24));
        // The emergency access is over; the stay still opens the draft (rule 4).
        var whileAdmitted = await GetAsync(host, _d2, $"/api/MedicalRecord/{_r2}");

        using (var client = host.ClientFor(_d2))
        using (var cancelled = await client.PostAsync($"/api/Admission/{stay}/cancel", null))
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode); // rule 18
        var afterCancel = await GetAsync(host, _d2, $"/api/MedicalRecord/{_r2}");

        Assert.Equal(HttpStatusCode.OK, whileAdmitted.Status);
        Assert.Contains(DraftDiagnosis, whileAdmitted.Body, StringComparison.Ordinal);
        Assert.Equal(EmptyForbidden, afterCancel);
    }

    [Fact]
    [Trait("Risk", "R-153")]
    [Trait("Scenario", "F-21.1")]
    public async Task Grant_StartingBetweenTwoMicroseconds_AnswersTheEndThatIsStored()
    {
        // Half a microsecond past a whole second: PostgreSQL keeps whole microseconds, so the answer must too.
        var second = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new FakeTimeProvider(second.AddTicks(5));
        await using var host = new ApiFactory(_fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEmergencyAccessService>();
            services.AddScoped<IEmergencyAccessService>(sp => ActivatorUtilities.CreateInstance<EmergencyAccessService>(sp, clock));
        });

        var (grantId, endsAt) = await _data.GrantEmergencyAccessAsync(_d2, _p, "UrgentConsultation", host: host);
        var status = await GetAsync(host, _d2, $"/api/EmergencyAccess/patient/{_p}");

        Assert.Equal(second.UtcDateTime.AddHours(24), endsAt);
        Assert.Equal(HttpStatusCode.OK, status.Status);
        var stored = JsonDocument.Parse(status.Body).RootElement;
        Assert.Equal((grantId, endsAt), (stored.GetProperty("grantId").GetInt32(), stored.GetProperty("endsAt").GetDateTime().ToUniversalTime()));
    }

    [Theory]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [Trait("Risk", "R-155")]
    [Trait("Scenario", "F-21.6")]
    public async Task Grant_AfterAnAdminsEnd_1MicrosecondBefore24Hours_409_At24Hours_Opened(string role)
    {
        var (holder, _) = role == "Doctor" ? await _data.LinkedDoctorAsync(_y) : await _data.LinkedNurseAsync(_y);
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new FakeTimeProvider(start);
        await using var host = new ApiFactory(_fixture.ConnectionString, services =>
        {
            services.RemoveAll<IEmergencyAccessService>();
            services.AddScoped<IEmergencyAccessService>(sp => ActivatorUtilities.CreateInstance<EmergencyAccessService>(sp, clock));
        });
        var (grantId, _) = await _data.GrantEmergencyAccessAsync(holder, _p, host: host);
        var endedAt = start.AddHours(2).AddTicks(TimeSpan.TicksPerMicrosecond); // needs the stored microsecond
        clock.SetUtcNow(endedAt);
        using (var admin = host.ClientFor(_data.AdminUser))
        using (var ended = await admin.PostAsync($"/api/EmergencyAccess/{grantId}/end", null))
            Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode); // rule 18
        using var client = host.ClientFor(holder);

        clock.SetUtcNow(endedAt.AddHours(24).AddTicks(-TimeSpan.TicksPerMicrosecond));
        using var refused = await client.PostAsJsonAsync("/api/EmergencyAccess", new { patientId = _p, reason = "UrgentConsultation" }, TestData.Json);
        await ErrorBody.AssertRefusedAsync(refused, HttpStatusCode.Conflict,
            "An administrator ended your emergency access to this patient. You can open a new one 24 hours after it was ended.");
        Assert.Equal(1, await _data.EmergencyGrantCountInDbAsync(_p));

        clock.SetUtcNow(endedAt.AddHours(24));
        var (_, secondEnd) = await _data.GrantEmergencyAccessAsync(holder, _p, "UrgentConsultation", host: host);
        Assert.Equal(endedAt.UtcDateTime.AddHours(48), secondEnd);
    }

    /// <summary>Fails only for one named action; every other audit entry is written (as in TransactionalWriteTests).</summary>
    private sealed class FailingAudit(Data.ApplicationDbContext context, Services.Common.ICurrentUserContext user,
        TimeProvider time, FailingAudit.Action failing, FailingAudit.Log log) : IAuditService
    {
        private readonly AuditService _inner = new(context, user, time);

        public sealed record Action(string Name);

        public sealed class Log
        {
            public ConcurrentQueue<string> Thrown { get; } = new();
        }

        public Task LogAsync(string action, string? entityType = null, object? entityId = null, object? details = null,
            bool success = true, CancellationToken cancellationToken = default)
        {
            if (action != failing.Name) return _inner.LogAsync(action, entityType, entityId, details, success, cancellationToken);
            log.Thrown.Enqueue(action);
            throw new InvalidOperationException("Simulated audit store failure");
        }

        public Task<IReadOnlyList<Domain.Dtos.AuditLogDto>> QueryAsync(AuditLogQuery query, CancellationToken cancellationToken = default) =>
            _inner.QueryAsync(query, cancellationToken);
    }
}
