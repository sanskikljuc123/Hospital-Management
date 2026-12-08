using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// Calls the deployed API with a real Keycloak access token taken from a browser sign-in. Used for journeys the
/// frontend does not offer yet (appointments, medical records) — TEST_STRATEGY §9.
/// </summary>
public sealed class HospitalApi : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    /// <summary>
    /// Only the token's email_verified and realm roles, for a failure message that shows what the API was given. Never
    /// the token or other claims: CI logs are readable by others.
    /// </summary>
    public string TokenClaims { get; }

    public HospitalApi(string accessToken)
    {
        var payload = accessToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
        using var claims = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=')));
        var root = claims.RootElement;
        TokenClaims = "email_verified=" + (root.TryGetProperty("email_verified", out var verified) ? verified.GetRawText() : "(missing)")
            + " realm_access=" + (root.TryGetProperty("realm_access", out var realm) ? realm.GetRawText() : "(missing)");
        _http = new HttpClient { BaseAddress = new Uri(E2EConfig.ApiUrl) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string path)
    {
        var response = await _http.GetAsync(path);
        return (response.StatusCode, await ReadAsync(response));
    }

    /// <summary>The body as the raw text the API sent, for checks that nothing leaks in it, whatever its type.</summary>
    public async Task<(HttpStatusCode Status, string Body)> GetTextAsync(string path)
    {
        var response = await _http.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object body)
    {
        var response = await _http.PostAsJsonAsync(path, body, Json);
        return (response.StatusCode, await ReadAsync(response));
    }

    /// <summary>The answer's body as the raw text, for a refusal whose body must be empty.</summary>
    public async Task<(HttpStatusCode Status, string Body)> PostTextAsync(string path, object body)
    {
        var response = await _http.PostAsJsonAsync(path, body, Json);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> PutAsync(string path, object body)
    {
        var response = await _http.PutAsJsonAsync(path, body, Json);
        return (response.StatusCode, await ReadAsync(response));
    }

    public async Task<HttpStatusCode> DeleteAsync(string path) => (await _http.DeleteAsync(path)).StatusCode;

    /// <summary>The body as JSON, or an empty element for empty or non-JSON bodies.</summary>
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text) || response.Content.Headers.ContentType?.MediaType?.Contains("json") != true)
            return default;
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public void Dispose() => _http.Dispose();
}
