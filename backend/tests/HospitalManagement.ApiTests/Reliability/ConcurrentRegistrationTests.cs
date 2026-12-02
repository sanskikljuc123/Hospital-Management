using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-049: registrations of the same person that arrive at the same moment (BUSINESS_FLOWS F-02.8). The service checks
/// "is the email free?" and then inserts; requests can both pass the check, so only the unique index on the email can
/// decide between them (RISK_REGISTER Q-054, Q-055), as for bookings (R-048).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class ConcurrentRegistrationTests
{
    private const int Parallel = 10;
    private const string DuplicateDetail = "A patient with this email is already registered."; // Q-056 (rule 2)

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public ConcurrentRegistrationTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.8")]
    public async Task SameEmailRegisteredInParallel_ExactlyOneIsSaved_TheOthersGet409WithTheSameText()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var email = $"parallel.{tag}@hospital.test";
        var serviceId = await _data.ServiceIdAsync();
        var users = Enumerable.Range(0, Parallel).Select(i => i % 2 == 0 ? TestUser.Nurse() : TestUser.Admin()).ToList();
        var clients = users.Select(u => _factory.ClientFor(u)).ToList();
        try
        {
            // Half send the email in another case with spaces: the guard must hold for the normalised value (Q-053, Q-055).
            var responses = await Task.WhenAll(clients.Select((c, i) => c.PostAsJsonAsync("/api/Patient", new
            {
                userName = $"Parallel {tag} {i}",
                phone = 40000000,
                email = i % 2 == 0 ? email : $" PARALLEL.{tag}@Hospital.Test ",
                serviceId
            }, TestData.Json)));

            Assert.Equal("201, " + string.Join(", ", Enumerable.Repeat("409", Parallel - 1)),
                string.Join(", ", responses.Select(r => (int)r.StatusCode).OrderBy(s => s)));
            var details = await Task.WhenAll(responses.Where(r => r.StatusCode == HttpStatusCode.Conflict)
                .Select(async r => (await r.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("detail").GetString()));
            Assert.Equal(Enumerable.Repeat(DuplicateDetail, Parallel - 1), details);
            // Rule 20: the invariant in the stored state, after every request has finished.
            using var admin = _data.Admin;
            var saved = Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/Patient", TestData.Json)).EnumerateArray(),
                p => p.GetProperty("userName").GetString()!.StartsWith($"Parallel {tag} ", StringComparison.Ordinal));
            Assert.Equal(email, saved.GetProperty("email").GetString());
            var created = await Task.WhenAll(users.Select(async u => (await admin.GetFromJsonAsync<JsonElement>(
                $"/api/AuditLog?action=Patient.Created&userId={Uri.EscapeDataString(u.Subject)}", TestData.Json)).GetArrayLength()));
            Assert.Equal(1, created.Sum());
        }
        finally
        {
            clients.ForEach(c => c.Dispose());
        }
    }
}
