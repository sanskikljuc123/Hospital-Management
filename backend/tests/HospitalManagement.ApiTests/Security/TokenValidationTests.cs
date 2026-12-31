using System.Net;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HospitalManagement.ApiTests.Security;

/// <summary>docs/testing/SECURITY_TESTING.md §4: every malformed or untrusted token gets 401.</summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
[Trait("Risk", "R-006")]
public class TokenValidationTests
{
    private const string ProtectedPath = "/api/Doctor";
    private readonly ApiFactory _factory;

    public TokenValidationTests(ApiFixture fixture) => _factory = fixture.Factory;

    /// <summary>The rows by name only. xUnit builds MemberData rows when it discovers the tests, which can be many
    /// minutes before a row runs, so each token is issued when its row runs (<see cref="AuthorizationFor"/>).</summary>
    public static IEnumerable<object[]> InvalidAuthorizationHeaders() =>
    [
        ["no header"], ["empty bearer"], ["not a JWT"], ["expired beyond clock skew"],
        ["expired 60 s ago, past the 30 s clock skew"], ["not yet valid"], ["wrong issuer"], ["wrong audience"],
        ["untrusted signing key"], ["signature removed"], ["alg none"],
    ];

    /// <summary>The Authorization header of a row, with its times relative to now.</summary>
    internal static string? AuthorizationFor(string row)
    {
        var user = TestUser.Admin();
        var now = DateTime.UtcNow;
        return row switch
        {
            "no header" => null,
            "empty bearer" => "Bearer ",
            "not a JWT" => "Bearer not-a-token",
            "expired beyond clock skew" =>
                "Bearer " + TestTokenIssuer.Issue(user, notBefore: now.AddHours(-2), expires: now.AddMinutes(-5)),
            // The API allows 30 s of clock skew (AuthenticationExtensions.cs). 60 s is past it, but inside the
            // library's default of 5 min, so this row fails if the skew falls back to the default.
            "expired 60 s ago, past the 30 s clock skew" =>
                "Bearer " + TestTokenIssuer.Issue(user, notBefore: now.AddHours(-1), expires: now.AddSeconds(-60)),
            "not yet valid" =>
                "Bearer " + TestTokenIssuer.Issue(user, notBefore: now.AddMinutes(10), expires: now.AddMinutes(30)),
            "wrong issuer" => "Bearer " + TestTokenIssuer.Issue(user, issuer: "http://evil.test/realms/HospitalRealm"),
            "wrong audience" => "Bearer " + TestTokenIssuer.Issue(user, audience: "other-api"),
            "untrusted signing key" => "Bearer " + TestTokenIssuer.Issue(user, signingKey: TestTokenIssuer.UntrustedKey),
            "signature removed" => "Bearer " + RemoveSignature(TestTokenIssuer.Issue(user)),
            "alg none" => "Bearer " + TestTokenIssuer.IssueUnsigned(user),
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "no such row"),
        };
    }

    [Theory]
    [MemberData(nameof(InvalidAuthorizationHeaders))]
    public async Task ProtectedEndpoint_InvalidToken_Returns401(string row)
    {
        using var client = _factory.ClientWithAuthorization(AuthorizationFor(row));

        var response = await client.GetAsync(ProtectedPath);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        // Refused by the bearer-token check, which names its scheme, not by anything after it.
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    [Trait("Suite", "Smoke")]
    public async Task ProtectedEndpoint_ValidToken_Returns200()
    {
        using var client = _factory.ClientFor(TestUser.Admin());

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ProtectedPath)).StatusCode);
    }

    /// <summary>The other side of the 30 s skew boundary: a token that expired 10 s ago is still accepted.</summary>
    [Fact]
    public async Task ProtectedEndpoint_TokenExpiredWithinClockSkew_Returns200()
    {
        var now = DateTime.UtcNow;
        using var client = _factory.ClientWithAuthorization(
            "Bearer " + TestTokenIssuer.Issue(TestUser.Admin(), notBefore: now.AddHours(-1), expires: now.AddSeconds(-10)));

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ProtectedPath)).StatusCode);
    }

    /// <summary>
    /// The exact 30 s between the two rows above, read from the running API's options: a request at 29, 30 or 31 s would
    /// depend on how fast the machine is. That the API applies the options is what the rows at 10 s and 60 s show.
    /// </summary>
    [Fact]
    public void RunningApi_AllowsExactly30SecondsOfClockSkew()
    {
        var options = _factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);

        Assert.Equal((true, new TimeSpan(0, 0, 30)),
            (options.TokenValidationParameters.ValidateLifetime, options.TokenValidationParameters.ClockSkew));
    }

    private static string RemoveSignature(string token) => token[..(token.LastIndexOf('.') + 1)];
}
