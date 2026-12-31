using System.Buffers.Text;
using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Work past the access token's lifetime (BUSINESS_FLOWS F-13.1, F-13.2). The service belongs to
/// <see cref="CatalogueDataSteps"/>. No failure message contains a token (BUSINESS_FLOWS §5).
/// </summary>
[Binding]
public sealed class SessionExpirySteps
{
    private readonly BrowserSession _browser;
    private readonly BrowserLog _log;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioApis _apis;
    private readonly CatalogueDataSteps _catalogue;
    private readonly string _typed = $"Typed {Guid.NewGuid():N}";
    private JsonElement _tokens; // Keycloak's last answer before the clock moved
    private int _answersBefore, _requestsBefore;
    private Task<IResponse>? _save;

    public SessionExpirySteps(BrowserSession browser, BrowserLog log, SignedInUser signedIn, ScenarioApis apis, CatalogueDataSteps catalogue)
    {
        _browser = browser;
        _log = log;
        _signedIn = signedIn;
        _apis = apis;
        _catalogue = catalogue;
    }

    [Given("{person} has typed a new description of that service into its form on the Services page")]
    public async Task OpenFormAndType(Person administrator)
    {
        await _signedIn.ExpectAsync(administrator);
        var page = CataloguePage.Services(_browser.Page);
        await page.OpenAsync();
        // Positive control (rule 4): the page shows the service before the session ends.
        await Assertions.Expect(page.Row(_catalogue.ServiceName)).ToBeVisibleAsync();
        await page.EditAsync(_catalogue.ServiceName);
        await Assertions.Expect(page.Field("Description")).ToHaveValueAsync(CatalogueDataSteps.ServiceDescription);
        await page.Field("Description").FillAsync(_typed);
        await _browser.Page.WaitForLoadStateAsync(LoadState.NetworkIdle); // the page's own calls are done
        // Positive control (rule 4) of the check on the sign-in page: the same search finds both texts here.
        var shown = await PageContentAsync();
        Assert.Contains(_catalogue.ServiceName, shown, StringComparison.Ordinal);
        Assert.Contains(_typed, shown, StringComparison.Ordinal);

        _tokens = Parse(await _log.LastTokenAnswerAsync());
        _answersBefore = _log.TokenStatuses.Count;
    }

    [Given("the sign-in of {person} has been ended by the hospital")]
    public async Task EndSession(Person administrator)
    {
        using var keycloak = new KeycloakAdmin();
        await keycloak.EndSessionAsync(_tokens.GetProperty("session_state").GetString()!);
    }

    [Given("{int} minutes have passed")]
    public async Task LifetimePasses(int minutes)
    {
        var lifetime = _tokens.GetProperty("expires_in").GetInt32();
        Assert.Equal(minutes * 60, lifetime); // the feature states the lifetime of the realm file
        var token = _tokens.GetProperty("access_token").GetString()!.Split('.')[1];
        var expires = Parse(Base64Url.DecodeFromChars(token)).GetProperty("exp").GetInt64();
        // Not FastForwardAsync: a timer of the page that is running at that moment can set the clock back (Playwright 1.48).
        await _browser.Page.Clock.SetSystemTimeAsync(DateTimeOffset.FromUnixTimeSeconds(expires + 60).UtcDateTime);
        // Precondition (rule 18): the application's clock is a minute past the end of the token it holds, and runs on;
        // reading it takes at most the 15 seconds a Playwright call may take.
        Assert.InRange(await _browser.Page.EvaluateAsync<long>("() => Math.floor(Date.now() / 1000)") - expires, 60, 75);
        _requestsBefore = _log.Requests.Count;
    }

    // The answer is awaited by the scenario that expects the save; the other one expects that nothing is sent.
    [When("{person} clicks {string}")]
    public async Task Click(Person administrator, string button)
    {
        await _signedIn.ExpectAsync(administrator);
        _save = _browser.Page.WaitForResponseAsync(r => r.Request.Method == "PUT" && r.Url.StartsWith(E2EConfig.ApiUrl, StringComparison.Ordinal));
        // Assertion rule 18 exception: only keeps the unread failure of a wait that nobody needs from being reported later.
        _ = _save.ContinueWith(t => t.Exception, TaskScheduler.Default);
        await CataloguePage.Services(_browser.Page).ClickAsync(button);
    }

    [Then("the typed description of the service is stored")]
    public async Task TypedIsStored()
    {
        Assert.Equal((int)HttpStatusCode.OK, (await _save!).Status);
        await ExpectStoredAsync(_typed);
    }

    [Then("the old description of the service is still stored")]
    public Task OldIsStored() => ExpectStoredAsync(CatalogueDataSteps.ServiceDescription);

    [Then("the browser renewed the sign-in once and then saved once")]
    public async Task RefreshedThenSaved()
    {
        Assert.Equal(new[] { "refresh_token grant", $"PUT /api/service/{_catalogue.ServiceId}" }, CallsSinceTheClockMoved());
        Assert.Equal((int)HttpStatusCode.OK, Assert.Single(_log.TokenStatuses.Skip(_answersBefore)));
        var renewed = Parse(await _log.LastTokenAnswerAsync()).GetProperty("access_token").GetString();
        Assert.True(renewed != _tokens.GetProperty("access_token").GetString(), "Keycloak answered with the old access token");
        Assert.True((await _save!).Request.Headers["authorization"] == $"Bearer {renewed}", "The save did not carry the renewed access token");
    }

    [Then("{person} is still on the Services page")]
    public void SavedInPlace(Person administrator)
    {
        // Positive control (rule 4): the same filter finds the page's own opening, before the clock moved.
        Assert.Contains("/service", Navigations(_log.Requests.Take(_requestsBefore)));
        Assert.Empty(Navigations(_log.Requests.Skip(_requestsBefore)));
        Assert.Equal(E2EConfig.FrontendUrl + "/service", _browser.Page.Url);
    }

    [Then("the browser tried to renew the sign-in once and sent no change to the server")]
    public void RefreshRefused()
    {
        Assert.Equal("refresh_token grant", Assert.Single(CallsSinceTheClockMoved()));
        Assert.Equal((int)HttpStatusCode.BadRequest, Assert.Single(_log.TokenStatuses.Skip(_answersBefore)));
    }

    [Then("the renewal was refused because the sign-in had been ended")]
    public async Task RefusalReason()
    {
        // Asked again outside the browser, which drops the answer's body when the page leaves for the sign-in page.
        using var http = new HttpClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "hospital-web",
            ["refresh_token"] = _tokens.GetProperty("refresh_token").GetString()!
        });
        var response = await http.PostAsync(BrowserLog.TokenEndpoint, form);
        var answer = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Session not active", answer.GetProperty("error_description").GetString());
    }

    [Then("the sign-in page shows neither the service nor the typed description")]
    public async Task NoDataShown()
    {
        var shown = await PageContentAsync();
        Assert.DoesNotContain(_catalogue.ServiceName, shown, StringComparison.Ordinal);
        Assert.DoesNotContain(_typed, shown, StringComparison.Ordinal);
    }

    private async Task ExpectStoredAsync(string description)
    {
        var service = await _apis.Of(Person.Administrator).ReadExistingAsync(_catalogue.PathOf("service"));
        Assert.Equal(description, service.GetProperty("description").GetString());
    }

    /// <summary>The page's HTML and what its fields hold; typed text is in a field's value, not in the HTML.</summary>
    private Task<string> PageContentAsync() => _browser.Page.EvaluateAsync<string>(
        "() => [document.documentElement.outerHTML, ...[...document.querySelectorAll('input, textarea')].map(f => f.value)].join('\\n')");

    private static string[] Navigations(IEnumerable<IRequest> requests) =>
        requests.Where(r => r.IsNavigationRequest).Select(r => new Uri(r.Url).AbsolutePath).ToArray();

    /// <summary>The token exchanges and API calls since the clock moved, in order; a CORS preflight is no call.</summary>
    private string[] CallsSinceTheClockMoved() => _log.Requests.Skip(_requestsBefore)
        .Where(r => r.Method != "OPTIONS")
        .Where(r => r.Url == BrowserLog.TokenEndpoint || r.Url.StartsWith(E2EConfig.ApiUrl + "/api/", StringComparison.Ordinal))
        .Select(r => r.Url == BrowserLog.TokenEndpoint
            ? System.Web.HttpUtility.ParseQueryString(r.PostData ?? "")["grant_type"] + " grant"
            : $"{r.Method} {new Uri(r.Url).AbsolutePath}")
        .ToArray();

    private static JsonElement Parse(byte[] json) => JsonDocument.Parse(json).RootElement;
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;
}
