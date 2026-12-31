using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// One browser context per scenario (fresh cookies, fresh Keycloak session). Every wait is on a condition —
/// a URL, an element, a request — never a fixed delay (TEST_STRATEGY §8).
/// </summary>
public sealed class BrowserSession
{
    public BrowserSession(IPage page) => Page = page;

    public IPage Page { get; }

    public async Task OpenAppAsync(string path = "/") =>
        await Page.GotoAsync(E2EConfig.FrontendUrl + path);

    public ILocator KeycloakUsername => Page.Locator("#username");

    /// <summary>Waits until the browser shows the Keycloak sign-in page of the hospital realm.</summary>
    public async Task ExpectSignInPageAsync()
    {
        // Looks at the address again and again. WaitForURLAsync fails with ERR_ABORTED when a second redirect replaces the
        // first: after a refused renewal both the app and keycloak-js send the browser to this page.
        await Assertions.Expect(Page).ToHaveURLAsync(
            new Regex($"^{Regex.Escape($"{E2EConfig.KeycloakUrl}/realms/{E2EConfig.Realm}/")}"), new() { Timeout = 15_000 });
        await Assertions.Expect(KeycloakUsername).ToBeVisibleAsync();
    }

    /// <summary>
    /// Fills the real Keycloak login form and waits until the app has read its answer: it shows a name, or "No access"
    /// for an account without a hospital role (AuthGate). The address alone is waited for only until the browser is
    /// there (Commit): the page's "load" event says nothing about the sign-in, and a run on 2026-12-31 never got it.
    /// </summary>
    public async Task SignInAsync(string username, string password)
    {
        await ExpectSignInPageAsync();
        await KeycloakUsername.FillAsync(username);
        await Page.Locator("#password").FillAsync(password);
        await Page.Locator("#kc-login").ClickAsync();
        await Page.WaitForURLAsync(url => url.StartsWith(E2EConfig.FrontendUrl, StringComparison.Ordinal),
            new() { WaitUntil = WaitUntilState.Commit });
        await Assertions.Expect(SignedInName.Or(Page.GetByText("No access", new() { Exact = true }))).ToBeVisibleAsync();
    }

    public async Task SignInFromStartAsync(string username, string password)
    {
        await OpenAppAsync();
        await SignInAsync(username, password);
    }

    /// <summary>The name shown in the navigation bar.</summary>
    public ILocator SignedInName => Page.Locator(".header--user-name");

    public async Task SignOutAsync() => await Page.GetByText("Logout", new() { Exact = true }).ClickAsync();

    /// <summary>
    /// The real access token the frontend sends to the API: opens a page that calls the API and reads the
    /// Authorization header of that request. The token stays in memory in the app (ARCHITECTURE §3).
    /// </summary>
    public async Task<string> CaptureAccessTokenAsync()
    {
        var request = await Page.RunAndWaitForRequestAsync(
            async () => await Page.GotoAsync(E2EConfig.FrontendUrl + "/doctor"),
            r => r.Url.StartsWith(E2EConfig.ApiUrl + "/api/", StringComparison.Ordinal) && r.Headers.ContainsKey("authorization"));
        var header = request.Headers["authorization"];
        return header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : throw new InvalidOperationException("No bearer token");
    }
}
