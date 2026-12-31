using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>A role taken away in Keycloak while the person is signed in (BUSINESS_FLOWS F-01.7, R-052).</summary>
[Binding]
public sealed class RoleRemovalSteps : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly BrowserLog _log;
    private readonly KeycloakAdmin _keycloak = new();
    private (string Id, string UserName, string Password)? _account;
    private JsonElement _tokens; // Keycloak's answer to the sign-in, before the role was taken away

    public RoleRemovalSteps(BrowserSession browser, BrowserLog log)
    {
        _browser = browser;
        _log = log;
    }

    [Given("a person with the role {string} has signed in")]
    public async Task SignedInWithRole(string role)
    {
        _account = await _keycloak.CreateUserWithoutRoleAsync(); // recorded first, so it is always deleted
        await _keycloak.AssignRealmRoleAsync(_account.Value.Id, role);
        _log.Start();
        await _browser.SignInFromStartAsync(_account.Value.UserName, _account.Value.Password);
        await Assertions.Expect(_browser.SignedInName).ToBeVisibleAsync(); // let in, not "No access"
        _tokens = JsonDocument.Parse(await _log.LastTokenAnswerAsync()).RootElement;
    }

    [When("the hospital takes the role {string} away from that person")]
    public Task RemoveRole(string role) => _keycloak.RemoveRealmRoleAsync(_account!.Value.Id, role);

    [Then("the server still answers with the patients until the sign-in runs out after {int} minutes")]
    public async Task OldTokenStillWorks(int minutes)
    {
        using var api = new HospitalApi(_tokens.GetProperty("access_token").GetString()!);
        // Positive control (rule 4) of the refusal below: with the role in the token the same request is answered.
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/Patient")).Status);
        Assert.Equal(minutes * 60, _tokens.GetProperty("expires_in").GetInt32());
    }

    [Then("after the sign-in is renewed, the server refuses to show the patients")]
    public async Task RenewedTokenIsRefused()
    {
        using var http = new HttpClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "hospital-web",
            ["refresh_token"] = _tokens.GetProperty("refresh_token").GetString()!
        });
        var answer = await http.PostAsync(BrowserLog.TokenEndpoint, form);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode); // the session goes on; only the role is gone
        var renewed = await answer.Content.ReadFromJsonAsync<JsonElement>();
        using var api = new HospitalApi(renewed.GetProperty("access_token").GetString()!);
        var (status, body) = await api.GetTextAsync("/api/Patient");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Empty(body); // the role check; a deactivated account's 403 has a problem body
    }

    public void Dispose()
    {
        if (_account != null) _keycloak.DeleteUserAsync(_account.Value.Id).GetAwaiter().GetResult();
        _keycloak.Dispose();
    }
}
