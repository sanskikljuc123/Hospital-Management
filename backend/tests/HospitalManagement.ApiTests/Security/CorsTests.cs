using System.Net;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// R-178: which websites a browser lets read this API's answers. Only the web application's own address
/// (<c>Cors:AllowedOrigins</c> in appsettings.json) is named in <c>Access-Control-Allow-Origin</c>; for any other site the
/// header is missing, so the browser keeps the answer from that site's script and sends none of its writes.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class CorsTests
{
    private const string AllowOrigin = "Access-Control-Allow-Origin";
    private readonly ApiFactory _factory;

    public CorsTests(ApiFixture fixture) => _factory = fixture.Factory;

    [Theory]
    [InlineData("http://localhost:3000", "http://localhost:3000")] // the web application
    [InlineData("https://other-site.example", null)]
    [InlineData("http://localhost:3001", null)] // another port is another site
    [InlineData("https://localhost:3000", null)] // and so is another scheme
    [InlineData("http://localhost:3000.other-site.example", null)] // starts like the allowed one
    [InlineData("null", null)] // a sandboxed frame or a local file
    [Trait("Risk", "R-178")]
    public async Task AnswerAndPreflight_NameOnlyTheWebApplicationAsAllowedOrigin(string origin, string? allowed)
    {
        using var client = _factory.ClientFor(TestUser.Admin());
        using var read = new HttpRequestMessage(HttpMethod.Get, "/api/Service");
        read.Headers.Add("Origin", origin);
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/Patient");
        preflight.Headers.Add("Origin", origin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        using var answer = await client.SendAsync(read);
        using var permission = await client.SendAsync(preflight);

        Assert.Equal((HttpStatusCode.OK, allowed), (answer.StatusCode, Allowed(answer)));
        Assert.Equal((HttpStatusCode.NoContent, allowed), (permission.StatusCode, Allowed(permission)));
    }

    private static string? Allowed(HttpResponseMessage response) =>
        response.Headers.TryGetValues(AllowOrigin, out var values) ? string.Join(", ", values) : null;
}
