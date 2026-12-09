using System.Net;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// What a browser receives on the Patients page (UI_TEST_DESIGN UI-NEG-05; R-003, R-067). The browser signs in as
/// the user under test on the real Keycloak page; the administrator's real token prepares and removes the data.
/// </summary>
[Binding]
public sealed class PatientRegistrySteps : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly ScenarioAccounts _accounts;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<Recorded> _recorded = new();
    private readonly List<Task> _pending = new();
    private HospitalApi? _admin;
    private int _otherPatientId, _serviceId;
    private string _user = "";

    public PatientRegistrySteps(BrowserSession browser, ScenarioAccounts accounts)
    {
        _browser = browser;
        _accounts = accounts;
    }

    private string OtherName => $"E2E Other {_tag}";
    private string OtherEmail => $"e2e.other.{_tag}@hospital.test";

    // ---------- Arrange ----------

    [Given("another patient is registered")]
    public async Task AnotherPatientRegistered()
    {
        await SignInAsync(Accounts.Admin);
        _admin = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        var (serviceStatus, service) = await _admin.PostAsync("/api/Service", new { name = $"E2E service {_tag}", description = "E2E" });
        Assert.Equal(HttpStatusCode.Created, serviceStatus);
        _serviceId = service.GetProperty("id").GetInt32();
        var (status, patient) = await _admin.PostAsync("/api/Patient",
            new { firstName = "E2E", dateOfBirth = "1985-05-20", phone = "+447700900100", lastName = OtherName, email = OtherEmail, serviceId = _serviceId });
        Assert.Equal(HttpStatusCode.Created, status);
        _otherPatientId = patient.GetProperty("id").GetInt32();
    }

    // Not "{string} calls the API with the token from their own Keycloak sign-in" (ClinicalJourneySteps.SignedIn): that
    // step only picks an API client, and after the Background the browser is signed in as amelia.hart
    // (AnotherPatientRegistered).
    [Given("{string} has signed in to the web application through the Keycloak login page")]
    public async Task WorksInTheWebApplication(string user)
    {
        await SignInAsync(user);
        _user = user;
    }

    // ---------- Act ----------

    [When("they open the Patients page by typing its address")]
    [When("they open the Patients page by typing its address, because their menu has no link to it")]
    public async Task OpenPatientsPage()
    {
        var page = _browser.Page;
        // The sign-in returns as soon as the browser is back on the app, before the sign-in library of that page has
        // exchanged its code for a token with Keycloak; the name appears only once that answer was read (AuthGate).
        // Without this wait the exchange ran into the navigation below, was recorded, and its body was gone when
        // read (flaky G7 on pull request #92; the trace shows the token POST of / sent 38 ms after the goto).
        await Assertions.Expect(_browser.SignedInName).ToHaveTextAsync(_accounts.DisplayNameFor(_user));
        page.Request += OnRequest;
        page.Response += OnResponse;
        await _browser.OpenAppAsync("/patient");
        // The signed-in name proves which user the browser is (rule 18).
        await Assertions.Expect(_browser.SignedInName).ToHaveTextAsync(_accounts.DisplayNameFor(_user));
        // Absence is asserted only after the page's load-time requests have finished (rule 9).
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        page.Request -= OnRequest;
        page.Response -= OnResponse;
        await Task.WhenAll(_pending); // every body read has finished (rule 9)
    }

    // ---------- Assert: R-003 ----------

    [Then("no fetch or XHR response in the browser's network log contains the other patient's name or email address")]
    public void NoDataCarriesTheOtherPatient()
    {
        AssertPageLoadRecorded();
        // Positive control (rule 4): "A nurse on the Patients page receives the other patient" finds both values
        // with the same recorder.
        Assert.DoesNotContain(_recorded, r => r.Body.Contains(OtherName, StringComparison.Ordinal));
        Assert.DoesNotContain(_recorded, r => r.Body.Contains(OtherEmail, StringComparison.Ordinal));
    }

    [Then("the page shows nothing of the other patient")]
    public async Task PageShowsNothingOfTheOtherPatient()
    {
        var body = _browser.Page.Locator("body");
        // Positive control: "the page lists the other patient" in the nurse scenario.
        await Assertions.Expect(body).Not.ToContainTextAsync(OtherName);
        // Assertion rule 4 exception: no page shows a patient's email address as text (neither the Patients table nor
        // the details drawer has it: Patients.tsx and PatientDetails.tsx in frontend-web/src/pages/Patient), so no
        // scenario can show this check finding it; it catches a column or view added later. The data itself is
        // checked with a positive control in the network-log steps.
        await Assertions.Expect(body).Not.ToContainTextAsync(OtherEmail);
    }

    [Then("the browser's network log has one GET \\/api\\/Patient whose response contains the other patient's name and email address")]
    public void PatientListCarriesTheOtherPatient()
    {
        // Positive control for "shows no request to /api/Patient": the same request filter finds one here.
        Assert.Single(_recorded, IsPatientListRequest);
        var list = Assert.Single(_recorded, r => r.IsResponse && r.Method == "GET" && IsPatientList(r.Url));
        Assert.Equal(200, list.Status);
        Assert.Contains(OtherName, list.Body, StringComparison.Ordinal);
        Assert.Contains(OtherEmail, list.Body, StringComparison.Ordinal);
    }

    [Then("the page lists the other patient")]
    public Task PageListsTheOtherPatient() =>
        Assertions.Expect(CataloguePage.Patients(_browser.Page).Row(OtherName)).ToBeVisibleAsync();

    // The patient's browser no longer asks for the list (Q-018), so these two steps reach the API's control with the
    // user's own real token (Q-052). The same call is the positive control in the nurse scenario (rule 4).
    [Then("GET \\/api\\/Patient with their own token is refused with 403, with nothing of the other patient")]
    public async Task ApiRefusesThePatientList()
    {
        var (status, body) = await PatientListWithOwnTokenAsync();
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.DoesNotContain(OtherName, body, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherEmail, body, StringComparison.Ordinal);
    }

    [Then("GET \\/api\\/Patient with their own token answers 200, with the other patient")]
    public async Task ApiGivesThePatientList()
    {
        var (status, body) = await PatientListWithOwnTokenAsync();
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(OtherName, body, StringComparison.Ordinal);
        Assert.Contains(OtherEmail, body, StringComparison.Ordinal);
    }

    // ---------- Assert: R-067 ----------

    [Then("the page shows only {string}")]
    public Task PageShowsOnly(string explanation) =>
        // The whole main area is the explanation: no heading, search, Add or table (Q-019). An allowlist, not a denylist (rule 4).
        Assertions.Expect(_browser.Page.GetByRole(AriaRole.Main)).ToHaveTextAsync(explanation);

    [Then("the page title is {string}")]
    public Task PageTitle(string title) =>
        Assertions.Expect(_browser.Page.GetByRole(AriaRole.Banner).GetByRole(AriaRole.Heading, new() { Level = 4 }))
            .ToHaveTextAsync(title);

    [Then("the browser's network log shows no request to \\/api\\/Patient")]
    public void NoPatientListRequest()
    {
        AssertPageLoadRecorded();
        // Positive control: the nurse scenario finds exactly one request with the same filter (rule 4).
        Assert.DoesNotContain(_recorded, IsPatientListRequest);
    }

    // ---------- Helpers ----------

    private async Task SignInAsync(string user)
    {
        await _browser.Page.Context.ClearCookiesAsync(); // a fresh Keycloak session for this user
        var (userName, password) = _accounts.CredentialsFor(user);
        await _browser.SignInFromStartAsync(userName, password);
    }

    /// <summary>
    /// Asks GET /api/Patient with the token the frontend holds for the signed-in user. Capturing it opens another
    /// page (BrowserSession.CaptureAccessTokenAsync), so this runs after the page checks.
    /// </summary>
    private async Task<(HttpStatusCode Status, string Body)> PatientListWithOwnTokenAsync()
    {
        using var api = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        return await api.GetTextAsync("/api/Patient");
    }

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

    [AfterScenario]
    public async Task DeleteCreatedDataAsync()
    {
        if (_admin == null) return;
        // The patient before the service: the API refuses (409) to delete a service still in use.
        // Assertion rule 18 exception: clean-up of synthetic data; a failure here would hide the scenario's result.
        if (_otherPatientId != 0) await _admin.DeleteAsync($"/api/Patient/{_otherPatientId}");
        // Assertion rule 18 exception: clean-up; the service is kept (409) while an archived patient still uses it.
        if (_serviceId != 0) await _admin.DeleteAsync($"/api/Service/{_serviceId}");
    }

    public void Dispose() => _admin?.Dispose();
}
