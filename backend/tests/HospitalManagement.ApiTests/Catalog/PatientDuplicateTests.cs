using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace HospitalManagement.ApiTests.Catalog;

/// <summary>
/// R-049: one patient per email (RISK_REGISTER Q-053, Q-054, Q-055, Q-056; BUSINESS_FLOWS F-02.2, F-02.3, F-02.7,
/// F-02.8). The 409 is ProblemDetails with a generic message, the same `detail` from the service check and the unique
/// index; nothing is saved, changed or audited; no log line holds the email or name (R-017). Own host with a log
/// capture, on the shared database.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Contracts")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Disposed in IAsyncLifetime.DisposeAsync, which the analyzer does not see")]
public class PatientDuplicateTests : IAsyncLifetime
{
    private const string Hosting = "Microsoft.AspNetCore.Hosting.Diagnostics";
    private const int RequestStarting = 1, RequestFinished = 2;
    // Q-056. Pinned on purpose: an echo of the email or an id must fail (rules 2, 11).
    private const string DuplicateDetail = "A patient with this email is already registered.";

    private readonly ApiFixture _fixture;
    private readonly LogCapture _logs = new();
    private readonly List<string> _secrets = new();
    private ApiFactory _factory = null!;
    private TestData _data = null!;

    public PatientDuplicateTests(ApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        _factory = new ApiFactory(_fixture.ConnectionString, _logs.Register);
        _data = new TestData(_factory);
        _secrets.Add(_fixture.ConnectionString);
        _secrets.Add(new NpgsqlConnectionStringBuilder(_fixture.ConnectionString).Password!);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync(); // no appointments, so no notifications to remove

    // ---------- Create (F-02.3) ----------

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.3")]
    public async Task CreatePatient_EmailOfAnotherPatient_Returns409ProblemDetails_AndStoresNothing()
    {
        var existingId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var existing = await PatientAsync(admin, existingId);
        var email = existing.GetProperty("email").GetString()!;
        var newName = $"Second Registration {Tag()}";
        var nurseUser = TestUser.Nurse();
        using var nurse = _factory.ClientFor(nurseUser);

        var response = await nurse.PostAsJsonAsync("/api/Patient", await BodyAsync(newName, email), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(DuplicateDetail, problem.GetProperty("detail").GetString());
        var patients = await AllPatientsAsync(admin);
        Assert.Equal(existingId, Assert.Single(patients, p => p.GetProperty("email").GetString() == email).GetProperty("id").GetInt32());
        Assert.DoesNotContain(patients, p => TestData.FullName(p) == newName);
        Assert.Equal(existing.GetRawText(), (await PatientAsync(admin, existingId)).GetRawText());
        // Positive control for this query: PatientWriteAccessTests.CreatePatient_AsAdminOrNurse_Returns201_AndStoresThePatient.
        Assert.Empty((await CreatedByAsync(admin, nurseUser)).EnumerateArray());
    }

    [Theory]
    [InlineData("upper")]
    [InlineData("spaces")]
    [InlineData("both")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.3")]
    public async Task CreatePatient_EmailOfAnotherPatientInOtherCaseOrWithSpaces_Returns409(string shape)
    {
        using var admin = _data.Admin;
        var existingId = await _data.CreatePatientAsync();
        var email = (await PatientAsync(admin, existingId)).GetProperty("email").GetString()!;
        var newName = $"Variant Registration {Tag()}";
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        var response = await nurse.PostAsJsonAsync("/api/Patient", await BodyAsync(newName, Variant(shape, email)), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(DuplicateDetail, problem.GetProperty("detail").GetString());
        var patients = await AllPatientsAsync(admin);
        Assert.Contains(patients, p => p.GetProperty("id").GetInt32() == existingId); // the list is read (rule 4)
        Assert.DoesNotContain(patients, p => TestData.FullName(p) == newName);
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.3")]
    public async Task CreatePatient_EmailWithCapitalsAndSpaces_IsStoredTrimmedAndLowerCased()
    {
        var tag = Tag(); // lower-case hex, so the expected value below is a literal pattern
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        var response = await nurse.PostAsJsonAsync("/api/Patient",
            await BodyAsync($"Mixed Case {tag}", $"  Mixed.{tag}@Hospital.TEST "), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        using var admin = _data.Admin;
        Assert.Equal($"mixed.{tag}@hospital.test", (await PatientAsync(admin, id)).GetProperty("email").GetString());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.2")]
    public async Task CreatePatient_WithoutEmail_Returns400WithAnEmailError_AndStoresNothing(string shape)
    {
        var controlId = await _data.CreatePatientAsync(); // the list read below is shown to find a patient (rule 4)
        var name = $"No Email {Tag()}";
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        var response = await nurse.PostAsJsonAsync("/api/Patient", await BodyWithoutEmailAsync(name, shape), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, _secrets);
        var errors = problem.GetProperty("errors");
        Assert.Equal(["Email"], errors.EnumerateObject().Select(e => e.Name));
        // Assertion rule 16 exception: for "" and "   " [EmailAddress] may add a second message next to [Required]'s.
        Assert.Contains("The Email field is required.", errors.GetProperty("Email").EnumerateArray().Select(m => m.GetString()));
        using var admin = _data.Admin;
        var patients = await AllPatientsAsync(admin);
        Assert.Contains(patients, p => p.GetProperty("id").GetInt32() == controlId);
        Assert.DoesNotContain(patients, p => TestData.FullName(p) == name);
    }

    // ---------- Update (F-02.2, F-02.7) ----------

    [Theory]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.2")]
    public async Task UpdatePatient_WithoutEmail_Returns400_AndKeepsTheStoredEmail(string shape)
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var before = (await PatientAsync(admin, patientId)).GetRawText();
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}",
            await BodyWithoutEmailAsync($"No Email {Tag()}", shape), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, _secrets);
        Assert.Equal(["Email"], problem.GetProperty("errors").EnumerateObject().Select(e => e.Name));
        Assert.Equal(before, (await PatientAsync(admin, patientId)).GetRawText());
        Assert.Equal(new[] { "Patient.Created" }, await ActionsForAsync(admin, patientId));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("upper")]
    [InlineData("spaces")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.7")]
    public async Task UpdatePatient_ToAnotherPatientsEmail_Returns409_AndBothPatientsUnchanged(string shape)
    {
        var otherId = await _data.CreatePatientAsync();
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var other = (await PatientAsync(admin, otherId)).GetRawText();
        var before = (await PatientAsync(admin, patientId)).GetRawText();
        var otherEmail = (await PatientAsync(admin, otherId)).GetProperty("email").GetString()!;

        // Q-073: only Admin changes an email, so the duplicate answer is an administrator's (a nurse gets 403: UpdatePatient_AsNurse_ToAnotherPatientsEmail_Returns403WithEmptyBody_NotTheDuplicate409).
        var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}",
            await BodyAsync($"Renamed {Tag()}", Variant(shape, otherEmail)), TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(DuplicateDetail, problem.GetProperty("detail").GetString());
        Assert.Equal((before, other), ((await PatientAsync(admin, patientId)).GetRawText(), (await PatientAsync(admin, otherId)).GetRawText()));
        // Positive control for this query: CatalogTests.PatientChanges_AreAudited_WithoutPersonalData finds Patient.Updated.
        Assert.Equal(new[] { "Patient.Created" }, await ActionsForAsync(admin, patientId));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("upper")]
    [InlineData("spaces")]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.7")]
    public async Task UpdatePatient_KeepingOwnEmail_Returns200_AndStoresTheNewName(string shape)
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var email = (await PatientAsync(admin, patientId)).GetProperty("email").GetString()!;
        var newName = $"Renamed {Tag()}";
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}", await BodyAsync(newName, Variant(shape, email)), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await PatientAsync(admin, patientId);
        Assert.Equal((newName, email), (TestData.FullName(stored), stored.GetProperty("email").GetString()));
    }

    // ---------- The database decides (F-02.8) ----------

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.8")]
    public async Task CreatePatient_DuplicateCommittedWhileTheRequestWaits_IsRefusedByTheDatabase_With409TheSameTextAndNoPersonalDataInLogs()
    {
        var tag = Tag();
        var email = $"race.{tag}@hospital.test";
        var sent = $" RACE.{tag}@Hospital.Test";
        var heldName = $"Race First {tag}";
        var secondName = $"Race Second {tag}";
        var serviceId = await _data.ServiceIdAsync();
        var nurseUser = TestUser.Nurse();
        using var nurse = _factory.ClientFor(nurseUser);
        Assert.Equal(HttpStatusCode.OK, (await nurse.GetAsync("/api/User/me")).StatusCode); // provisioning done before the race
        await using var holder = new NpgsqlConnection(_fixture.ConnectionString);
        await holder.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        // The same person registered by another request that has not committed yet: the service's check cannot see it.
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO "Patients" ("FirstName", "LastName", "DateOfBirth", "Phone", "Email", "ServiceId")
            VALUES (@first, @last, DATE '1985-05-20', '+447700900100', @email, @service)
            """,
            holder, transaction))
        {
            var (first, last) = TestData.SplitName(heldName);
            insert.Parameters.AddWithValue("first", first);
            insert.Parameters.AddWithValue("last", last);
            insert.Parameters.AddWithValue("email", email);
            insert.Parameters.AddWithValue("service", serviceId);
            await insert.ExecuteNonQueryAsync();
        }

        var pending = nurse.PostAsJsonAsync("/api/Patient",
            TestData.NewPatient(secondName, sent, serviceId), TestData.Json);
        await WaitUntilBlockedByAsync(holder.ProcessID, TimeSpan.FromSeconds(10));
        await transaction.CommitAsync();
        var response = await pending;

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict, _secrets);
        Assert.Equal(DuplicateDetail, problem.GetProperty("detail").GetString()); // the same text as the service check (Q-054)
        // Precondition (rule 18): the unique index, not the service, refused it.
        var logged = Assert.Single(_logs.Entries, e => e.Category == "api.Infrastructure.DbUpdateExceptionHandler");
        Assert.Equal(LogLevel.Warning, logged.Level);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(logged.Exception?.InnerException).SqlState);
        using var admin = _data.Admin;
        var patients = await AllPatientsAsync(admin);
        Assert.Equal(heldName, TestData.FullName(Assert.Single(patients, p => p.GetProperty("email").GetString() == email)));
        Assert.DoesNotContain(patients, p => TestData.FullName(p) == secondName);
        Assert.Empty((await CreatedByAsync(admin, nurseUser)).EnumerateArray());
        await AssertNoPersonalDataInLogsAsync([email, sent.Trim(), heldName, secondName]);
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.3")]
    public async Task CreatePatient_EmailOfAnotherPatient_LeavesNoPersonalDataInTheLogs()
    {
        var existingId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var existing = await PatientAsync(admin, existingId);
        var email = existing.GetProperty("email").GetString()!;
        var newName = $"Logged Registration {Tag()}";
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        var sent = email.ToUpperInvariant();

        var response = await nurse.PostAsJsonAsync("/api/Patient", await BodyAsync(newName, sent), TestData.Json);

        // Precondition (rule 18): refused as the duplicate, not for another reason.
        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict, "A patient with this email is already registered.");
        // Rule 5: the refused registration stored nobody; the existing patient shows that the list is read (rule 4).
        var patients = (await admin.GetFromJsonAsync<JsonElement>("/api/Patient", TestData.Json)).EnumerateArray().ToList();
        Assert.Contains(patients, p => p.GetProperty("id").GetInt32() == existingId);
        Assert.DoesNotContain(patients, p => TestData.FullName(p) == newName);
        // Both the stored and the sent form: Leaks.InLog compares case-sensitively.
        await AssertNoPersonalDataInLogsAsync([email, sent, TestData.FullName(existing), newName]);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("upper")]
    [InlineData("spaces")]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsNurse_ToAnotherPatientsEmail_Returns403WithEmptyBody_NotTheDuplicate409(string shape)
    {
        var otherId = await _data.CreatePatientAsync();
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var other = (await PatientAsync(admin, otherId)).GetRawText();
        var before = (await PatientAsync(admin, patientId)).GetRawText();
        var body = await BodyAsync($"Renamed {Tag()}", Variant(shape, (await PatientAsync(admin, otherId)).GetProperty("email").GetString()!));
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // Q-073: nothing about the other patient's email
        // Precondition (rule 18): the email is another patient's; the same body from an administrator is the duplicate 409.
        await ErrorBody.AssertRefusedAsync(await admin.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json),
            HttpStatusCode.Conflict, "A patient with this email is already registered.");
        Assert.Equal((before, other), ((await PatientAsync(admin, patientId)).GetRawText(), (await PatientAsync(admin, otherId)).GetRawText()));
        Assert.Equal(new[] { "Patient.Created" }, await ActionsForAsync(admin, patientId));
    }

    [Fact]
    [Trait("Risk", "R-017")]
    [Trait("Risk", "R-008")]
    [Trait("Scenario", "F-02.11")]
    public async Task UpdatePatient_EmailOfLinkedPatient_LeavesNoPersonalDataInTheLogs()
    {
        var (account, patientId) = await _data.LinkedPatientAsync();
        using var admin = _data.Admin;
        var current = await PatientAsync(admin, patientId);
        var newEmail = $"changed.{Tag()}@hospital.test";

        var response = await admin.PutAsJsonAsync($"/api/Patient/{patientId}", TestData.PatientBody(current, email: newEmail), TestData.Json);

        // Precondition (rule 18): refused as linked, not as a duplicate.
        await ErrorBody.AssertRefusedAsync(response, HttpStatusCode.Conflict,
            "The email of a patient who is linked to an account cannot be changed. Remove the link first.");
        Assert.Equal(current.GetRawText(), (await PatientAsync(admin, patientId)).GetRawText()); // rule 5: nothing changed
        Assert.Equal(new[] { "Patient.Created" }, await ActionsForAsync(admin, patientId)); // and nothing audited
        await AssertNoPersonalDataInLogsAsync([account.Email!, newEmail, TestData.FullName(current)]);
    }

    /// <summary>
    /// No entry at any level holds one of the values (R-017, Q-047). Waits until every started request has logged
    /// "Request finished" (rule 9); the positive control for the search is DataExposureTests' control lines.
    /// </summary>
    private async Task AssertNoPersonalDataInLogsAsync(string[] values)
    {
        await _logs.WaitUntilAsync(
            e => e.Count(x => x.Category == Hosting && x.EventId.Id == RequestFinished) == e.Count(x => x.Category == Hosting && x.EventId.Id == RequestStarting),
            "every started request to log 'Request finished'", TimeSpan.FromSeconds(10));
        var entries = _logs.Entries;
        Assert.Contains(entries, e => e.Category == Hosting && e.EventId.Id == RequestFinished); // the capture sees this host
        var findings = entries.SelectMany(e => Leaks.InLog(e.Text, values).Select(f => $"{f.Kind} '{f.Match}' in {e}")).ToList();
        Assert.Empty(findings);
    }

    /// <summary>Waits until a backend is blocked by the holder's transaction; fails with what it saw (rule 9).</summary>
    private async Task WaitUntilBlockedByAsync(int holderPid, TimeSpan timeout)
    {
        await using var probe = new NpgsqlConnection(_fixture.ConnectionString);
        await probe.OpenAsync();
        var stopAt = DateTime.UtcNow + timeout;
        var blocked = 0;
        while (blocked == 0 && DateTime.UtcNow < stopAt)
        {
            await using var query = new NpgsqlCommand(
                "SELECT count(*)::int FROM pg_stat_activity WHERE @holder = ANY(pg_blocking_pids(pid))", probe);
            query.Parameters.AddWithValue("holder", holderPid);
            blocked = (int)(await query.ExecuteScalarAsync())!;
            if (blocked == 0) await Task.Delay(50); // poll interval of a condition wait with a deadline, not a fixed wait
        }
        // Assertion rule 16 exception: a wait condition, not the result; the request's outcome is asserted exactly by the test.
        Assert.True(blocked > 0, $"Waited {timeout.TotalSeconds:0} s for the registration to wait on the uncommitted patient " +
                                 "with the same email; no request was blocked (is there a unique index on the email?)");
    }

    private static string Variant(string shape, string email) => shape switch
    {
        "exact" => email,
        "upper" => email.ToUpperInvariant(),
        "spaces" => "  " + email + " ",
        "both" => " " + email.ToUpperInvariant() + "  ",
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    private async Task<object> BodyAsync(string userName, string email) =>
        TestData.NewPatient(userName, email, await _data.ServiceIdAsync());

    private async Task<Dictionary<string, object?>> BodyWithoutEmailAsync(string userName, string shape)
    {
        var (firstName, lastName) = TestData.SplitName(userName);
        var body = new Dictionary<string, object?>
        {
            ["firstName"] = firstName, ["lastName"] = lastName, ["dateOfBirth"] = TestData.DateOfBirth, ["phone"] = TestData.Phone,
            ["serviceId"] = await _data.ServiceIdAsync()
        };
        switch (shape)
        {
            case "missing": break;
            case "null": body["email"] = null; break;
            case "empty": body["email"] = ""; break;
            case "whitespace": body["email"] = "   "; break;
            default: throw new ArgumentOutOfRangeException(nameof(shape));
        }
        return body;
    }

    private static async Task<JsonElement> PatientAsync(HttpClient admin, int id) =>
        await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{id}", TestData.Json);

    private static async Task<List<JsonElement>> AllPatientsAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/Patient", TestData.Json)).EnumerateArray().ToList();

    private static async Task<JsonElement> CreatedByAsync(HttpClient admin, TestUser user) =>
        await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=Patient.Created&userId={Uri.EscapeDataString(user.Subject)}", TestData.Json);

    private static async Task<string[]> ActionsForAsync(HttpClient admin, int patientId) =>
        (await admin.GetFromJsonAsync<JsonElement>($"/api/AuditLog?entityType=Patient&entityId={patientId}", TestData.Json))
            .EnumerateArray().Select(e => e.GetProperty("action").GetString()!).ToArray();

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
}
