namespace HospitalManagement.E2E.Support;

/// <summary>
/// Who a step signs in as. A person the scenario creates gets a temporary Keycloak account of their role, so no scenario
/// moves the link of a sample doctor (product owner, 2026-12-08, Q-128; R-072), and a patient's account has the email of
/// their patient record, so its first sign-in links it to that record (R-008, Q-065, Q-105). Everybody else is a sample
/// user of the realm file with the shared password. Reqnroll gives every step class of a scenario the same instance and
/// disposes it at the end, which deletes the temporary accounts.
/// </summary>
public sealed class ScenarioAccounts : IDisposable
{
    private readonly ScenarioPeople _people;
    private readonly KeycloakAdmin _keycloak = new();
    private readonly Dictionary<Person, (string Id, string UserName, string Password)> _temporary = new();

    public ScenarioAccounts(ScenarioPeople people) => _people = people;

    public async Task CreateAsync(Person person)
    {
        Assert.False(person.IsSample, $"{person} already has an account in every test system");
        _temporary[person] = await _keycloak.CreateUserAsync( // recorded first, so Dispose deletes it even if the role fails
            _people.UserName(person), _people.Email(person), person.FirstName, _people.LastName(person));
        await _keycloak.AssignRealmRoleAsync(_temporary[person].Id, person.Role);
    }

    /// <summary>The Keycloak user name and password the browser signs in with.</summary>
    public (string UserName, string Password) CredentialsFor(Person person)
    {
        if (person.IsSample) return (person.Name.ToLowerInvariant().Replace(' ', '.'), E2EConfig.UsersPassword);
        return _temporary.TryGetValue(person, out var account)
            ? (account.UserName, account.Password)
            : throw new InvalidOperationException($"The scenario does not say that {person} has an account");
    }

    public void Dispose()
    {
        using (_keycloak)
        {
            foreach (var account in _temporary.Values) _keycloak.DeleteUserAsync(account.Id).GetAwaiter().GetResult();
        }
    }
}
