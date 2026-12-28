using System.Text.Json;
using System.Text.RegularExpressions;
using HospitalManagement.E2E.Support;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Where the browser keeps the session's tokens (UI_TEST_DESIGN UI-SEC-02, R-023). Every check names the store and
/// the key only, never a token value (BUSINESS_FLOWS §5).
/// </summary>
[Binding]
public sealed class TokenStorageSteps
{
    /// <summary>Every entry of the three stores a script on the page can read, as [store, key, value].</summary>
    private const string ReadStores = @"() => [
        ...Object.keys(localStorage).map(k => ['localStorage', k, localStorage.getItem(k)]),
        ...Object.keys(sessionStorage).map(k => ['sessionStorage', k, sessionStorage.getItem(k)]),
        ...document.cookie.split('; ').filter(c => c).map(c => ['document.cookie', c.split('=')[0], c.slice(c.indexOf('=') + 1)])]";

    private static readonly string[] TokenNames = { "access_token", "refresh_token", "id_token" };
    private static readonly string[] Stores = { "localStorage", "sessionStorage", "document.cookie" };
    private static readonly Regex Jwt = new(@"eyJ[\w-]+\.[\w-]+\.[\w-]*", RegexOptions.CultureInvariant);

    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly BrowserLog _log;
    private (string Name, string Value)[] _tokens = Array.Empty<(string, string)>();
    private string[][] _entries = Array.Empty<string[]>();

    public TokenStorageSteps(BrowserSession browser, SignedInUser signedIn, BrowserLog log)
    {
        _browser = browser;
        _signedIn = signedIn;
        _log = log;
    }

    [When("the signed-in user opens the Doctors page by typing its address")]
    public async Task OpenDoctors()
    {
        await _signedIn.ExpectShownAsync();
        var sent = await _browser.CaptureAccessTokenAsync(); // opens /doctor by its address
        await _signedIn.ExpectShownAsync();
        var answers = await _log.TokenAnswersAsync();
        // Precondition (rule 18): the log saw Keycloak's token answers.
        Assert.NotEmpty(answers);
        var last = JsonDocument.Parse(answers[^1]).RootElement;
        _tokens = TokenNames
            .Select(n => (n, last.GetProperty(n).GetString()!)).ToArray();
        // Precondition (rule 18): these are the tokens the page holds now. Compared without printing a token.
        Assert.True(_tokens[0].Value == sent, "The access token the page sends is not the one of Keycloak's last answer");
        Assert.Equal(Origin(E2EConfig.FrontendUrl), await _browser.Page.EvaluateAsync<string>("() => location.origin"));
        _entries = await _browser.Page.EvaluateAsync<string[][]>(ReadStores);
    }

    [Then("no access, refresh or ID token is in the page's localStorage, sessionStorage or document.cookie")]
    public void NoTokenStored() => Assert.Empty(Findings(_entries));

    [Then("a refresh token the test itself writes to each of the three is found there by the same check")]
    public async Task ControlFound()
    {
        await _browser.Page.EvaluateAsync(
            "t => { localStorage.setItem('e2e-control', t); sessionStorage.setItem('e2e-control', t); document.cookie = 'e2e-control=' + t + '; path=/'; }",
            _tokens[1].Value);
        var found = Findings(await _browser.Page.EvaluateAsync<string[][]>(ReadStores));
        await _browser.Page.EvaluateAsync(
            "() => { localStorage.removeItem('e2e-control'); sessionStorage.removeItem('e2e-control'); document.cookie = 'e2e-control=; path=/; max-age=0'; }");
        // Positive control (rule 4): the same check finds a token, and names it by store and key, in each store.
        Assert.Equal(
            Stores
                .SelectMany(s => new[] { $"{s} e2e-control: the refresh_token", $"{s} e2e-control: a JWT" }),
            found);
    }

    /// <summary>Store and key of each entry that holds one of the session's tokens or any JWT; never the value.</summary>
    private string[] Findings(string[][] entries) => entries.SelectMany(e =>
        _tokens.Where(t => e[2].Contains(t.Value, StringComparison.Ordinal)).Select(t => $"{e[0]} {e[1]}: the {t.Name}")
            .Concat(Jwt.IsMatch(e[2]) ? new[] { $"{e[0]} {e[1]}: a JWT" } : Array.Empty<string>())).ToArray();

    private static string Origin(string url) => new Uri(url).GetLeftPart(UriPartial.Authority);
}
