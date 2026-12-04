namespace HospitalManagement.E2E.Support;

/// <summary>
/// Who a step signs in as. "the patient" is a temporary Keycloak account with the Patient role and the email of the
/// patient record it is linked to, because a patient link needs matching emails (R-008, Q-065, Q-070); every other
/// name is a sample user of the realm file with the shared password. Reqnroll gives every step class of a scenario
/// the same instance and disposes it at the end, which deletes the temporary account.
/// </summary>
public sealed class ScenarioAccounts : IDisposable
{
    public const string Patient = "the patient";

    private readonly KeycloakAdmin _keycloak = new();
    private (string Id, string UserName, string Password, string DisplayName)? _patient;

    public async Task CreatePatientAccountAsync(string email)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var (id, userName, password) = await _keycloak.CreateUserAsync($"e2e.patient.{tag}", email, "E2E", $"Patient {tag}");
        _patient = (id, userName, password, $"E2E Patient {tag}"); // recorded first, so Dispose deletes it even if the role fails
        await _keycloak.AssignRealmRoleAsync(id, "Patient");
    }

    /// <summary>The Keycloak user name and password the browser signs in with.</summary>
    public (string UserName, string Password) CredentialsFor(string user) =>
        user == Patient ? (_patient!.Value.UserName, _patient.Value.Password) : (user, E2EConfig.UsersPassword);

    /// <summary>The name the web application shows for the signed-in user; it proves which user the browser is.</summary>
    public string DisplayNameFor(string user) => user == Patient ? _patient!.Value.DisplayName : Accounts.DisplayNames[user];

    public void Dispose()
    {
        try
        {
            if (_patient != null) _keycloak.DeleteUserAsync(_patient.Value.Id).GetAwaiter().GetResult();
        }
        finally
        {
            _keycloak.Dispose();
        }
    }
}
