namespace HospitalManagement.E2E.Support;

/// <summary>
/// Who a step signs in as. "the patient" is a temporary Keycloak account with the Patient role and the email of the
/// patient record, so its first sign-in links it to that record (R-008, Q-065, Q-105). "the doctor" is a temporary
/// Keycloak account with the Doctor role, which the administrator links to the scenario's own doctor profile, so no
/// scenario moves the link of a sample doctor (product owner, 2026-12-08, Q-128; R-072). "the other doctor" is a second
/// such account, for the other patient's record: a record needs a visit that has started, and one doctor cannot have two
/// visits starting at the same moment (RISK_REGISTER Q-131, R-048). Every other name is a sample user
/// of the realm file with the shared password. Reqnroll gives every step class of a scenario the same instance and
/// disposes it at the end, which deletes the temporary accounts.
/// </summary>
public sealed class ScenarioAccounts : IDisposable
{
    public const string Patient = "the patient";
    public const string Doctor = "the doctor";
    public const string OtherDoctor = "the other doctor";

    private readonly KeycloakAdmin _keycloak = new();
    private readonly Dictionary<string, (string Id, string UserName, string Password, string DisplayName)> _temporary = new();
    private readonly Dictionary<string, string> _emails = new();

    public Task CreatePatientAccountAsync(string email) => CreateAsync(Patient, "Patient", email);

    public Task CreateDoctorAccountAsync() => CreateAsync(Doctor, "Doctor", null);

    public Task CreateOtherDoctorAccountAsync() => CreateAsync(OtherDoctor, "Doctor", null);

    private async Task CreateAsync(string who, string role, string? email)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var userName = $"e2e.{role.ToLowerInvariant()}.{tag}";
        email ??= $"{userName}@hospital.test";
        _emails[who] = email;
        var (id, createdName, password) = await _keycloak.CreateUserAsync(userName, email, "E2E", $"{role} {tag}");
        _temporary[who] = (id, createdName, password, $"E2E {role} {tag}"); // recorded first, so Dispose deletes it even if the role fails
        await _keycloak.AssignRealmRoleAsync(id, role);
    }

    /// <summary>The Keycloak user name and password the browser signs in with.</summary>
    public (string UserName, string Password) CredentialsFor(string user) =>
        user is Patient or Doctor or OtherDoctor ? (Temporary(user).UserName, Temporary(user).Password) : (user, E2EConfig.UsersPassword);

    /// <summary>The email address the temporary account was created with.</summary>
    public string EmailFor(string user) => _emails[user];

    /// <summary>The name the web application shows for the signed-in user; it proves which user the browser is.</summary>
    public string DisplayNameFor(string user) => user is Patient or Doctor or OtherDoctor ? Temporary(user).DisplayName : Accounts.DisplayNames[user];

    private (string Id, string UserName, string Password, string DisplayName) Temporary(string who) =>
        _temporary.TryGetValue(who, out var account)
            ? account
            : throw new InvalidOperationException(
                $"No account for \"{who}\" in this scenario: the Background step that creates and links it did not run");

    public void Dispose()
    {
        using (_keycloak)
        {
            foreach (var account in _temporary.Values) _keycloak.DeleteUserAsync(account.Id).GetAwaiter().GetResult();
        }
    }
}
