using System.Net;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Only an administrator reads the audit trail (SECURITY_TESTING §2, `GET /api/AuditLog`). The role matrix checks the
/// status for the same endpoint; this test, added by Q-064, adds that the refusal carries nothing and that the query it
/// refuses has an entry to withhold.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class AuditLogAccessTests
{
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public AuditLogAccessTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    [Theory]
    [InlineData("Doctor")]
    [InlineData("Nurse")]
    [InlineData("Patient")]
    [Trait("Risk", "R-005")]
    [Trait("Scenario", "F-14.2")]
    public async Task GetAuditLog_AsNonAdmin_Returns403_WithEmptyBody(string role)
    {
        var (patient, patientId) = await _data.LinkedPatientAsync();
        using var client = _factory.ClientFor(role == "Patient" ? patient : TestUser.Create("staff", role));

        var response = await client.GetAsync($"/api/AuditLog?entityType=Patient&entityId={patientId}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        // Positive control (rule 4): the same query has an entry to withhold, about this very patient.
        Assert.Equal(new[] { "Patient.Created" }, await _data.AuditActionsAsync("Patient", patientId));
    }
}
