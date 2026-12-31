using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// The catalogue actions each role sees, and the API's answer when a role sends one it may not use (UI_TEST_DESIGN
/// UI-NEG-04, UI-NEG-06, UI-SEC-03; R-067, R-005). The browser signs in with the role's test account on the real
/// Keycloak page; the requests carry the token that browser holds, and the administrator's real token prepares and
/// checks the data.
/// </summary>
[Binding]
public sealed class CatalogueRoleActionsSteps
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly ScenarioCleanUp _cleanUp;
    private readonly List<(string Request, HttpStatusCode Status, string Body)> _answers = new();
    private readonly List<(string Request, string Result)> _results = new();
    private readonly CatalogueDataSteps _data;

    public CatalogueRoleActionsSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis,
        ScenarioCleanUp cleanUp, CatalogueDataSteps data)
    {
        _browser = browser;
        _signedIn = signedIn;
        _people = people;
        _apis = apis;
        _cleanUp = cleanUp;
        _data = data;
    }

    private HospitalApi Admin => _apis.Of(Person.Administrator);

    /// <summary>What finds the scenario's own rows: the code at the end of every name it creates.</summary>
    private string Code => _people.Code;

    private object Doctor(string lastName) => new
    {
        firstName = "E2E", lastName = $"{lastName} {Code}", address = "1 Test Street", serviceIds = Array.Empty<int>(),
        email = $"e2e.{lastName.ToLowerInvariant()}.{Code}@hospital.test", employeeNumber = $"E2E-{lastName[0]}{Code}",
    };

    // ---------- What the pages offer (R-067) ----------

    [When("^the (administrator|doctor|nurse|patient) opens the (Doctors|Services|Patients) page$")]
    public async Task OpenPage(string role, string page)
    {
        await _signedIn.ExpectAsync(Person.Parse($"the {role}"));
        await (page switch
        {
            "Doctors" => CataloguePage.Doctors(_browser.Page),
            "Services" => CataloguePage.Services(_browser.Page),
            _ => CataloguePage.Patients(_browser.Page),
        }).OpenAsync();
    }

    // An allowlist: a button not in the text fails as well as a missing one (rule 4).
    [Then("the buttons above the list are {string}")]
    public async Task ButtonsAbove(string buttons)
    {
        await Assertions.Expect(_browser.Page.GetByRole(AriaRole.Row).Nth(1)).ToBeVisibleAsync(); // rule 18: the list is there
        Assert.Equal(buttons, string.Join(", ", (await ButtonsAboveTheListAsync()).Order(StringComparer.Ordinal)));
    }

    [Then("the buttons in the row that the administrator added are {string}")]
    public async Task ButtonsInTheRow(string buttons)
    {
        var row = _browser.Page.GetByRole(AriaRole.Row).Filter(new() { HasText = Code });
        // Precondition (rule 18): the scenario's own record is listed, so its row's buttons can be read.
        await Assertions.Expect(row).ToHaveCountAsync(1);
        await Assertions.Expect(row).ToBeVisibleAsync();
        Assert.Equal(buttons, string.Join(", ", await ButtonNamesAsync(row.GetByRole(AriaRole.Button))));
    }

    // ---------- Requests without the buttons (R-005) ----------

    [When("{person} sends these requests straight to the server")]
    public async Task SendRequests(Person sender, DataTable table)
    {
        // The first line of the table is Reqnroll's header row; it is a request like the others.
        foreach (var what in table.Rows.Select(r => r[0]).Prepend(table.Header.Single()))
            await SendAsync(sender, what);
    }

    [When("{person} sends the request to archive the patient")]
    public Task Archive(Person sender) => SendAsync(sender, "archive the patient");

    private static readonly Dictionary<string, string> Requests = new()
    {
        ["add a doctor"] = "POST /api/Doctor",
        ["change the doctor"] = "PUT /api/Doctor/:id",
        ["delete the doctor"] = "DELETE /api/Doctor/:id",
        ["add a service"] = "POST /api/Service",
        ["change the service"] = "PUT /api/Service/:id",
        ["delete the service"] = "DELETE /api/Service/:id",
        ["archive the patient"] = "DELETE /api/Patient/:id",
    };

    /// <summary>
    /// Sends the request and reads, as the administrator, whether it was stored. The bodies are ones the API accepts from
    /// an administrator (their row of the table), so a 403 is the role check's, not validation's (rule 21).
    /// </summary>
    private async Task SendAsync(Person sender, string what)
    {
        var api = _apis.Of(sender);
        var request = Requests[what];
        var path = request[(request.IndexOf(' ') + 1)..];
        var (answer, result) = request switch
        {
            "POST /api/Doctor" => await AddAsync(api, path, Doctor("Forced"), "lastName", $"Forced {Code}"),
            "POST /api/Service" => await AddAsync(api, path,
                new { name = $"Forced service {Code}", description = "E2E" }, "name", $"Forced service {Code}"),
            "PUT /api/Doctor/:id" => await ChangeAsync(api, _data.PathOf("doctor"), "address"),
            "PUT /api/Service/:id" => await ChangeAsync(api, _data.PathOf("service"), "description"),
            "DELETE /api/Doctor/:id" => await DeleteAsync(api, "/api/Doctor", _data.DoctorId, "stored"),
            "DELETE /api/Service/:id" => await DeleteAsync(api, "/api/Service", _data.ServiceId, "stored"),
            _ => await DeleteAsync(api, "/api/Patient", _data.PatientId, "archived"),
        };
        _answers.Add((request, answer.Status, answer.Body));
        _results.Add((request, result));
    }

    private async Task<((HttpStatusCode Status, string Body), string Result)> AddAsync(HospitalApi api, string path, object body,
        string field, string value)
    {
        var answer = await api.PostTextAsync(path, body);
        var added = (await Admin.ReadExistingAsync(path)).EnumerateArray().Where(r => r.GetProperty(field).GetString() == value).ToArray();
        foreach (var record in added) _cleanUp.Add($"{path}/{record.GetProperty("id").GetInt32()}");
        return (answer, added.Length switch { 0 => "not stored", 1 => "stored", var n => $"stored {n} times" });
    }

    /// <summary>The PUT replaces every field (R-059), so it carries the stored record with one field changed.</summary>
    private async Task<((HttpStatusCode Status, string Body), string Result)> ChangeAsync(HospitalApi api, string path, string field)
    {
        var before = await Admin.ReadExistingAsync(path);
        var body = before.EnumerateObject().Where(p => p.Name != "id").ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
        body[field] = "Forced";
        var answer = await api.PutTextAsync(path, body);
        var after = await Admin.ReadExistingAsync(path);
        return (answer, after.GetRawText() == before.GetRawText() ? "not stored"
            : after.GetProperty(field).GetString() == "Forced" ? "stored" : $"stored as {after}");
    }

    /// <summary>Deleted, or for a patient archived: no longer in the list. Otherwise the record must be as before.</summary>
    private async Task<((HttpStatusCode Status, string Body), string Result)> DeleteAsync(HospitalApi api, string list, int id, string done)
    {
        var before = await Admin.ReadExistingAsync($"{list}/{id}");
        var answer = await api.DeleteTextAsync($"{list}/{id}");
        var listed = (await Admin.ReadExistingAsync(list)).EnumerateArray().Any(r => r.GetProperty("id").GetInt32() == id);
        if (!listed) return (answer, done);
        var after = await Admin.ReadExistingAsync($"{list}/{id}");
        return (answer, after.GetRawText() == before.GetRawText() ? $"not {done}" : $"changed to {after}");
    }

    // One comparison, so a failure lists every answer (rule 19). The role check refuses with 403 and no body (R-017); a
    // 403 with a reason, or a 400, 404 or 409, comes from another check (rule 21).
    [Then("^each request is (accepted|refused)$")]
    [Then("^the request to archive is (accepted|refused)$")]
    public void Answered(string answer)
    {
        Assert.NotEmpty(_answers);
        Assert.Equal(_answers.Select(a => $"{a.Request} {(answer == "refused" ? "403 \"\"" : AcceptedCode(a.Request))}"),
            _answers.Select(a => $"{a.Request} {(int)a.Status}{((int)a.Status < 300 ? "" : $" \"{a.Body}\"")}"));
    }

    private static string AcceptedCode(string request) => request[..request.IndexOf(' ')] switch
    {
        "POST" => "201",
        "PUT" => "200",
        _ => "204",
    };

    [Then("^each change is (stored|not stored)$")]
    [Then("^the patient is (archived|not archived)$")]
    public void Stored(string result)
    {
        Assert.NotEmpty(_results);
        Assert.Equal(_results.Select(r => $"{r.Request}: {result}"), _results.Select(r => $"{r.Request}: {r.Result}"));
    }

    // ---------- Helpers ----------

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
}
