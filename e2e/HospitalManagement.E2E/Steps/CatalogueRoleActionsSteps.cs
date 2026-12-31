using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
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
public sealed class CatalogueRoleActionsSteps
{
    private const string SearchButton = "search"; // the accessible name of the search box's button

    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly List<string> _createdPaths = new(); // deleted after the scenario, doctors and patients first
    private readonly Dictionary<string, int> _services = new(); // by the name in the text
    private readonly Dictionary<string, JsonElement> _before = new(); // what the API stored before the requests, by path
    private readonly List<(string Request, HttpStatusCode Status, string Body)> _answers = new();
    private Person? _sender;

    public CatalogueRoleActionsSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis)
    {
        _browser = browser;
        _signedIn = signedIn;
        _people = people;
        _apis = apis;
    }

    private HospitalApi Admin => _apis.Of(Person.Administrator);
    private string OnScreen(string serviceName) => $"{serviceName} {_people.Code}";
    private string NewDoctorLastName => $"Forced {_people.Code}";
    private string NewServiceName => $"Forced service {_people.Code}";

    // ---------- Arrange ----------

    [Given("{person} has added {string} to the list of services")]
    public async Task ServiceAdded(Person administrator, string name)
    {
        var (status, service) = await _apis.Of(administrator).PostAsync("/api/Service",
            new { name = OnScreen(name), description = "E2E" });
        Assert.Equal(HttpStatusCode.Created, status);
        _services[name] = service.GetProperty("id").GetInt32();
        _createdPaths.Add($"/api/Service/{_services[name]}");
    }

    // ---------- What the pages offer (R-067) ----------

    [When("{person} opens the Doctors page")]
    public Task OpenDoctors(Person person) => OpenAsync(person, CataloguePage.Doctors(_browser.Page));

    [When("{person} opens the Services page")]
    public Task OpenServices(Person person) => OpenAsync(person, CataloguePage.Services(_browser.Page));

    [When("{person} opens the Patients page")]
    public Task OpenPatients(Person person) => OpenAsync(person, CataloguePage.Patients(_browser.Page));

    private async Task OpenAsync(Person person, CataloguePage page)
    {
        await _signedIn.ExpectAsync(person);
        await page.OpenAsync();
    }

    [Then("^the only button above the list of (doctors|services|patients) is the search button$")]
    public Task OnlySearchAbove(string list) => ButtonsAboveAsync(list, SearchButton);

    [Then("^the only buttons above the list of (doctors|services|patients) are the search button and \"([^\"]+)\"$")]
    public Task ButtonsAbove(string list, string button) => ButtonsAboveAsync(list, SearchButton, button);

    // An allowlist: a button not in the text fails as well as a missing one (rule 4).
    private async Task ButtonsAboveAsync(string list, params string[] expected)
    {
        await Assertions.Expect(_browser.Page.GetByRole(AriaRole.Row).Nth(1)).ToBeVisibleAsync(); // rule 18: the list is there
        Assert.Equal($"above the list of {list}: {Sorted(expected)}", $"above the list of {list}: {Sorted(await ButtonsAboveTheListAsync())}");
    }

    [Then("^the only buttons? next to (.+) (?:is|are) (\"View\".*)$")]
    public async Task ButtonsNextTo(string who, string buttons)
    {
        var service = who.StartsWith('"') ? who.Trim('"') : null;
        var row = _browser.Page.GetByRole(AriaRole.Row).Filter(new()
        {
            HasText = service != null ? OnScreen(service) : _people.LastName(Person.Parse(who)),
        });
        // Precondition (rule 18): the scenario's own record is listed, so its row's buttons can be read.
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await Assertions.Expect(row).ToBeVisibleAsync();
        var expected = Regex.Matches(buttons, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal($"next to {who}: {string.Join(", ", expected)}",
            $"next to {who}: {string.Join(", ", await ButtonNamesAsync(row.GetByRole(AriaRole.Button)))}");
    }

    private static string Sorted(IEnumerable<string> names) => string.Join(", ", names.Order(StringComparer.Ordinal));

    // ---------- Requests without the buttons (R-005) ----------

    [When("{person} sends these requests straight to the server, without the buttons")]
    [When("{person} sends this request straight to the server, without the button")]
    public async Task SendRequests(Person sender, DataTable table)
    {
        _sender = sender;
        _answers.Clear();
        var api = _apis.Of(sender);
        // The first line of the table is Reqnroll's header row; it is a request like the others.
        foreach (var (what, request) in table.Rows.Select(r => (r[0], r[1])).Prepend((table.Header.First(), table.Header.Last())))
            await SendAsync(api, what, request);
    }

    /// <summary>
    /// The bodies are ones the API accepts from an administrator (the positive-control scenario), so a 403 is the role
    /// check's, not validation's (rule 21).
    /// </summary>
    private async Task SendAsync(HospitalApi api, string what, string request)
    {
        switch (what, request)
        {
            case ("add a new doctor", "POST /api/Doctor"):
                await RecordAsync(request, api.PostTextAsync("/api/Doctor", new
                {
                    firstName = "New", lastName = NewDoctorLastName, serviceIds = Array.Empty<int>(),
                    email = $"e2e.forced.doctor.{_people.Code}@hospital.test", employeeNumber = $"E2E-F{_people.Code}",
                }));
                break;
            case ("add a new service", "POST /api/Service"):
                await RecordAsync(request, api.PostTextAsync("/api/Service", new { name = NewServiceName, description = "Forced" }));
                break;
            default:
                var (verb, name) = (what.Split(' ')[0], what[(what.IndexOf(' ') + 1)..]);
                var path = PathOf(name);
                if (request != $"{Verbs[verb]} {path[..path.LastIndexOf('/')]}/:id")
                    throw new InvalidOperationException($"The text says {request}, which is not how to {what}");
                if (!_before.ContainsKey(path)) _before[path] = await GetAsync(path);
                await RecordAsync(request, verb == "change"
                    ? api.PutTextAsync(path, WithChanged(_before[path], ChangedField(path), "Forced"))
                    : api.DeleteTextAsync(path));
                break;
        }
    }

    private static readonly Dictionary<string, string> Verbs = new() { ["change"] = "PUT", ["delete"] = "DELETE", ["archive"] = "DELETE" };

    private static string ChangedField(string path) => path.StartsWith("/api/Doctor/", StringComparison.Ordinal) ? "address" : "description";

    /// <summary>The API path of a doctor or patient ("doctor Ana Babic") or of a service (its name in quotes).</summary>
    private string PathOf(string name)
    {
        if (name.StartsWith('"')) return $"/api/Service/{_services[name.Trim('"')]}";
        var person = Person.Parse(name);
        return person.Role == "Doctor" ? $"/api/Doctor/{_people.DoctorId(person)}" : $"/api/Patient/{_people.PatientId(person)}";
    }

    [Then("^the server accepts them with the codes ([0-9, and]+)$")]
    public void Accepted(string codes) =>
        Assert.Equal(Regex.Matches(codes, "[0-9]+").Select(m => m.Value),
            _answers.Select(a => ((int)a.Status).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    [Then("all six requests of {person} are refused, without any explanation in the answer \\(403)")]
    public void AllRefused(Person sender) => AssertRefusedWithEmptyBody(sender, count: 6);

    [Then("the request of {person} is refused, without any explanation in the answer \\(403)")]
    public void Refused(Person sender) => AssertRefusedWithEmptyBody(sender, count: 1);

    // Positive control for the refusals' "no new doctor and no new service" (rule 4): the same name filter finds both here.
    [Then("{person} finds the new doctor and the new service")]
    public async Task FindsNew(Person administrator)
    {
        Assert.Equal(Person.Administrator, administrator);
        Assert.Single(await DoctorsNamedAsync(NewDoctorLastName));
        Assert.Single(await ServicesNamedAsync(NewServiceName));
    }

    [Then("{person} finds no new doctor and no new service")]
    public async Task FindsNothingNew(Person administrator)
    {
        Assert.Equal(Person.Administrator, administrator);
        Assert.Empty(await DoctorsNamedAsync(NewDoctorLastName));
        Assert.Empty(await ServicesNamedAsync(NewServiceName));
    }

    [Then("{person} finds {person} and {string} changed as sent")]
    public async Task FindsChanged(Person administrator, Person doctor, string service)
    {
        Assert.Equal(Person.Administrator, administrator);
        Assert.Equal("Forced", (await GetAsync(PathOf(doctor.ToString()))).GetProperty("address").GetString());
        Assert.Equal("Forced", (await GetAsync($"/api/Service/{_services[service]}")).GetProperty("description").GetString());
    }

    [Then("{person} finds {person} and {string} unchanged")]
    public async Task FindsUnchanged(Person administrator, Person doctor, string service)
    {
        Assert.Equal(Person.Administrator, administrator);
        var (doctorPath, servicePath) = (PathOf(doctor.ToString()), $"/api/Service/{_services[service]}");
        Assert.Equal(_before[doctorPath].GetRawText(), (await GetAsync(doctorPath)).GetRawText());
        Assert.Equal(_before[servicePath].GetRawText(), (await GetAsync(servicePath)).GetRawText());
    }

    [Then("{person} no longer finds {person} or {string} \\(404)")]
    public async Task FindsNeither(Person administrator, Person doctor, string service)
    {
        // Assertion rule 21 exception: the 404 is the outcome asserted (the record is gone), not a refusal with a reason.
        Assert.Equal(HttpStatusCode.NotFound, (await _apis.Of(administrator).GetAsync(PathOf(doctor.ToString()))).Status);
        // Assertion rule 21 exception: as above, for the deleted service.
        Assert.Equal(HttpStatusCode.NotFound, (await _apis.Of(administrator).GetAsync($"/api/Service/{_services[service]}")).Status);
    }

    [Then("{person} finds {person} in the list of patients and unchanged")]
    public async Task FindsThePatientActive(Person administrator, Person patient)
    {
        // The active list is the one an archive leaves the patient out of (F-02.12).
        var (status, active) = await _apis.Of(administrator).GetAsync("/api/Patient");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(active.EnumerateArray(), p => p.GetProperty("id").GetInt32() == _people.PatientId(patient));
        var path = PathOf(patient.ToString());
        Assert.Equal(_before[path].GetRawText(), (await GetAsync(path)).GetRawText());
    }

    // ---------- Helpers ----------

    private void AssertRefusedWithEmptyBody(Person sender, int count)
    {
        Assert.Equal(sender, _sender);
        Assert.Equal(count, _answers.Count); // precondition: every request was sent
        // The role check answers 403 with no body (R-017); a 403 with a reason, or a 400 or 404, comes from another
        // check (rule 21). One comparison, so a failure lists every answer (rule 19).
        Assert.Equal(_answers.Select(a => $"{a.Request} 403 \"\""), _answers.Select(a => $"{a.Request} {(int)a.Status} \"{a.Body}\""));
    }

    private async Task RecordAsync(string request, Task<(HttpStatusCode Status, string Body)> send)
    {
        var (status, body) = await send;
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
    /// own button (it searches nothing yet, UI_TEST_DESIGN D-10).
    /// </summary>
    private Task<string[]> ButtonsAboveTheListAsync() =>
        _browser.Page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Button).EvaluateAllAsync<string[]>(
            "els => els.filter(e => !e.closest('tr')).map(e => (e.getAttribute('aria-label') || e.textContent || e.querySelector('[aria-label]')?.getAttribute('aria-label') || '').trim())");

    /// <summary>The accessible name of each button: its aria-label (the row's icon buttons) or its text.</summary>
    private static Task<string[]> ButtonNamesAsync(ILocator buttons) =>
        buttons.EvaluateAllAsync<string[]>("els => els.map(e => (e.getAttribute('aria-label') || e.textContent || '').trim())");

    private async Task<JsonElement> GetAsync(string path)
    {
        var (status, body) = await Admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    [AfterScenario]
    public async Task DeleteCreatedDataAsync()
    {
        if (_services.Count == 0) return;
        _createdPaths.AddRange(new[] { PathOf("doctor Ana Babic"), PathOf("Marko Juric") });
        // Doctors and patients before services: the API refuses (409) to delete a service still in use. Deleting a
        // patient archives it (Q-094), so its service stays in use and is kept: the E2E stack starts empty on every run.
        var order = new[] { "/api/Doctor/", "/api/Patient/", "/api/Service/" };
        // Assertion rule 18 exception: clean-up of synthetic data; a record the scenario already deleted answers 404, a
        // service still in use 409, and a failure here would hide the scenario's own result.
        foreach (var path in _createdPaths.OrderBy(p => Array.FindIndex(order, o => p.StartsWith(o, StringComparison.Ordinal))))
            await Admin.DeleteAsync(path);
    }
}
