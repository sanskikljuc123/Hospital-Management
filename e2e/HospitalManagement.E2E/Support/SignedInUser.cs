using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// The user the browser is signed in as, for every feature that signs in a named user or "the patient" (UI_TEST_DESIGN
/// Q-m). Each sign-in clears the cookies first, so it is a fresh Keycloak session for that user. Reqnroll gives every
/// step class of a scenario the same instance.
/// </summary>
[Binding]
public sealed class SignedInUser
{
    private readonly BrowserSession _browser;
    private readonly ScenarioAccounts _accounts;

    public SignedInUser(BrowserSession browser, ScenarioAccounts accounts)
    {
        _browser = browser;
        _accounts = accounts;
    }

    /// <summary>The user of the last "has signed in" step; empty before it.</summary>
    public string User { get; private set; } = "";

    // Not "{string} calls the API with the token from their own Keycloak sign-in" (ClinicalJourneySteps.SignedIn): that
    // step only picks an API client, and after a Background the browser may be signed in as amelia.hart.
    [Given("{string} has signed in to the web application through the Keycloak login page")]
    public async Task SignedInAsync(string user)
    {
        await SignInAsync(user);
        User = user;
    }

    /// <summary>Signs the browser in as <paramref name="user"/> without making them the scenario's user.</summary>
    public async Task SignInAsync(string user)
    {
        await _browser.Page.Context.ClearCookiesAsync(); // a fresh Keycloak session for this user
        var (userName, password) = _accounts.CredentialsFor(user);
        await _browser.SignInFromStartAsync(userName, password);
    }

    /// <summary>
    /// Waits until the app shows the signed-in user's name. The sign-in returns as soon as the browser is back on the
    /// app, before the page has exchanged its code for a token with Keycloak; the name appears only once that answer
    /// was read (AuthGate). It also proves which user the browser is (rule 18).
    /// </summary>
    public Task ExpectShownAsync() =>
        Assertions.Expect(_browser.SignedInName).ToHaveTextAsync(_accounts.DisplayNameFor(User));
}
