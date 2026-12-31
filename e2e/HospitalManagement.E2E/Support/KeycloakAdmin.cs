using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// Creates and deletes temporary Keycloak users: one without a hospital role (BUSINESS_FLOWS F-01.6) and a patient
/// whose email matches their patient record (R-008, Q-070). Also takes a role away (F-01.7) and ends a session (F-13.2). Uses the Keycloak
/// admin API of the master realm; the hospital realm itself allows no password grant (R-027).
/// </summary>
public sealed class KeycloakAdmin : IDisposable
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri(E2EConfig.KeycloakUrl) };

    public async Task<(string Id, string UserName, string Password)> CreateUserWithoutRoleAsync()
    {
        var userName = "e2e.norole." + Guid.NewGuid().ToString("N")[..8];
        return await CreateUserAsync(userName, $"{userName}@hospital.test", "No", "Role");
    }

    /// <summary>
    /// A temporary account with a verified email (no SMTP, R-043) and a random password. The caller records the id
    /// before adding a role, so the account is always deleted.
    /// </summary>
    public async Task<(string Id, string UserName, string Password)> CreateUserAsync(string userName, string email,
        string firstName, string lastName)
    {
        await AuthenticateAsync();
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
        var response = await _http.PostAsJsonAsync($"/admin/realms/{E2EConfig.Realm}/users", new
        {
            username = userName,
            enabled = true,
            email,
            emailVerified = true,
            firstName,
            lastName,
            credentials = new[] { new { type = "password", value = password, temporary = false } }
        });
        response.EnsureSuccessStatusCode();
        return (response.Headers.Location!.Segments.Last(), userName, password);
    }

    /// <summary>Gives the account a realm role of the hospital realm (Admin, Doctor, Nurse or Patient).</summary>
    public Task AssignRealmRoleAsync(string userId, string roleName) => ChangeRealmRoleAsync(HttpMethod.Post, userId, roleName);

    /// <summary>Takes a realm role away from the account (F-01.7); its sessions and tokens stay.</summary>
    public Task RemoveRealmRoleAsync(string userId, string roleName) => ChangeRealmRoleAsync(HttpMethod.Delete, userId, roleName);

    private async Task ChangeRealmRoleAsync(HttpMethod method, string userId, string roleName)
    {
        await AuthenticateAsync();
        var role = await _http.GetFromJsonAsync<JsonElement>($"/admin/realms/{E2EConfig.Realm}/roles/{roleName}");
        using var request = new HttpRequestMessage(method, $"/admin/realms/{E2EConfig.Realm}/users/{userId}/role-mappings/realm")
        {
            Content = JsonContent.Create(new[] { new { id = role.GetProperty("id").GetString(), name = roleName } })
        };
        (await _http.SendAsync(request)).EnsureSuccessStatusCode();
    }

    public async Task DeleteUserAsync(string id)
    {
        await AuthenticateAsync();
        (await _http.DeleteAsync($"/admin/realms/{E2EConfig.Realm}/users/{id}")).EnsureSuccessStatusCode();
    }

    /// <summary>Ends one Keycloak session, so its refresh token is refused; the user's other sessions go on.</summary>
    public async Task EndSessionAsync(string sessionId)
    {
        await AuthenticateAsync();
        // An unknown session is answered with 404, so success also proves the session existed (rule 18).
        (await _http.DeleteAsync($"/admin/realms/{E2EConfig.Realm}/sessions/{sessionId}")).EnsureSuccessStatusCode();
    }

    private async Task AuthenticateAsync()
    {
        var response = await _http.PostAsync("/realms/master/protocol/openid-connect/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = "admin-cli",
                ["username"] = E2EConfig.KeycloakAdmin,
                ["password"] = E2EConfig.KeycloakAdminPassword
            }));
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public void Dispose() => _http.Dispose();
}
