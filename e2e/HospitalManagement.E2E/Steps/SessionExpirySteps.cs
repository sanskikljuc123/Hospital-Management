using System.Buffers.Text;
using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Work past the access token's lifetime (BUSINESS_FLOWS F-13.1, F-13.2). The service and its clean-up belong to
/// <see cref="CatalogueEditingSteps"/>. No failure message contains a token (BUSINESS_FLOWS §5).
/// </summary>
[Binding]
public sealed class SessionExpirySteps
{
    private const string OldDescription = "E2E"; // what "a service with a department" creates

    private readonly BrowserSession _browser;
    private readonly BrowserLog _log;
    private readonly CatalogueEditingSteps _catalogue;
    private readonly string _typed = $"Typed {Guid.NewGuid():N}";
    private JsonElement _tokens; // Keycloak's last answer before the clock moved
    private int _answersBefore, _requestsBefore;
    private IResponse? _save;

    public SessionExpirySteps(BrowserSession browser, BrowserLog log, CatalogueEditingSteps catalogue)
    {
        _browser = browser;
        _log = log;
        _catalogue = catalogue;
    }

    private string ServicePath => $"/api/Service/{_catalogue.ServiceId}";

    [Given("the administrator has opened that service's edit form and typed a new description")]
    public async Task OpenFormAndType()
    {
        var page = CataloguePage.Services(_browser.Page);
        await page.OpenAsync();
        // Positive control (rule 4): the page shows the service before the session ends.
        await Assertions.Expect(page.Row(_catalogue.ServiceName)).ToBeVisibleAsync();
        await page.EditAsync(_catalogue.ServiceName);
        await Assertions.Expect(page.Field("Description")).ToHaveValueAsync(OldDescription);
        await page.Field("Description").FillAsync(_typed);
        await _browser.Page.WaitForLoadStateAsync(LoadState.NetworkIdle); // the page's own calls are done
        // Positive control (rule 4) of the check on the sign-in page: the same search finds both texts here.
        var shown = await PageContentAsync();
        Assert.Contains(_catalogue.ServiceName, shown, StringComparison.Ordinal);
        Assert.Contains(_typed, shown, StringComparison.Ordinal);

        _tokens = Parse(await _log.LastTokenAnswerAsync());
        _answersBefore = _log.TokenStatuses.Count;
    }

    [Given("an administrator of Keycloak has ended the browser's session")]
    public async Task EndSession()
    {
        using var keycloak = new KeycloakAdmin();
        await keycloak.EndSessionAsync(_tokens.GetProperty("session_state").GetString()!);
    }

    [When("the access token's lifetime has passed on the browser's clock")]
    public async Task LifetimePasses()
    {
        var lifetime = _tokens.GetProperty("expires_in").GetInt32();
        Assert.Equal(900, lifetime); // the 15 minutes the feature states (realm file)
        var token = _tokens.GetProperty("access_token").GetString()!.Split('.')[1];
        var expires = Parse(Base64Url.DecodeFromChars(token)).GetProperty("exp").GetInt64();
        // Not FastForwardAsync: a timer of the page that is running at that moment can set the clock back (Playwright 1.48).
        await _browser.Page.Clock.SetSystemTimeAsync(DateTimeOffset.FromUnixTimeSeconds(expires + 60).UtcDateTime);
        // Precondition (rule 18): the application's clock is a minute past the end of the token it holds, and runs on;
        // reading it takes at most the 15 seconds a Playwright call may take.
        Assert.InRange(await _browser.Page.EvaluateAsync<long>("() => Math.floor(Date.now() / 1000)") - expires, 60, 75);
        _requestsBefore = _log.Requests.Count;
    }

    [When("the administrator clicks {string} and the API answers")]
    public async Task Save(string button) => _save = await CataloguePage.Services(_browser.Page).SubmitAsync(button);

    [When("the administrator clicks {string}")]
    public Task Click(string button) => CataloguePage.Services(_browser.Page).ClickAsync(button);

    [Then("the browser first exchanged its refresh token for a new access token, once, and then sent one save with the new token")]
    public async Task RefreshedThenSaved()
    {
        Assert.Equal(new[] { "refresh_token grant", $"PUT /api/service/{_catalogue.ServiceId}" }, CallsSinceTheClockMoved());
        Assert.Equal((int)HttpStatusCode.OK, Assert.Single(_log.TokenStatuses.Skip(_answersBefore)));
        var renewed = Parse(await _log.LastTokenAnswerAsync()).GetProperty("access_token").GetString();
        Assert.True(renewed != _tokens.GetProperty("access_token").GetString(), "Keycloak answered with the old access token");
        Assert.True(_save!.Request.Headers["authorization"] == $"Bearer {renewed}", "The save did not carry the renewed access token");
    }

    [Then("the save was answered with 200 and the browser never left the page")]
    public void SavedInPlace()
    {
        Assert.Equal((int)HttpStatusCode.OK, _save!.Status);
        // Positive control (rule 4): the same filter finds the page's own opening, before the clock moved.
        Assert.Contains("/service", Navigations(_log.Requests.Take(_requestsBefore)));
        Assert.Empty(Navigations(_log.Requests.Skip(_requestsBefore)));
        Assert.Equal(E2EConfig.FrontendUrl + "/service", _browser.Page.Url);
    }

    [Then("Keycloak refused the one refresh with 400 and the browser sent nothing to the API")]
    public void RefreshRefused()
    {
        Assert.Equal("refresh_token grant", Assert.Single(CallsSinceTheClockMoved()));
        Assert.Equal((int)HttpStatusCode.BadRequest, Assert.Single(_log.TokenStatuses.Skip(_answersBefore)));
    }

    [Then("Keycloak's reason for that refresh token is {string}")]
    public async Task RefusalReason(string reason)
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
        Assert.Equal(reason, answer.GetProperty("error_description").GetString());
    }

    [Then("the sign-in page shows neither the service nor the typed description")]
    public async Task NoDataShown()
    {
        var shown = await PageContentAsync();
        Assert.DoesNotContain(_catalogue.ServiceName, shown, StringComparison.Ordinal);
        Assert.DoesNotContain(_typed, shown, StringComparison.Ordinal);
    }

    [Then("GET \\/api\\/Service\\/:id shows the typed description")]
    public Task TypedIsStored() => ExpectStoredAsync(_typed);

    [Then("GET \\/api\\/Service\\/:id shows the description from before the edit")]
    public Task OldIsStored() => ExpectStoredAsync(OldDescription);

    private async Task ExpectStoredAsync(string description)
    {
        var (status, service) = await _catalogue.Admin.GetAsync(ServicePath);
        Assert.Equal(HttpStatusCode.OK, status);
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
