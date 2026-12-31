using System.Globalization;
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
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioCare _care;
    private readonly ScenarioApis _apis;
    private readonly List<Captured> _captured = new();
    private readonly List<Task> _pending = new();
    private readonly List<(string Page, string[] Requests)> _pages = new();
    private string _page = "";

    public PatientDataIsolationSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioCare care, ScenarioApis apis)
    {
        _browser = browser;
        _signedIn = signedIn;
        _people = people;
        _care = care;
        _apis = apis;
    }

    /// <summary>The words of the table and the request each of them means.</summary>
    private static readonly Dictionary<string, string> Requests = new()
    {
        ["own account"] = "GET /api/User/me",
        ["doctors"] = "GET /api/doctor",
        ["departments"] = "GET /api/Department",
        ["services"] = "GET /api/Service",
        ["appointments"] = "GET /api/Appointment",
        ["hospital stays"] = "GET /api/Admission",
        ["medical records"] = "GET /api/MedicalRecord",
        ["requests for correction"] = "GET /api/MedicalRecord/correction-requests",
    };

    // ---------- Arrange ----------

    // Positive control (rule 4) for the patient's pages, which must not show them.
    [Given("{person} finds both appointments and the hospital stay of {person} in the lists")]
    public async Task OtherPatientsDataIsThere(Person administrator, Person other)
    {
        var api = _apis.Of(administrator);
        Assert.Equal(2, _care.Appointments[other].Count);
        Assert.Equal(_care.Appointments[other].Order(), await IdsOfAsync("/api/Appointment"));
        Assert.Equal([_care.Stays[other]], await IdsOfAsync("/api/Admission"));

        async Task<int[]> IdsOfAsync(string list) => (await api.ReadExistingAsync(list)).EnumerateArray()
            .Where(x => x.GetProperty("patientId").GetInt32() == _people.PatientId(other))
            .Select(x => x.GetProperty("id").GetInt32()).Order().ToArray();
    }

    // ---------- Act ----------

    [When("{person} opens each of these pages from the menu")]
    public async Task OpenEveryMenuPage(Person patient, DataTable pages)
    {
        var page = _browser.Page;
        await _signedIn.ExpectAsync(patient); // the sign-in's token exchange is over before recording (PatientRegistrySteps)
        Assert.NotEmpty(pages.Rows); // rule 7: the loop below opens at least one page
        page.Response += OnResponse;
        foreach (var row in pages.Rows)
        {
            _page = row["Page"];
            var requests = row["Data that the page asks the server for"]
                .Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => Requests[d]).ToArray();
            _pages.Add((_page, requests));
            var answered = requests.Select(r => page.WaitForResponseAsync(x => IsApi(x.Request) && Name(x.Request) == r)).ToArray();
            await page.GetByRole(AriaRole.Menuitem, new() { Name = _page, Exact = true }).ClickAsync();
            await Assertions.Expect(Title).ToHaveTextAsync($"{_page} Page"); // rule 18: this page is the one open
            await Task.WhenAll(answered);                                    // rule 9
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);         // a request after them still counts for this page
        }
    }

    [When("{person} opens the Patients page by typing its address, because the menu has no link to it")]
    public async Task OpenPatientsPage(Person patient)
    {
        _page = PatientsPage;
        _pages.Add((PatientsPage, []));
        await _browser.OpenAppAsync("/patient");
        await _signedIn.ExpectAsync(patient);
        await Assertions.Expect(Title).ToHaveTextAsync($"{PatientsPage} Page");
        await _browser.Page.WaitForLoadStateAsync(LoadState.NetworkIdle); // a real load: absence only after it (rule 9)
        _browser.Page.Response -= OnResponse;
        Task[] pending;
        lock (_pending) pending = _pending.ToArray();
        await Task.WhenAll(pending);
    }

    // ---------- Assert ----------

    // An allowlist (rule 4): a page added to the patient's menu fails here until the sweep includes it.
    [Then("the menu showed {person} exactly the pages of the table")]
    public async Task MenuShowedThosePages(Person patient)
    {
        await _signedIn.ExpectAsync(patient);
        await Assertions.Expect(_browser.Page.GetByRole(AriaRole.Menu).GetByRole(AriaRole.Menuitem))
            .ToHaveTextAsync(_pages.Where(p => p.Page != PatientsPage).Select(p => p.Page).ToArray());
    }

    // Precondition for the checks below (rule 18): every page loaded its data, so a leak had a body to appear in. Exact,
    // so a request a page adds fails here until the table names it, and every new data source is swept.
    [Then("each page asked the server for exactly the data of the table")]
    public void EachPageSentItsRequests() => AssertRequests(_pages.Where(p => p.Page != PatientsPage).ToList());

    [Then("the Patients page asked the server for nothing")]
    public void PatientsPageSentNone() => AssertRequests(_pages.Where(p => p.Page == PatientsPage).ToList());

    private void AssertRequests(List<(string Page, string[] Requests)> pages)
    {
        Assert.NotEmpty(pages); // rule 7
        Assert.Equal(
            pages.Select(p => $"{p.Page}: [{string.Join(", ", p.Requests.Select(r => r + " 200").Order(StringComparer.Ordinal))}]"),
            pages.Select(p => $"{p.Page}: [{string.Join(", ", Snapshot().Where(c => c.Page == p.Page && c.IsApi)
                .Select(c => $"{c.Request} {c.Status}").Order(StringComparer.Ordinal))}]"));
    }

    // The positive control of the two steps below (rules 4, 7, 21): each list that could leak carries the patient's own
    // data, and the search over parsed strings (rule 17: JSON escapes ') finds the patient's own values.
    [Then("the answers have the name, number, email address and diagnosis of {person}")]
    public void OwnDataFound(Person patient)
    {
        var (id, name) = (IdOf(patient), _people.FullName(patient));
        var named = Named();
        Assert.Contains(named, n => n.Response.Request == "GET /api/User/me" && n.Member == "patientId" && n.Value == id);
        Assert.Contains(named, n => n.Response.Request == "GET /api/Appointment" && n.Member == "patientName" && n.Value == name);
        Assert.Contains(named, n => n.Response.Request == "GET /api/Admission" && n.Member == "patientName" && n.Value == name);
        Assert.Contains(named, n => n.Response.Request == "GET /api/MedicalRecord" && n.Member == "patientId" && n.Value == id);
        var searchedFor = SearchedFor(patient).ToArray();
        Assert.NotEmpty(searchedFor);
        foreach (var (what, value) in searchedFor)
            Assert.True(Snapshot().Any(c => c.Contains(value)), $"No answer contains the {what} of {patient}, \"{value}\"");
    }

    [Then("every patient name and patient number in the answers is that of {person}")]
    public void OnlyOwnPatientNamed(Person patient)
    {
        var (id, name) = (IdOf(patient), _people.FullName(patient));
        var foreign = Named()
            .Where(n => n.Value != (n.Member == "patientId" ? id : name))
            .Select(n => $"{n.Response} carries {n.Member} \"{n.Value}\", not the signed-in patient's "
                       + $"({id}, \"{name}\") (the API's own-patient list scope, R-001, R-002, R-162)")
            .Distinct().ToArray();
        // Assert.True with the whole list: Assert.Empty would cut each entry before the leaked value (rule 19).
        Assert.True(foreign.Length == 0, string.Join("\n", foreign));
    }

    [Then("no answer has the name, email address or diagnosis of {person}")]
    public void NothingOfTheOtherPatient(Person other)
    {
        var leaks = Snapshot().SelectMany(c => SearchedFor(other).Where(f => c.Contains(f.Value))
            .Select(f => $"{c} contains the {f.What} of {other}, \"{f.Value}\" (patient {IdOf(other)}; "
                       + "the API's own-patient list scope, R-001, R-002, R-162)"))
            .Distinct().ToArray();
        Assert.True(leaks.Length == 0, string.Join("\n", leaks)); // the whole list, as above (rule 19)
    }

    // ---------- Helpers ----------

    private string IdOf(Person patient) => _people.PatientId(patient).ToString(CultureInfo.InvariantCulture);

    /// <summary>What a leak would show: the last name, which carries the scenario's code, the email address and the diagnosis.</summary>
    private (string What, string Value)[] SearchedFor(Person patient) =>
        [("name", _people.LastName(patient)), ("email address", _people.Email(patient)), ("diagnosis", _care.Diagnoses[patient])];

    private List<(Captured Response, string Member, string Value)> Named() =>
        Snapshot().SelectMany(c => c.Leaves.Where(l => l.Member is "patientId" or "patientName")
            .Select(l => (Response: c, l.Member, l.Value))).ToList();

    private ILocator Title => _browser.Page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Heading, new() { Level = 4 });

    private Captured[] Snapshot()
    {
        lock (_captured) return _captured.ToArray();
    }

    private static bool IsApi(IRequest r) =>
        r.Url.StartsWith(E2EConfig.ApiUrl + "/api/", StringComparison.Ordinal) && r.Method != "OPTIONS";

    private static string Name(IRequest r) => $"{r.Method} {new Uri(r.Url).AbsolutePath}";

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

    /// <summary>ToString leaves out the body so a failure stays readable (rule 19).</summary>
    private sealed record Captured(string Page, bool IsApi, string Request, int Status, (string Member, string Value)[] Leaves)
    {
        public bool Contains(string text) => Leaves.Any(l => l.Value.Contains(text, StringComparison.Ordinal));
        public override string ToString() => $"{Page}: {Request} {Status}";
    }
}
