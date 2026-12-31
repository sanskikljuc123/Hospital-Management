using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// What a browser receives on the Patients page (UI_TEST_DESIGN UI-NEG-05; R-003, R-067). The browser signs in as
/// the person under test on the real Keycloak page.
/// </summary>
[Binding]
public sealed class PatientRegistrySteps
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly LastAnswer _answer;
    private readonly List<Recorded> _recorded = new();
    private readonly List<Task> _pending = new();

    public PatientRegistrySteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis, LastAnswer answer)
    {
        _browser = browser;
        _signedIn = signedIn;
        _people = people;
        _apis = apis;
        _answer = answer;
    }

    // ---------- Act ----------

    [When("{person} opens the Patients page by typing its address")]
    public async Task OpenPatientsPage(Person person)
    {
        var page = _browser.Page;
        // Without this wait the token exchange of the sign-in ran into the navigation below, was recorded, and its body
        // was gone when read (flaky G7 on pull request #92; the trace shows the token POST of / sent 38 ms after the goto).
        await _signedIn.ExpectAsync(person);
        page.Request += OnRequest;
        page.Response += OnResponse;
        await _browser.OpenAppAsync("/patient");
        // The signed-in name proves which user the browser is (rule 18).
        await _signedIn.ExpectShownAsync();
        // Absence is asserted only after the page's load-time requests have finished (rule 9).
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        page.Request -= OnRequest;
        page.Response -= OnResponse;
        await Task.WhenAll(_pending); // every body read has finished (rule 9)
    }

    // ---------- Assert: R-003 ----------

    // The nurse's row of the scenario is the positive control of the patient's (rule 4): the same recorder and the same
    // search find both values there.
    [Then("^the name and email address of (patient \"[^\"]+\") are (received|not received) by the browser$")]
    public void ReceivedByTheBrowser(string who, string received)
    {
        var other = Person.Parse(who);
        AssertPageLoadRecorded();
        var found = new[] { _people.LastName(other), _people.Email(other) }.Select(text =>
            _recorded.Any(r => r.Body.Contains(text, StringComparison.Ordinal)) ? "received" : "not received");
        Assert.Equal(new[] { received, received }, found);
    }

    [Then("^the name of (patient \"[^\"]+\") is (shown|not shown) on the page$")]
    public async Task ShownOnThePage(string who, string shown)
    {
        var other = Person.Parse(who);
        await Assertions.Expect(CataloguePage.Patients(_browser.Page).Row(_people.LastName(other))).ToHaveCountAsync(shown == "shown" ? 1 : 0);
        // The email address of another patient is on this page for nobody: neither the table nor the details drawer has
        // it (Patients.tsx and PatientDetails.tsx in frontend-web/src/pages/Patient).
        // Assertion rule 4 exception: so no row can show this check finding it; it catches a column added later.
        await Assertions.Expect(_browser.Page.Locator("body")).Not.ToContainTextAsync(_people.Email(other));
    }

    // The patient's browser no longer asks for the list (Q-018), so this step reaches the API's control with the
    // person's own real token (Q-052). The nurse's row is the positive control (rule 4).
    [When("{person} asks for the list of patients")]
    public async Task AskForPatients(Person person) =>
        _answer.Set(await _apis.Of(person).GetTextAsync("/api/Patient"), list => Assert.Contains(list.EnumerateArray(),
            p => p.GetProperty("email").GetString() == _people.Email(Person.Named("Marko Juric"))));

    // ---------- Assert: R-067 ----------

    [Then("the page shows only {string}")]
    public Task PageShowsOnly(string explanation) =>
        // The whole main area is the explanation: no heading, search, Add or table (Q-019). An allowlist, not a denylist (rule 4).
        Assertions.Expect(_browser.Page.GetByRole(AriaRole.Main)).ToHaveTextAsync(explanation);

    [Then("the page title is {string}")]
    public Task PageTitle(string title) =>
        Assertions.Expect(_browser.Page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Heading, new() { Level = 4 }))
            .ToHaveTextAsync(title);

    [Then("the browser did not ask the server for patients")]
    public void NoPatientListRequest()
    {
        AssertPageLoadRecorded();
        // Positive control: the page of the nurse, whose data the same recorder receives (rule 4).
        Assert.DoesNotContain(_recorded, IsPatientListRequest);
    }

    // ---------- Helpers ----------

    /// <summary>Precondition (rule 18): the recording covers the load of the Patients page.</summary>
    private void AssertPageLoadRecorded() =>
        Assert.Contains(_recorded, r => r.IsResponse && r.Url.AbsolutePath == "/patient" && r.Status == 200);

    private static bool IsPatientList(Uri url) => string.Equals(url.AbsolutePath, "/api/Patient", StringComparison.OrdinalIgnoreCase);

    /// <summary>A request (not a response) for the patient list or any patient: the one filter both the patient
    /// check and the nurse control use.</summary>
    private static bool IsPatientListRequest(Recorded r) =>
        !r.IsResponse && r.Url.AbsolutePath.StartsWith("/api/Patient", StringComparison.OrdinalIgnoreCase);

    private void OnRequest(object? sender, IRequest request)
    {
        lock (_recorded) _recorded.Add(new(false, request.Method, new Uri(request.Url), 0, ""));
    }

    private void OnResponse(object? sender, IResponse response)
    {
        lock (_pending) _pending.Add(RecordResponseAsync(response));
    }

    /// <summary>
    /// Bodies are read for fetch/XHR only: data reaches the page that way. The frontend's HTML, JS and CSS come
    /// from a static build, and a document's body may be gone after the Keycloak redirect. A CORS preflight
    /// (OPTIONS, sent because the API is another origin and the request carries a token) has no body, and the
    /// browser keeps none to read; any other body that cannot be read still fails the scenario.
    /// </summary>
    private async Task RecordResponseAsync(IResponse response)
    {
        var request = response.Request;
        var body = request.ResourceType is "fetch" or "xhr" && request.Method != "OPTIONS" ? await BodyOfAsync(response) : "";
        lock (_recorded) _recorded.Add(new(true, response.Request.Method, new Uri(response.Url), response.Status, body));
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

    /// <summary>A request or a response; ToString leaves out the body so a failure message stays readable (rule 19).</summary>
    private sealed record Recorded(bool IsResponse, string Method, Uri Url, int Status, string Body)
    {
        public override string ToString() => $"{(IsResponse ? "response" : "request")} {Method} {Url} {Status}";
    }
}
