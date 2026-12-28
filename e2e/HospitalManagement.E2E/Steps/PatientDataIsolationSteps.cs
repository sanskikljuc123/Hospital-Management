using System.Globalization;
using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// What a linked patient's browser receives on every page it can open (UI_TEST_DESIGN UI-SEC-04; R-001, R-002, R-162).
/// The API tests prove the list scopes for requests they write themselves (DataExposureTests); this proves them for the
/// requests the pages really send, with a real Keycloak token, on the deployed stack.
/// </summary>
[Binding]
public sealed class PatientDataIsolationSteps
{
    private const string PatientsPage = "Patients List";
    private const string OtherDiagnosis = "Another patient's diagnosis"; // ClinicalJourneySteps.OtherPatientRecord
    private const string OwnDiagnosis = "Seasonal influenza";            // the Background
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPatients _patients;
    private readonly List<Captured> _captured = new();
    private readonly List<Task> _pending = new();
    private readonly List<(string Page, string[] Requests)> _pages = new();
    private string _page = "";
    private Person _own = null!, _other = null!;

    public PatientDataIsolationSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPatients patients)
    {
        _browser = browser;
        _signedIn = signedIn;
        _patients = patients;
    }

    // ---------- Arrange ----------

    [Given("the administrator has noted both patients' id, name and email address through GET \\/api\\/Patient\\/:id")]
    public async Task NoteBothPatients()
    {
        await _signedIn.SignInAsync(Accounts.Admin);
        using var admin = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        _own = await PersonAsync(admin, _patients.PatientId);
        _other = await PersonAsync(admin, _patients.OtherPatientId);
    }

    // ---------- Act ----------

    [When("they open each page of their menu, each until the API has answered the requests it makes:")]
    public async Task OpenEveryMenuPage(DataTable pages)
    {
        var page = _browser.Page;
        await _signedIn.ExpectShownAsync(); // the sign-in's token exchange is over before recording (PatientRegistrySteps)
        Assert.NotEmpty(pages.Rows); // rule 7: the loop below opens at least one page
        page.Response += OnResponse;
        foreach (var row in pages.Rows)
        {
            _page = row["Page"];
            var requests = row["Requests"].Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            _pages.Add((_page, requests));
            var answered = requests.Select(r => page.WaitForResponseAsync(x => IsApi(x.Request) && Name(x.Request) == r)).ToArray();
            await page.GetByRole(AriaRole.Menuitem, new() { Name = _page, Exact = true }).ClickAsync();
            await Assertions.Expect(Title).ToHaveTextAsync($"{_page} Page"); // rule 18: this page is the one open
            await Task.WhenAll(answered);                                    // rule 9
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);         // a request after them still counts for this page
        }
    }

    [When("they also open the Patients page by typing its address, because their menu has no link to it")]
    public async Task OpenPatientsPage()
    {
        _page = PatientsPage;
        _pages.Add((PatientsPage, []));
        await _browser.OpenAppAsync("/patient");
        await _signedIn.ExpectShownAsync();
        await Assertions.Expect(Title).ToHaveTextAsync($"{PatientsPage} Page");
        await _browser.Page.WaitForLoadStateAsync(LoadState.NetworkIdle); // a real load: absence only after it (rule 9)
        _browser.Page.Response -= OnResponse;
        Task[] pending;
        lock (_pending) pending = _pending.ToArray();
        await Task.WhenAll(pending);
    }

    // ---------- Assert ----------

    // An allowlist (rule 4): a page added to the patient's menu fails here until the sweep includes it.
    [Then("their menu offered exactly the pages of that table, in that order")]
    public Task MenuOfferedThosePages() =>
        Assertions.Expect(_browser.Page.GetByRole(AriaRole.Menu).GetByRole(AriaRole.Menuitem))
            .ToHaveTextAsync(_pages.Where(p => p.Page != PatientsPage).Select(p => p.Page).ToArray());

    // Precondition for the checks below (rule 18): every page loaded its data, so a leak had a body to appear in. Exact,
    // so a request a page adds fails here until the table names it, and every new data source is swept.
    [Then("each page made exactly the API requests of that table, each answered with 200, and the Patients page none")]
    public void EachPageMadeItsRequests() =>
        Assert.Equal(
            _pages.Select(p => $"{p.Page}: [{string.Join(", ", p.Requests.Select(r => r + " 200").Order(StringComparer.Ordinal))}]"),
            _pages.Select(p => $"{p.Page}: [{string.Join(", ", Snapshot().Where(c => c.Page == p.Page && c.IsApi)
                .Select(c => $"{c.Request} {c.Status}").Order(StringComparer.Ordinal))}]"));

    [Then("every \"patientId\" and \"patientName\" in the browser's network log is the patient's own")]
    public void OnlyOwnPatientNamed()
    {
        var ownId = _own.Id.ToString(CultureInfo.InvariantCulture);
        var named = Snapshot().SelectMany(c => c.Leaves.Where(l => l.Member is "patientId" or "patientName")
            .Select(l => (Response: c, l.Member, l.Value))).ToList();
        // Positive control (rules 4, 7, 21): each list that could leak carries the patient's own data, so the search sees it.
        Assert.Contains(named, n => n.Response.Request == "GET /api/User/me" && n.Member == "patientId" && n.Value == ownId);
        Assert.Contains(named, n => n.Response.Request == "GET /api/Appointment" && n.Member == "patientName" && n.Value == _own.Name);
        Assert.Contains(named, n => n.Response.Request == "GET /api/Admission" && n.Member == "patientName" && n.Value == _own.Name);
        Assert.Contains(named, n => n.Response.Request == "GET /api/MedicalRecord" && n.Member == "patientId" && n.Value == ownId);
        var foreign = named
            .Where(n => n.Value != (n.Member == "patientId" ? ownId : _own.Name))
            .Select(n => $"{n.Response} carries {n.Member} \"{n.Value}\", not the signed-in patient's "
                       + $"({ownId}, \"{_own.Name}\") (the API's own-patient list scope, R-001, R-002, R-162)")
            .Distinct().ToArray();
        // Assert.True with the whole list: Assert.Empty would cut each entry before the leaked value (rule 19).
        Assert.True(foreign.Length == 0, string.Join("\n", foreign));
    }

    [Then("no fetch or XHR response in the browser's network log contains the other patient's name, email address or diagnosis")]
    public void NothingOfTheOtherPatient()
    {
        var captured = Snapshot();
        // Positive control (rule 4): the same search over parsed strings (rule 17: JSON escapes ') finds the patient's own values.
        Assert.Contains(captured, c => c.Strings.Any(s => s.Contains(_own.LastName, StringComparison.Ordinal)));
        Assert.Contains(captured, c => c.Strings.Any(s => s.Contains(_own.Email, StringComparison.Ordinal)));
        Assert.Contains(captured, c => c.Strings.Any(s => s.Contains(OwnDiagnosis, StringComparison.Ordinal)));
        (string What, string Value)[] foreign = [("name", _other.LastName), ("email address", _other.Email), ("diagnosis", OtherDiagnosis)];
        var leaks = captured.SelectMany(c => foreign
            .Where(f => c.Strings.Any(s => s.Contains(f.Value, StringComparison.Ordinal)))
            .Select(f => $"{c} contains the other patient's {f.What} \"{f.Value}\" (patient {_other.Id}; "
                       + "the API's own-patient list scope, R-001, R-002, R-162)"))
            .Distinct().ToArray();
        Assert.True(leaks.Length == 0, string.Join("\n", leaks)); // the whole list, as above (rule 19)
    }

    // ---------- Helpers ----------

    private ILocator Title => _browser.Page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Heading, new() { Level = 4 });

    private Captured[] Snapshot()
    {
        lock (_captured) return _captured.ToArray();
    }

    private static bool IsApi(IRequest r) =>
        r.Url.StartsWith(E2EConfig.ApiUrl + "/api/", StringComparison.Ordinal) && r.Method != "OPTIONS";

    private static string Name(IRequest r) => $"{r.Method} {new Uri(r.Url).AbsolutePath}";

    private static async Task<Person> PersonAsync(HospitalApi admin, int id)
    {
        var (status, p) = await admin.GetAsync($"/api/Patient/{id}");
        Assert.Equal(HttpStatusCode.OK, status); // rule 18: the patient exists and staff may read it
        var last = p.GetProperty("lastName").GetString()!;
        // Assertion rule 2 exception: no document fixes the format of patientName, so it is taken from the API's own
        // mapping ("first last", AppointmentService.ToDto); the positive control in OnlyOwnPatientNamed fails if it changes.
        return new(id, $"{p.GetProperty("firstName").GetString()} {last}", last, p.GetProperty("email").GetString()!);
    }

    private void OnResponse(object? sender, IResponse response)
    {
        var page = _page; // attributed now: the previous page's responses were all awaited before _page changed
        lock (_pending) _pending.Add(RecordAsync(page, response));
    }

    /// <summary>Bodies of fetch/XHR only: data reaches the page that way (Q-093). A preflight has no body.</summary>
    private async Task RecordAsync(string page, IResponse response)
    {
        var request = response.Request;
        if (request.ResourceType is not ("fetch" or "xhr") || request.Method == "OPTIONS") return;
        var body = await BodyOfAsync(response);
        var json = response.Headers.TryGetValue("content-type", out var type) && type.Contains("json", StringComparison.Ordinal)
                   && body.Length > 0;
        (string, string)[] leaves = json ? Leaves(JsonDocument.Parse(body).RootElement.Clone()).ToArray() : [("", body)];
        lock (_captured) _captured.Add(new(page, IsApi(request), Name(request), response.Status, leaves));
    }

    /// <summary>The body, or a failure that names the response whose body could not be read (it still fails the scenario).</summary>
    private static async Task<string> BodyOfAsync(IResponse response)
    {
        try
        {
            return await response.TextAsync();
        }
        catch (PlaywrightException e)
        {
            throw new InvalidOperationException(
                $"Could not read the body of {response.Request.Method} {response.Url} ({response.Request.ResourceType}, {response.Status})", e);
        }
    }

    /// <summary>Every leaf value with the name of the member that holds it; an array keeps its member's name.</summary>
    private static IEnumerable<(string Member, string Value)> Leaves(JsonElement e, string member = "") => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Leaves(p.Value, p.Name)),
        JsonValueKind.Array => e.EnumerateArray().SelectMany(x => Leaves(x, member)),
        JsonValueKind.String => [(member, e.GetString()!)],
        _ => [(member, e.ToString())],
    };

    private sealed record Person(int Id, string Name, string LastName, string Email);

    /// <summary>ToString leaves out the body so a failure stays readable (rule 19).</summary>
    private sealed record Captured(string Page, bool IsApi, string Request, int Status, (string Member, string Value)[] Leaves)
    {
        public IEnumerable<string> Strings => Leaves.Select(l => l.Value);
        public override string ToString() => $"{Page}: {Request} {Status}";
    }
}
