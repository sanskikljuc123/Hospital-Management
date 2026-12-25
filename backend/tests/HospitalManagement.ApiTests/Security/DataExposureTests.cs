using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Services.AuditService;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// R-017, SECURITY_TESTING §6 and BUSINESS_FLOWS §5: error bodies show no internals or tokens, a patient's responses
/// show nothing of another patient, and the logs written while the API serves security cases hold no token or
/// password. Every test has its own host with a log capture (<see cref="LogCapture"/>) on the shared database.
/// Decisions: Q-047 (every log level, the 500 body allowlist, a random database password).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
[Trait("Risk", "R-017")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Disposed in IAsyncLifetime.DisposeAsync, which the analyzer does not see")]
public class DataExposureTests : IAsyncLifetime
{
    private const string Hosting = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const int RequestStarting = 1, RequestFinished = 2;
    // The fixed 409 text for a refused reference (docs/API_ENDPOINTS.md: "the record is still referenced by other data").
    // Pinned on purpose (rule 11): a change that puts the database's own message here must fail.
    private const string ReferencedDetail = "The record is referenced by other data or violates a uniqueness rule.";
    private const int MissingId = TestData.MissingId;

    private readonly ApiFixture _fixture;
    private readonly LogCapture _logs = new();
    private readonly List<string> _secrets = new();
    private ApiFactory _factory = null!;
    private TestData _data = null!;

    public DataExposureTests(ApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(_fixture.ConnectionString, _logs.Register);
        _data = new TestData(_factory);
        _secrets.Add(_fixture.ConnectionString);
        _secrets.Add(new NpgsqlConnectionStringBuilder(_fixture.ConnectionString).Password!); // random per run (Q-047)
        return Task.CompletedTask;
    }

    // TEST_STRATEGY §8, rule 4: removes the outbox notifications of the patients this test created; a failed clean-up
    // must not leave this test's host running.
    public async Task DisposeAsync()
    {
        try
        {
            await _data.RemoveOwnNotificationsAsync();
        }
        finally
        {
            await _factory.DisposeAsync();
        }
    }

    // ---- Error bodies ------------------------------------------------------------------------------------------

    [Fact]
    public async Task PostDepartment_MalformedJson_Returns400WithoutParserInternals()
    {
        using var admin = Client(TestUser.Admin());
        var visible = "Visible " + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/Department", new { name = visible }, TestData.Json)).StatusCode);
        var marker = "malformed" + Guid.NewGuid().ToString("N")[..8];
        using var content = new StringContent($"{{\"description\":\"{marker}\",\"name\":", Encoding.UTF8, "application/json");

        var response = await admin.PostAsync("/api/Department", content);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, _secrets);
        // The keys ASP.NET Core gives a body cut off after "name": (seen on the first run, 2026-11-30): the JSON path and the
        // bound parameter. Exact, so a new key with parser internals is a change to review.
        Assert.Equal(["$.name", "dto"], problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order(StringComparer.Ordinal));
        var departments = (await admin.GetFromJsonAsync<JsonElement>("/api/Department", TestData.Json)).EnumerateArray().ToList();
        Assert.Contains(departments, d => d.GetProperty("name").GetString() == visible); // positive control (rule 4)
        Assert.DoesNotContain(departments, d => d.GetProperty("description").GetString() == marker); // nothing stored (rule 5)
    }

    [Fact]
    [Trait("Risk", "R-019")]
    [Trait("Scenario", "F-12.3")]
    public async Task DeleteDoctor_RefusedByTheDatabase_Returns409WithoutTheDatabaseError()
    {
        // CatalogTests.DeleteDoctor_WithAppointments_Returns409 sends the same request on the shared host; this one needs a
        // host with a log capture, to read the database error the handler received.
        var data = _data; // one per test: xUnit builds the class per test
        var (_, doctorId) = await data.LinkedDoctorAsync();
        var appointmentId = await data.CreateAppointmentAsync(await data.CreatePatientAsync(), doctorId, daysAhead: 12);
        using var admin = Client(TestUser.Admin());

        var response = await admin.DeleteAsync($"/api/Doctor/{doctorId}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        // Positive control and oracle (rules 2, 4): the database error the handler received, read from the log channel.
        var logged = Assert.Single(_logs.Entries, e => e.Category == "api.Infrastructure.DbUpdateExceptionHandler");
        Assert.Equal(LogLevel.Warning, logged.Level);
        var postgres = Assert.IsType<PostgresException>(logged.Exception?.InnerException);
        Assert.Equal("23503", postgres.SqlState); // foreign_key_violation
        var problem = ErrorBody.AssertRevealsNothing(response, body, HttpStatusCode.Conflict, _secrets);
        var readable = ErrorBody.ReadableText(problem);
        Assert.DoesNotContain(postgres.ConstraintName!, readable, StringComparison.Ordinal);
        Assert.DoesNotContain(postgres.MessageText, readable, StringComparison.Ordinal);
        Assert.Equal(ReferencedDetail, problem.GetProperty("detail").GetString());
        // Rule 5: the doctor and its appointment are still there, unchanged.
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/Doctor/{doctorId}")).StatusCode);
        var appointment = await admin.GetFromJsonAsync<JsonElement>($"/api/Appointment/{appointmentId}", TestData.Json);
        Assert.Equal((doctorId, "Scheduled"), (appointment.GetProperty("doctorId").GetInt32(), appointment.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task PostDepartment_UnhandledException_Returns500WithoutExceptionDetails()
    {
        var marker = "leakmarker" + Guid.NewGuid().ToString("N");
        var thrown = new ThrowingAuditService.Log(marker);
        var logs = new LogCapture(); // a capture of its own: each host sets the capture's scope provider
        await using var failing = new ApiFactory(_fixture.ConnectionString, services =>
        {
            logs.Register(services);
            services.AddSingleton(thrown);
            services.RemoveAll<IAuditService>();
            services.AddScoped<IAuditService, ThrowingAuditService>();
        });
        using var admin = failing.ClientFor(TestUser.Admin());
        var token = admin.DefaultRequestHeaders.Authorization!.Parameter!;
        var name = "Not saved " + Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("/api/Department", new { name }, TestData.Json);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var (action, exception) = Assert.Single(thrown.Thrown); // rules 10, 18: the double threw once, for the change
        Assert.Equal("Department.Created", action);
        Assert.Contains(marker, exception.Message, StringComparison.Ordinal);
        Assert.Contains(logs.Entries, e => e.Exception == exception); // the internals existed and reached the log
        ErrorBody.AssertRevealsNothing(response, body, HttpStatusCode.InternalServerError, [.. _secrets, marker, token]);
        using var reader = new TestData(_factory).Admin;
        var departments = (await reader.GetFromJsonAsync<JsonElement>("/api/Department", TestData.Json)).EnumerateArray().ToList();
        Assert.DoesNotContain(departments, d => d.GetProperty("name").GetString() == name); // rule 5
    }

    [Fact]
    public async Task GetDepartment_DatabaseUnreachable_Returns500WithoutConnectionDetails()
    {
        var marker = "leakmarker" + Guid.NewGuid().ToString("N")[..12];
        var unreachable = $"Host=127.0.0.1;Port=1;Database=db{marker};Username=user{marker};Password=pw{marker};Timeout=2";
        var logs = new LogCapture();
        await using var parent = new ApiFactory(unreachable, logs.Register);
        await using var host = parent.WithWebHostBuilder(b => b.UseSetting("Database:MigrateOnStartup", "false"));
        using var client = host.CreateClient();
        var token = TestTokenIssuer.Issue(TestUser.Admin());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.GetAsync("/api/Department");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        // Positive control (rule 4): the exception carried the connection details the body must not show.
        Assert.Contains(logs.Entries, e => (e.ExceptionText ?? "").Contains("127.0.0.1:1", StringComparison.Ordinal));
        ErrorBody.AssertRevealsNothing(response, body, HttpStatusCode.InternalServerError, [unreachable, marker, token, "127.0.0.1"]);
    }

    [Theory]
    [MemberData(nameof(LeakSamples))]
    public void LeakPatterns_FindEachKindInASample(string sample, string[] expectedKinds)
    {
        var kinds = Leaks.InErrorBody(sample, []).Select(f => f.Kind).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(expectedKinds, kinds);
    }

    public static TheoryData<string, string[]> LeakSamples() => new()
    {
        { "   at api.Controllers.DepartmentController.Create(DepartmentDto dto) in /src/api/Controllers/DepartmentController.cs:line 42",
            ["source line", "stack frame"] },
        { "System.InvalidOperationException: Simulated", ["exception type"] },
        { "23503: update or delete on table \"doctors\" violates foreign key constraint \"fk_sample\"", ["database error"] },
        { "SELECT \"p\".\"Id\" FROM \"Patients\" AS \"p\"", ["SQL"] },
        { "Host=db.internal;Port=5432;Database=hospital", ["connection string"] },
        { "Username=app;Password=sample-secret", ["connection string", "password"] },
        { "Authorization: Bearer " + TestTokenIssuer.Issue(TestUser.Admin()), ["Bearer value", "JWT"] },
        { "{\"realm_access\":{\"roles\":[\"Admin\"]}}", ["token claims"] },
        { "Appointment with ID 5 not found", [] }, // an ordinary message is not a finding
    };

    // ---- Responses of a patient (F-10.4) -------------------------------------------------------------------------

    // Break exception: only the count of the patient's bookings changed, because each record now needs a visit of its own (Q-131); the ownership check and its breaks are unchanged.
    [Fact]
    [Trait("Risk", "R-001")]
    [Trait("Risk", "R-002")]
    [Trait("Risk", "R-003")]
    [Trait("Risk", "R-004")]
    [Trait("Scenario", "F-10.4")]
    public async Task Patient_EveryResponse_ContainsNoOtherPatientsNameEmailOrDiagnosis()
    {
        var sweep = await PatientSweepAsync();

        Assert.Equal(SweepStatuses, sweep.Responses.Select(r => r.Status));
        // The ownership 403s are empty (R-004): they say nothing about whether B's item exists.
        Assert.Equal(Enumerable.Repeat("", Refused), sweep.Responses.TakeLast(Refused).Select(r => r.Body));
        var all = string.Join("\n", sweep.Responses.Select(r => r.Body));
        // Positive control (rule 4): the same search finds the caller's own name, e-mail and diagnosis.
        Assert.Contains(sweep.A.Name, all, StringComparison.Ordinal);
        Assert.Contains(sweep.A.Email, all, StringComparison.Ordinal);
        Assert.Contains(sweep.A.Diagnosis, all, StringComparison.Ordinal);
        Assert.DoesNotContain(sweep.B.Name, all, StringComparison.Ordinal);
        Assert.DoesNotContain(sweep.B.Email, all, StringComparison.Ordinal);
        Assert.DoesNotContain(sweep.B.Diagnosis, all, StringComparison.Ordinal);
        // Rule 5: the refused booking and cancellation changed nothing of B's.
        using var staff = Client(TestUser.Nurse());
        var bAppointments = await staff.GetFromJsonAsync<JsonElement>($"/api/Appointment?patientId={sweep.B.Id}", TestData.Json);
        // B has two: the booking and the visit of the record; the refused booking added none.
        Assert.Equal(2, bAppointments.GetArrayLength());
        var only = Assert.Single(bAppointments.EnumerateArray(), x => x.GetProperty("id").GetInt32() == sweep.B.AppointmentId);
        Assert.Equal("Scheduled", only.GetProperty("status").GetString());
    }

    // ---- Logs ----------------------------------------------------------------------------------------------------

    [Fact]
    [Trait("Risk", "R-006")]
    public async Task TokenValidation_EveryRefusedAndAcceptedToken_IsNotWrittenToTheLog()
    {
        var headers = TokenValidationTests.InvalidAuthorizationHeaders()
            .Select(row => TokenValidationTests.AuthorizationFor((string)row[0])).ToList();
        var valid = "Bearer " + TestTokenIssuer.Issue(TestUser.Admin());
        var sent = headers.Append(valid).ToList();
        _secrets.AddRange(sent.Where(h => h != null).Select(h => h!["Bearer ".Length..]));
        var statuses = new List<int>();

        foreach (var header in sent)
        {
            using var client = _factory.ClientWithAuthorization(header);
            statuses.Add((int)(await client.GetAsync("/api/Doctor")).StatusCode);
        }

        Assert.Equal(Enumerable.Repeat(401, headers.Count).Append(200), statuses);
        // Positive control: the refusals were logged with their reason, so there was something to search.
        Assert.Contains(_logs.Entries, e => e.Category == "Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler" && e.Exception != null);
        await AssertNoSecretInLogsAsync();
    }

    [Fact]
    [Trait("Risk", "R-005")]
    public async Task AuthorizationMatrix_EveryEndpointAndIdentity_WritesNoTokenToTheLog()
    {
        var cases = AuthorizationMatrix.Cases().ToList();
        var outcomes = new List<string>();

        foreach (var (row, identity, _) in cases)
        {
            using var client = Client(AuthorizationMatrix.UserFor(identity));
            using var request = new HttpRequestMessage(new HttpMethod(row.Method), row.Template.Replace("{id}", MissingId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
            request.Content = row.Method is "POST" or "PUT" ? new StringContent("{}", Encoding.UTF8, "application/json") : null;
            using var response = await client.SendAsync(request);
            outcomes.Add(Outcome((int)response.StatusCode));
        }

        Assert.Equal(cases.Select(c => c.Expected), outcomes); // rule 18: every refusal and every pass took its path
        await AssertNoSecretInLogsAsync();
    }

    [Fact]
    public async Task PatientSweep_WritesNoTokenOrPasswordToTheLog()
    {
        var sweep = await PatientSweepAsync();

        Assert.Equal(SweepStatuses, sweep.Responses.Select(r => r.Status)); // rule 18: every request took its path
        await AssertNoSecretInLogsAsync();
    }

    // ---- Helpers -------------------------------------------------------------------------------------------------

    private HttpClient Client(TestUser? user)
    {
        var client = _factory.ClientFor(user);
        if (client.DefaultRequestHeaders.Authorization?.Parameter is { } token)
            _secrets.Add(token);
        return client;
    }

    /// <summary>As AuthorizationMatrixTests: 401/403 are refusals; any other answer below 500 passed authorization.</summary>
    private static string Outcome(int status) => status switch
    {
        401 or 403 => status.ToString(CultureInfo.InvariantCulture),
        < 500 => "allowed",
        _ => "server error " + status.ToString(CultureInfo.InvariantCulture)
    };

    private async Task AssertNoSecretInLogsAsync()
    {
        // Rule 9: "Request finished" is logged after the client has its response; assert absence only when every
        // started request has finished.
        await _logs.WaitUntilAsync(
            e => e.Count(x => x.Category == Hosting && x.EventId.Id == RequestFinished) == e.Count(x => x.Category == Hosting && x.EventId.Id == RequestStarting),
            "every started request to log 'Request finished'", TimeSpan.FromSeconds(10));
        var entries = _logs.Entries;
        Assert.Contains(entries, e => e.Category == Hosting && e.EventId.Id == RequestFinished); // Information under Microsoft.AspNetCore is seen

        // The kind and where it was written, never the value (a password would otherwise reach the CI log). Assert.Empty
        // would cut each item before the category that names the control (rule 21).
        var findings = entries.SelectMany(e => Leaks.InLog(e.Text, _secrets).Select(f => $"{f.Kind} in [{e.Level}] {e.Category} ({e.EventId.Id})"))
            .Distinct(StringComparer.Ordinal).ToList();
        Assert.True(findings.Count == 0, "A token, token claims, a password or a known secret was written to the log: " + string.Join("; ", findings));

        // Positive control (rule 4): the same search, on the same channel, finds a token, its claims and the connection
        // string written at Debug under a Microsoft.AspNetCore category (configured to Warning), and a secret that is
        // only in a scope or only in an exception, so each part of an entry is searched.
        var token = TestTokenIssuer.Issue(TestUser.Admin());
        var inScope = "scopesecret" + Guid.NewGuid().ToString("N");
        var inException = "exceptionsecret" + Guid.NewGuid().ToString("N");
        _secrets.AddRange([token, inScope, inException]);
        var control = _factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.AspNetCore.LeakControl");
        control.LogDebug("Control Bearer {Token} {Claims} {ConnectionString}", token, Base64UrlEncoder.Decode(token.Split('.')[1]), _fixture.ConnectionString);
        using (control.BeginScope("Scope {Value}", inScope))
            control.LogDebug("Control line in a scope");
        control.LogDebug(new InvalidOperationException(inException), "Control line with an exception");
        var controls = _logs.Entries.Where(e => e.Category == "Microsoft.AspNetCore.LeakControl").ToList();
        Assert.Equal(3, controls.Count);
        Assert.Equal(["Bearer value", "JWT", "known secret", "password", "token claims"],
            Leaks.InLog(controls[0].Text, _secrets).Select(f => f.Kind).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal([new Leaks.Finding("known secret", inScope[..8] + "…")], Leaks.InLog(controls[1].Text, [inScope]));
        Assert.Equal([new Leaks.Finding("known secret", inException[..8] + "…")], Leaks.InLog(controls[2].Text, [inException]));
    }

    /// <summary>
    /// What the sweep gets: 200 for the patient's own data, their filtered lists and the catalogue (lists and items), 201
    /// for their own booking, 200 for cancelling their own appointment, then 403 for each of B's items and B's writes.
    /// </summary>
    private static readonly int[] SweepStatuses = [.. Enumerable.Repeat(200, 12), 201, 200, .. Enumerable.Repeat(403, 5)];

    private const int Refused = 5;

    private sealed record Person(int Id, string Name, string Email, string Diagnosis, int AppointmentId);

    private sealed record Sweep(Person A, Person B, IReadOnlyList<(int Status, string Body)> Responses);

    /// <summary>
    /// Patients A and B with an appointment and a record each; then A calls every endpoint the matrix lets a patient use
    /// (AuthorizationMatrix: own data, filtered lists, the catalogue, booking and cancelling) and B's items and writes.
    /// </summary>
    private async Task<Sweep> PatientSweepAsync()
    {
        var data = _data; // one per test: xUnit builds the class per test
        var (patientA, aId) = await data.LinkedPatientAsync();
        var (_, bId) = await data.LinkedPatientAsync();
        var (doctor, doctorId) = await data.LinkedDoctorAsync();
        var serviceId = await data.ServiceIdAsync();
        using var admin = data.Admin;
        using var department = await admin.PostAsJsonAsync("/api/Department", new { name = "Sweep " + Guid.NewGuid().ToString("N")[..8] }, TestData.Json);
        var departmentId = (await department.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var aDiagnosis = "Synthetic diagnosis " + Guid.NewGuid().ToString("N");
        var bDiagnosis = "Synthetic diagnosis " + Guid.NewGuid().ToString("N");
        var aAppointment = await data.CreateAppointmentAsync(aId, doctorId, daysAhead: 7);
        var bAppointment = await data.CreateAppointmentAsync(bId, doctorId, daysAhead: 8);
        var aRecord = await data.CreateSignedRecordAsync(doctor, aId, aDiagnosis);
        var bRecord = await data.CreateSignedRecordAsync(doctor, bId, bDiagnosis);
        using var staff = Client(TestUser.Nurse());
        var a = await staff.GetFromJsonAsync<JsonElement>($"/api/Patient/{aId}", TestData.Json); // independent oracle (rule 2)
        var b = await staff.GetFromJsonAsync<JsonElement>($"/api/Patient/{bId}", TestData.Json);
        using var client = Client(patientA);
        using var ownBooking = JsonContent.Create(new
        {
            patientId = aId, doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(21).AddHours(9), durationMinutes = 30
        }, options: TestData.Json);
        using var booking = JsonContent.Create(new
        {
            patientId = bId, doctorId, scheduledAt = DateTime.UtcNow.Date.AddDays(20).AddHours(9), durationMinutes = 30
        }, options: TestData.Json);

        (HttpMethod, string, HttpContent?)[] requests =
        [
            (HttpMethod.Get, "/api/User/me", null), (HttpMethod.Get, $"/api/Patient/{aId}", null),
            (HttpMethod.Get, $"/api/Appointment/{aAppointment}", null), (HttpMethod.Get, $"/api/MedicalRecord/{aRecord}", null),
            (HttpMethod.Get, $"/api/Appointment?patientId={bId}", null), (HttpMethod.Get, $"/api/MedicalRecord?patientId={bId}", null),
            (HttpMethod.Get, "/api/Doctor", null), (HttpMethod.Get, "/api/Service", null), (HttpMethod.Get, "/api/Department", null),
            (HttpMethod.Get, $"/api/Doctor/{doctorId}", null), (HttpMethod.Get, $"/api/Service/{serviceId}", null),
            (HttpMethod.Get, $"/api/Department/{departmentId}", null),
            (HttpMethod.Post, "/api/Appointment", ownBooking), (HttpMethod.Post, $"/api/Appointment/{aAppointment}/cancel", null),
            (HttpMethod.Get, $"/api/Patient/{bId}", null), (HttpMethod.Get, $"/api/Appointment/{bAppointment}", null),
            (HttpMethod.Get, $"/api/MedicalRecord/{bRecord}", null), (HttpMethod.Post, "/api/Appointment", booking),
            (HttpMethod.Post, $"/api/Appointment/{bAppointment}/cancel", null),
        ];
        var responses = new List<(int, string)>();
        foreach (var (method, path, content) in requests)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            using var response = await client.SendAsync(request);
            responses.Add(((int)response.StatusCode, await response.Content.ReadAsStringAsync()));
        }

        return new Sweep(
            new Person(aId, TestData.FullName(a), a.GetProperty("email").GetString()!, aDiagnosis, aAppointment),
            new Person(bId, TestData.FullName(b), b.GetProperty("email").GetString()!, bDiagnosis, bAppointment),
            responses);
    }

    /// <summary>Fails every business audit with internals in the message; user-sync audits pass (as in TransactionalWriteTests).</summary>
    private sealed class ThrowingAuditService(Data.ApplicationDbContext context, Services.Common.ICurrentUserContext user,
        TimeProvider time, ThrowingAuditService.Log log) : IAuditService
    {
        private readonly AuditService _inner = new(context, user, time);

        public sealed class Log(string marker)
        {
            public string Marker { get; } = marker;
            public ConcurrentQueue<(string Action, InvalidOperationException Exception)> Thrown { get; } = new();
        }

        public Task LogAsync(string action, string? entityType = null, object? entityId = null, object? details = null,
            bool success = true, CancellationToken cancellationToken = default)
        {
            if (action.StartsWith("User.", StringComparison.Ordinal))
                return _inner.LogAsync(action, entityType, entityId, details, success, cancellationToken);
            // What must never reach a client: SQL, connection details and a password.
            var exception = new InvalidOperationException(
                $"SELECT * FROM \"Patients\" WHERE \"Id\" = 1; Host=db.internal;Password={log.Marker}");
            log.Thrown.Enqueue((action, exception));
            throw exception;
        }

        public Task<IReadOnlyList<Domain.Dtos.AuditLogDto>> QueryAsync(AuditLogQuery query, CancellationToken cancellationToken = default) =>
            _inner.QueryAsync(query, cancellationToken);
    }
}
