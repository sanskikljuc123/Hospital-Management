using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// The catalogue actions each role sees, and the API's answer when a role sends one it may not use (UI_TEST_DESIGN
/// UI-NEG-04, UI-NEG-06, UI-SEC-03; R-067, R-005). The browser signs in as the user under test on the real Keycloak
/// page; the forced requests carry the token that browser holds, and the administrator's real token prepares, checks
/// and removes the data.
/// </summary>
[Binding]
public sealed class CatalogueRoleActionsSteps : IDisposable
{
    private static readonly string[] AcceptedAnswers =
    {
        "POST /api/Doctor 201", "PUT /api/Doctor/:id 200", "DELETE /api/Doctor/:id 204",
        "POST /api/Service 201", "PUT /api/Service/:id 200", "DELETE /api/Service/:id 204",
    };

    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioAccounts _accounts;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> _createdPaths = new(); // deleted after the scenario, doctors and patients first
    private readonly List<(string Request, HttpStatusCode Status, string Body)> _answers = new();
    private HospitalApi? _admin;
    private int _doctorId, _serviceId, _patientId;
    private JsonElement _doctorBefore, _serviceBefore, _patientBefore;

    public CatalogueRoleActionsSteps(BrowserSession browser, SignedInUser signedIn, ScenarioAccounts accounts)
    {
        _browser = browser;
        _signedIn = signedIn;
        _accounts = accounts;
    }

    private HospitalApi Admin => _admin ?? throw new InvalidOperationException("The administrator is not signed in.");
    private string DoctorLastName => $"E2E-Role-{_tag}";
    private string ServiceName => $"E2E role service {_tag}";
    private string PatientLastName => $"E2E Role Patient {_tag}";
    private string NewDoctorLastName => $"E2E-Forced-{_tag}";
    private string NewServiceName => $"E2E forced service {_tag}";

    // ---------- Arrange ----------

    // The doctor has no services and no patient uses the scenario's own service, so the administrator's own DELETE of both is
    // accepted (204): that is the positive control of the refusals. The patient is registered to a second service.
    [Given("the administrator has created a doctor, a service and a patient through the API")]
    public async Task CatalogueCreated()
    {
        await _signedIn.SignInAsync(Accounts.Admin);
        _admin = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        // The patient's service is one already there, when there is one: a service an archived patient uses cannot be
        // deleted, so every new one stays on the stack and fills the service pickers of later scenarios.
        var existing = (await GetAsync("/api/Service")).EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToArray();
        var patientServiceId = existing.Length > 0
            ? existing.Min()
            : await CreateAsync("/api/Service", new { name = $"E2E role patient service {_tag}", description = "E2E" });
        _serviceId = await CreateAsync("/api/Service", new { name = ServiceName, description = "E2E" });
        _doctorId = await CreateAsync("/api/Doctor", new
        {
            firstName = "Before", lastName = DoctorLastName, address = "1 Test Street", birthday = "1980-01-02",
            serviceIds = Array.Empty<int>(), email = $"e2e.role.doctor.{_tag}@hospital.test", employeeNumber = $"E2E-R{_tag}",
        });
        _patientId = await CreateAsync("/api/Patient", new
        {
            firstName = "E2E", dateOfBirth = "1985-05-20", phone = "+447700900100", lastName = PatientLastName,
            email = $"e2e.role.patient.{_tag}@hospital.test", serviceId = patientServiceId,
        });
        _doctorBefore = await GetAsync($"/api/Doctor/{_doctorId}");
        _serviceBefore = await GetAsync($"/api/Service/{_serviceId}");
        _patientBefore = await GetAsync($"/api/Patient/{_patientId}");
    }

    [Given("a new patient account with no patient record")]
    public Task PatientAccount() =>
        // No patient has this email, so the first sign-in links the account to nothing (Q-105).
        _accounts.CreatePatientAccountAsync($"e2e.norecord.{_tag}@hospital.test");

    // ---------- What the pages offer (R-067) ----------

    [Then("the catalogue pages offer exactly these actions")]
    public async Task PagesOfferExactly(DataTable table)
    {
        await _signedIn.ExpectShownAsync(); // rule 18: the browser is the user the scenario names
        var expected = table.Rows.Select(r => (Page: r["page"], Above: Names(r["above the list"]), Row: Names(r["on the row"]))).ToList();
        Assert.NotEmpty(expected); // rule 7: the loop below checks something
        var actual = new List<(string Page, string[] Above, string[] Row)>();
        foreach (var (pageName, _, _) in expected)
        {
            var (page, rowText) = pageName switch
            {
                "Doctors" => (CataloguePage.Doctors(_browser.Page), DoctorLastName),
                "Services" => (CataloguePage.Services(_browser.Page), ServiceName),
                "Patients" => (CataloguePage.Patients(_browser.Page), PatientLastName),
                _ => throw new ArgumentException($"Unknown page \"{pageName}\"", nameof(table)),
            };
            await page.OpenAsync();
            var row = page.Row(rowText);
            // Precondition (rule 18): the scenario's own record is listed, so its row's buttons can be read.
            await Assertions.Expect(row).ToBeVisibleAsync();
            actual.Add((pageName, await ButtonsAboveTheListAsync(), await ButtonNamesAsync(row.GetByRole(AriaRole.Button))));
        }
        // Every page is compared before the step fails, and the message names each page that differs with both lists
        // in full (rule 19). An allowlist: a button not in the table fails as well as a missing one (rule 4).
        var differences = Describe(expected).Zip(Describe(actual), (e, a) => e == a ? null : $"expected {e}\n  but was {a}")
            .OfType<string>().ToArray();
        Assert.True(differences.Length == 0, string.Join("\n", differences));
    }

    // ---------- Forced requests (R-005) ----------

    [When("they send POST, PUT and DELETE to \\/api\\/Doctor and \\/api\\/Service with the token their browser holds")]
    public async Task ForceCatalogueWrites()
    {
        await _signedIn.ExpectShownAsync();
        using var api = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        // Bodies the API accepts from an administrator (the positive-control scenario), so a 403 is the role check's,
        // not validation's (rule 21).
        await SendAsync("POST /api/Doctor", () => api.PostTextAsync("/api/Doctor", new
        {
            firstName = "Forced", lastName = NewDoctorLastName, serviceIds = Array.Empty<int>(),
            email = $"e2e.forced.doctor.{_tag}@hospital.test", employeeNumber = $"E2E-F{_tag}",
        }));
        await SendAsync("PUT /api/Doctor/:id", () => api.PutTextAsync($"/api/Doctor/{_doctorId}", WithChanged(_doctorBefore, "firstName", "Forced")));
        await SendAsync("DELETE /api/Doctor/:id", () => api.DeleteTextAsync($"/api/Doctor/{_doctorId}"));
        await SendAsync("POST /api/Service", () => api.PostTextAsync("/api/Service", new { name = NewServiceName, description = "Forced" }));
        await SendAsync("PUT /api/Service/:id", () => api.PutTextAsync($"/api/Service/{_serviceId}", WithChanged(_serviceBefore, "description", "Forced")));
        await SendAsync("DELETE /api/Service/:id", () => api.DeleteTextAsync($"/api/Service/{_serviceId}"));
    }

    [When("they send DELETE \\/api\\/Patient\\/:id for the patient with the token their browser holds")]
    public async Task ForcePatientArchive()
    {
        await _signedIn.ExpectShownAsync();
        using var api = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        await SendAsync("DELETE /api/Patient/:id", () => api.DeleteTextAsync($"/api/Patient/{_patientId}"));
    }

    [Then("the six requests are answered 201, 200 and 204 for the doctor and 201, 200 and 204 for the service")]
    public void AllAccepted() =>
        Assert.Equal(AcceptedAnswers, _answers.Select(a => $"{a.Request} {(int)a.Status}"));

    [Then("each of the six requests is answered 403 with an empty body")]
    public void AllRefused()
    {
        Assert.Equal(6, _answers.Count); // precondition: every request was sent
        AssertRefusedWithEmptyBody();
    }

    [Then("the request is answered 403 with an empty body")]
    public void Refused()
    {
        Assert.Single(_answers);
        AssertRefusedWithEmptyBody();
    }

    // Positive control for the refusals' "no new doctor or service" (rule 4): the same name filter finds both here.
    [Then("the administrator finds the new doctor and the new service, and neither of the two deleted")]
    public async Task AdministratorFindsTheChanges()
    {
        Assert.Single(await DoctorsNamedAsync(NewDoctorLastName));
        Assert.Single(await ServicesNamedAsync(NewServiceName));
        // Assertion rule 21 exception: the 404 is the outcome asserted (the record is gone), not a refusal with a reason.
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.GetAsync($"/api/Doctor/{_doctorId}")).Status);
        // Assertion rule 21 exception: as above, for the deleted service.
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.GetAsync($"/api/Service/{_serviceId}")).Status);
    }

    [Then("the administrator finds the doctor and the service unchanged, and no new doctor or service")]
    public async Task AdministratorFindsNothingChanged()
    {
        Assert.Equal(_doctorBefore.GetRawText(), (await GetAsync($"/api/Doctor/{_doctorId}")).GetRawText());
        Assert.Equal(_serviceBefore.GetRawText(), (await GetAsync($"/api/Service/{_serviceId}")).GetRawText());
        Assert.Empty(await DoctorsNamedAsync(NewDoctorLastName));
        Assert.Empty(await ServicesNamedAsync(NewServiceName));
    }

    [Then("the administrator finds the patient active and unchanged")]
    public async Task AdministratorFindsThePatientActive()
    {
        var after = await GetAsync($"/api/Patient/{_patientId}");
        // The active list is the one an archive leaves the patient out of (F-02.12).
        var (status, active) = await Admin.GetAsync("/api/Patient");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(active.EnumerateArray(), p => p.GetProperty("id").GetInt32() == _patientId);
        Assert.Equal(_patientBefore.GetRawText(), after.GetRawText());
    }

    // ---------- Helpers ----------

    private void AssertRefusedWithEmptyBody()
    {
        // The role check answers 403 with no body (R-017); a 403 with a reason, or a 400 or 404, comes from another
        // check (rule 21). One comparison, so a failure lists every answer (rule 19).
        Assert.Equal(_answers.Select(a => $"{a.Request} 403 \"\""), _answers.Select(a => $"{a.Request} {(int)a.Status} \"{a.Body}\""));
    }

    private async Task SendAsync(string request, Func<Task<(HttpStatusCode Status, string Body)>> send)
    {
        var (status, body) = await send();
        _answers.Add((request, status, body));
        // Anything a broken check let through is removed after the scenario too.
        if (status == HttpStatusCode.Created && request.StartsWith("POST", StringComparison.Ordinal))
        {
            var id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetInt32();
            _createdPaths.Add($"{request["POST ".Length..]}/{id}");
        }
    }

    /// <summary>The stored record as a PUT body with one field changed: the PUT replaces every field (R-059).</summary>
    private static Dictionary<string, object?> WithChanged(JsonElement before, string field, string value)
    {
        var body = before.EnumerateObject().Where(p => p.Name != "id")
            .ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal);
        Assert.Contains(field, body.Keys);
        body[field] = value;
        return body;
    }

    private async Task<JsonElement[]> DoctorsNamedAsync(string lastName) =>
        (await GetAsync("/api/Doctor")).EnumerateArray().Where(d => d.GetProperty("lastName").GetString() == lastName).ToArray();

    private async Task<JsonElement[]> ServicesNamedAsync(string name) =>
        (await GetAsync("/api/Service")).EnumerateArray().Where(s => s.GetProperty("name").GetString() == name).ToArray();

    /// <summary>
    /// The buttons of the page's main area that are not in a table row: the "Add a new …" button and the search box's
    /// own button. The search button is shown to every role (it searches nothing yet, UI_TEST_DESIGN D-10) and is left
    /// out by its name; every other button counts.
    /// </summary>
    private async Task<string[]> ButtonsAboveTheListAsync()
    {
        var all = _browser.Page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Button);
        var names = await all.EvaluateAllAsync<string[]>(
            "els => els.filter(e => !e.closest('tr')).map(e => (e.getAttribute('aria-label') || e.textContent || e.querySelector('[aria-label]')?.getAttribute('aria-label') || '').trim())");
        return names.Where(n => n != "search").ToArray();
    }

    /// <summary>The accessible name of each button: its aria-label (the row's icon buttons) or its text.</summary>
    private static Task<string[]> ButtonNamesAsync(ILocator buttons) =>
        buttons.EvaluateAllAsync<string[]>("els => els.map(e => (e.getAttribute('aria-label') || e.textContent || '').trim())");

    private static string[] Names(string cell) =>
        cell.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string[] Describe(IEnumerable<(string Page, string[] Above, string[] Row)> pages) =>
        pages.Select(p => $"{p.Page}: above the list [{string.Join(", ", p.Above)}], on the row [{string.Join(", ", p.Row)}]").ToArray();

    private async Task<int> CreateAsync(string path, object body)
    {
        var (status, created) = await Admin.PostAsync(path, body);
        Assert.Equal(HttpStatusCode.Created, status);
        var id = created.GetProperty("id").GetInt32();
        _createdPaths.Add($"{path}/{id}");
        return id;
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        var (status, body) = await Admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    [AfterScenario]
    public async Task DeleteCreatedDataAsync()
    {
        if (_admin == null) return;
        // Doctors and patients before services: the API refuses (409) to delete a service still in use. Deleting a
        // patient archives it (Q-094), so its service stays in use and is kept: the E2E stack starts empty on every run.
        var order = new[] { "/api/Doctor/", "/api/Patient/", "/api/Service/" };
        // Assertion rule 18 exception: clean-up of synthetic data; a record the scenario already deleted answers 404, a
        // service still in use 409, and a failure here would hide the scenario's own result.
        foreach (var path in _createdPaths.OrderBy(p => Array.FindIndex(order, o => p.StartsWith(o, StringComparison.Ordinal))))
            await _admin.DeleteAsync(path);
    }

    public void Dispose() => _admin?.Dispose();
}
