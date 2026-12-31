using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// The person who uses the browser (UI_TEST_DESIGN Q-m). Each sign-in clears the cookies first, so it is a fresh
/// Keycloak session for that person. Reqnroll gives every step class of a scenario the same instance.
/// </summary>
[Binding]
public sealed class SignedInUser
{
    private readonly BrowserSession _browser;
    private readonly ScenarioAccounts _accounts;
    private readonly ScenarioPeople _people;
    private Person? _person;

    public SignedInUser(BrowserSession browser, ScenarioAccounts accounts, ScenarioPeople people)
    {
        _browser = browser;
        _accounts = accounts;
        _people = people;
    }

    [Given("{person} has signed in to the web application")]
    [When("{person} signs in to the web application")]
    [When("{person} signs in to the web application again")]
    public async Task SignInAsync(Person person)
    {
        _person = null;
        await _browser.Page.Context.ClearCookiesAsync(); // a fresh Keycloak session for this person
        var (userName, password) = _accounts.CredentialsFor(person);
        await _browser.SignInFromStartAsync(userName, password);
        _person = person;
    }

    // The wording of the features that do not name their people yet (TEST_STRATEGY §9).
    [Given("{string} has signed in to the web application through the Keycloak login page")]
    public Task SignInByUserNameAsync(string user) => SignInAsync(user == "the patient"
        ? Person.Named("Nina Kovac")
        : Person.Named(string.Join(' ', user.Split('.').Select(w => char.ToUpperInvariant(w[0]) + w[1..]))));

    /// <summary>Waits until the app shows the name of <paramref name="person"/>, whom the step says is using it.</summary>
    public Task ExpectAsync(Person person)
    {
        Assert.True(person == _person, $"The step names {person}, but {_person?.ToString() ?? "nobody"} is signed in to the web application");
        return ExpectShownAsync();
    }

    /// <summary>
    /// Waits until the app shows the signed-in person's name. The sign-in returns as soon as the browser is back on the
    /// app, before the page has exchanged its code for a token with Keycloak; the name appears only once that answer
    /// was read (AuthGate). It also proves which user the browser is (rule 18).
    /// </summary>
    public Task ExpectShownAsync() =>
        Assertions.Expect(_browser.SignedInName).ToHaveTextAsync(
            _people.FullName(_person ?? throw new InvalidOperationException("Nobody is signed in to the web application")));
}
