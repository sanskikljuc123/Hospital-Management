using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// Calls the deployed API with a real Keycloak access token taken from a browser sign-in. Used to prepare data
/// and for journeys that check the API itself — TEST_STRATEGY §9.
/// </summary>
public sealed class HospitalApi : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    public HospitalApi(string accessToken)
    {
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

    /// <summary>The answer's body as the raw text, for a refusal whose body must be empty.</summary>
    public async Task<(HttpStatusCode Status, string Body)> PutTextAsync(string path, object body)
    {
        var response = await _http.PutAsJsonAsync(path, body, Json);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The record or list at <paramref name="path"/>, which must be there.</summary>
    public async Task<JsonElement> ReadExistingAsync(string path)
    {
        var (status, body) = await GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    /// <summary>Creates a record that must be accepted, and returns its id.</summary>
    public async Task<int> CreateAsync(string path, object body)
    {
        var (status, created) = await PostAsync(path, body);
        Assert.Equal(HttpStatusCode.Created, status);
        return created.GetProperty("id").GetInt32();
    }

    public async Task<HttpStatusCode> DeleteAsync(string path) => (await _http.DeleteAsync(path)).StatusCode;

    /// <summary>The answer's body as the raw text, for a refusal whose body must be empty.</summary>
    public async Task<(HttpStatusCode Status, string Body)> DeleteTextAsync(string path)
    {
        var response = await _http.DeleteAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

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
