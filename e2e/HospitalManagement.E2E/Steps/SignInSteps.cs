using System.Net;
using System.Net.Http.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

[Binding]
public sealed class SignInSteps : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly KeycloakAdmin _keycloak = new();
    private (string Id, string UserName, string Password)? _temporaryAccount;

    public SignInSteps(BrowserSession browser, SignedInUser signedIn)
    {
        _browser = browser;
        _signedIn = signedIn;
    }

    [Given("{person} has opened the web application")]
    [When("{person} opens the web application")]
    public Task OpenApp(Person person) => _browser.OpenAppAsync();

    [Given("the sign-in page is shown")]
    [Then("the sign-in page is shown")]
    public Task ExpectSignIn() => _browser.ExpectSignInPageAsync();

    [When("{person} signs in with the user name {string}")]
    public Task SignIn(Person person, string userName) => _browser.SignInAsync(userName, E2EConfig.UsersPassword);

    [Then("the application shows the name {string}")]
    public Task ExpectName(string name) => Assertions.Expect(_browser.SignedInName).ToHaveTextAsync(name);

    [Then("the sign-in page has no {string} link")]
    public Task ExpectNoLink(string text) =>
        Assertions.Expect(_browser.Page.GetByRole(AriaRole.Link, new() { Name = text })).ToHaveCountAsync(0);

    [When("{person} signs out")]
    public async Task SignOut(Person person)
    {
        await _signedIn.ExpectAsync(person);
        await _browser.SignOutAsync();
        await _browser.ExpectSignInPageAsync(); // the sign-out has ended the session and shows the sign-in page
    }

    [Given("an account without a role in the hospital")]
    public async Task AccountWithoutRole() => _temporaryAccount = await _keycloak.CreateUserWithoutRoleAsync();

    [When("a person signs in with that account")]
    public Task TemporaryAccountSignsIn() =>
        _browser.SignInFromStartAsync(_temporaryAccount!.Value.UserName, _temporaryAccount.Value.Password);

    [Then("the application shows {string}")]
    public Task ExpectText(string text) => Assertions.Expect(_browser.Page.GetByText(text, new() { Exact = true })).ToBeVisibleAsync();

    [Then("the server refuses the requests of that account")]
    public async Task ApiRefusesTemporaryAccount()
    {
        // The "No access" screen makes no API call, so obtain the account's real token from its Keycloak session.
        using var api = new HospitalApi(await TokenFromAuthorizationCodeAsync());
        var (status, body) = await api.GetTextAsync("/api/User/me");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        // The role check (R-015) answers with an empty body; a deactivated account's 403 has a problem body instead.
        Assert.Empty(body);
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
