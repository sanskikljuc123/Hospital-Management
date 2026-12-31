using System.Net;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// The people who send requests straight to the API, each with the real Keycloak token of their own browser sign-in
/// (A-001), never a test token. Reqnroll gives every step class of a scenario the same instance.
/// </summary>
public sealed class ScenarioApis : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly Dictionary<Person, HospitalApi> _apis = new();

    public ScenarioApis(BrowserSession browser, SignedInUser signedIn)
    {
        _browser = browser;
        _signedIn = signedIn;
    }

    /// <summary>Signs the person in on the real sign-in page, once per scenario, and keeps their token.</summary>
    public async Task SignInAsync(Person person)
    {
        if (_apis.ContainsKey(person)) return;
        await _signedIn.SignInAsync(person);
        var api = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        var (status, _) = await api.GetAsync("/api/User/me"); // the first API call provisions the local profile
        if (status != HttpStatusCode.OK)
            throw new InvalidOperationException($"GET /api/User/me as {person} answered {(int)status}; the profile was not provisioned");
        _apis[person] = api;
    }

    /// <summary>The person's requests. Fails when no step says that they have signed in, so no sign-in is hidden.</summary>
    public HospitalApi Of(Person person) => _apis.TryGetValue(person, out var api)
        ? api : throw new InvalidOperationException($"The scenario does not say that {person} has signed in");

    public void Dispose()
    {
        foreach (var api in _apis.Values) api.Dispose();
    }
}
