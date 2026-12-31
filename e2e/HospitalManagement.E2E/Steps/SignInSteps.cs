using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

[Binding]
public sealed class SignInSteps : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly BrowserLog _log;
    private readonly KeycloakAdmin _keycloak = new();
    private (string Id, string UserName, string Password)? _temporaryAccount;

    public SignInSteps(BrowserSession browser, BrowserLog log)
    {
        _browser = browser;
        _log = log;
    }

    [Given("I open the web application")]
    [When("I open the web application")]
    public Task OpenApp() => _browser.OpenAppAsync();

    [Then("I am asked to sign in on the Keycloak page")]
    public Task ExpectSignIn() => _browser.ExpectSignInPageAsync();

    [When("I sign in as {string}")]
    public Task SignIn(string user) => _browser.SignInAsync(user, E2EConfig.UsersPassword);

    [Given("I am signed in as {string}")]
    public Task SignedInAs(string user) => _browser.SignInFromStartAsync(user, E2EConfig.UsersPassword);

    [Then("the application shows {string} as the signed-in user")]
    public Task ExpectName(string name) => Assertions.Expect(_browser.SignedInName).ToHaveTextAsync(name);

    [Then("the sign-in page offers no {string} link")]
    public Task ExpectNoLink(string text) =>
        Assertions.Expect(_browser.Page.GetByRole(AriaRole.Link, new() { Name = text })).ToHaveCountAsync(0);

    [When("I sign out")]
    public Task SignOut() => _browser.SignOutAsync();

    [Given("a Keycloak account without a hospital role")]
    public async Task AccountWithoutRole() => _temporaryAccount = await _keycloak.CreateUserWithoutRoleAsync();

    [When("that account signs in to the web application")]
    public Task TemporaryAccountSignsIn() =>
        _browser.SignInFromStartAsync(_temporaryAccount!.Value.UserName, _temporaryAccount.Value.Password);

    [Then("the application shows {string}")]
    public Task ExpectText(string text) => Assertions.Expect(_browser.Page.GetByText(text, new() { Exact = true })).ToBeVisibleAsync();

    [Then("GET \\/api\\/User\\/me with that account's token is refused with 403")]
    public async Task ApiRefusesTemporaryAccount()
    {
        // The "No access" screen makes no API call, so obtain the account's real token from its Keycloak session.
        using var api = new HospitalApi(await TokenFromAuthorizationCodeAsync());
        var (status, body) = await api.GetTextAsync("/api/User/me");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        // The role check (R-015) answers with an empty body; a deactivated account's 403 has a problem body instead.
        Assert.Empty(body);
    }

    [Given("a Keycloak account with the role {string} that has signed in to the web application")]
    public async Task AccountWithRoleSignedIn(string role)
    {
        _temporaryAccount = await _keycloak.CreateUserWithoutRoleAsync(); // recorded first, so it is always deleted
        await _keycloak.AssignRealmRoleAsync(_temporaryAccount.Value.Id, role);
        await TemporaryAccountSignsIn();
        await Assertions.Expect(_browser.SignedInName).ToBeVisibleAsync(); // let in, so the role was there
    }

    [When("the role {string} is taken away from that account in Keycloak")]
    public Task RemoveRole(string role) => _keycloak.RemoveRealmRoleAsync(_temporaryAccount!.Value.Id, role);

    [Then("GET \\/api\\/Patient with the access token from before is still answered with 200, and that token lasts {int} minutes")]
    public async Task OldTokenStillWorks(int minutes)
    {
        var token = JsonDocument.Parse(await _log.LastTokenAnswerAsync()).RootElement;
        using var api = new HospitalApi(token.GetProperty("access_token").GetString()!);
        // Positive control (rule 4) of the refusal below: only the role in the token decides.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/Patient")).Status);
        Assert.Equal(minutes * 60, token.GetProperty("expires_in").GetInt32());
    }

    [Then("GET \\/api\\/Patient with a renewed access token is refused with 403")]
    public async Task RenewedTokenIsRefused()
    {
        var token = JsonDocument.Parse(await _log.LastTokenAnswerAsync()).RootElement;
        using var http = new HttpClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "hospital-web",
            ["refresh_token"] = token.GetProperty("refresh_token").GetString()!
        });
        var answer = await http.PostAsync(BrowserLog.TokenEndpoint, form);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode); // the session goes on; only the role is gone
        var renewed = await answer.Content.ReadFromJsonAsync<JsonElement>();
        using var api = new HospitalApi(renewed.GetProperty("access_token").GetString()!);
        var (status, body) = await api.GetTextAsync("/api/Patient");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Empty(body); // the role check; a deactivated account's 403 has a problem body
    }

    /// <summary>
    /// A token for the temporary account, obtained the way the frontend does it: the browser keeps the Keycloak
    /// session, so a fresh authorization-code round trip in this context returns a token without a password prompt.
    /// </summary>
    private async Task<string> TokenFromAuthorizationCodeAsync()
    {
        var page = _browser.Page;
        var verifier = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var redirect = E2EConfig.FrontendUrl + "/";
        var authorize = $"{E2EConfig.KeycloakUrl}/realms/{E2EConfig.Realm}/protocol/openid-connect/auth" +
                        $"?client_id=hospital-web&response_type=code&scope=openid&code_challenge_method=S256" +
                        $"&code_challenge={challenge}&redirect_uri={Uri.EscapeDataString(redirect)}";

        // Read the code from the request Keycloak redirects the browser to (request events also fire for redirects;
        // route handlers do not).
        var redirected = await page.RunAndWaitForRequestAsync(
            async () => await page.GotoAsync(authorize),
            r => r.Url.StartsWith(E2EConfig.FrontendUrl, StringComparison.Ordinal) && r.Url.Contains("code="));
        var code = System.Web.HttpUtility.ParseQueryString(new Uri(redirected.Url).Query)["code"];
        Assert.False(string.IsNullOrEmpty(code), "Keycloak returned no authorization code");

        using var http = new HttpClient();
        var response = await http.PostAsync(
            $"{E2EConfig.KeycloakUrl}/realms/{E2EConfig.Realm}/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = "hospital-web", ["code"] = code!,
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier
            }));
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        return json.GetProperty("access_token").GetString()!;
    }

    public void Dispose()
    {
        if (_temporaryAccount != null) _keycloak.DeleteUserAsync(_temporaryAccount.Value.Id).GetAwaiter().GetResult();
        _keycloak.Dispose();
    }
}
