using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// Who may register and edit patients (BUSINESS_FLOWS F-02; RISK_REGISTER Q-017, Q-026, Q-035): an administrator or a
/// nurse. A doctor, a patient or a user without a hospital role gets 403 with an empty body, for an existing or a
/// missing id, and nothing is saved or audited (F-02.4, F-02.6).
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class PatientWriteAccessTests
{
    private const int MissingId = TestData.MissingId;
    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public PatientWriteAccessTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    // ---------- Doctor: refused, nothing written (F-02.6) ----------

    [Theory]
    [InlineData("linkedDoctor")]
    [InlineData("unlinkedDoctor")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.6")]
    public async Task CreatePatient_AsDoctor_ValidBody_Returns403_AndCreatesNothing(string kind) =>
        await AssertCreateRefusedAsync(await RefusedUserAsync(kind));

    [Theory]
    [InlineData("linkedDoctor")]
    [InlineData("unlinkedDoctor")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.6")]
    public async Task UpdatePatient_AsDoctor_ExistingPatient_Returns403_AndChangesNothing(string kind) =>
        await AssertUpdateRefusedAsync(await RefusedUserAsync(kind));

    [Theory]
    [InlineData("linkedDoctor")]
    [InlineData("unlinkedDoctor")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.6")]
    public async Task UpdatePatient_AsDoctor_MissingId_Returns403LikeAnExistingId(string kind)
    {
        using var client = _factory.ClientFor(await RefusedUserAsync(kind));

        var response = await client.PutAsJsonAsync($"/api/Patient/{MissingId}",
            await BodyAsync("Missing Patient", "missing@hospital.test"), TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        // Rule 5: an update that created the missing patient (an upsert) would show here.
        using var admin = _data.Admin;
        await ErrorBody.AssertRefusedAsync(await admin.GetAsync($"/api/Patient/{MissingId}"), HttpStatusCode.NotFound,
            $"Patient with ID {MissingId} not found");
    }

    // ---------- Patient and no role: refused, nothing written (F-02.4) ----------

    [Theory]
    [InlineData("linkedPatient")]
    [InlineData("unlinkedPatient")]
    [InlineData("noRole")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.4")]
    public async Task CreatePatient_AsPatientOrNoRole_ValidBody_Returns403_AndCreatesNothing(string kind) =>
        await AssertCreateRefusedAsync(await RefusedUserAsync(kind));

    [Theory]
    [InlineData("linkedPatient")]
    [InlineData("unlinkedPatient")]
    [InlineData("noRole")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.4")]
    public async Task UpdatePatient_AsPatientOrNoRole_ExistingPatient_Returns403_AndChangesNothing(string kind) =>
        await AssertUpdateRefusedAsync(await RefusedUserAsync(kind));

    // ---------- Admin and Nurse keep access (F-02.1) ----------

    [Theory]
    [InlineData("Admin")]
    [InlineData("Nurse")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.1")]
    public async Task CreatePatient_AsAdminOrNurse_Returns201_AndStoresThePatient(string role)
    {
        var tag = Tag();
        var staff = TestUser.Create("staff", role);
        using var client = _factory.ClientFor(staff);

        var response = await client.PostAsJsonAsync("/api/Patient",
            await BodyAsync($"Test Patient R069 {tag}", $"r069.{tag}@hospital.test"), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        using var admin = _data.Admin;
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{id}", TestData.Json);
        Assert.Equal($"Test Patient R069 {tag}", TestData.FullName(stored));
        Assert.Equal($"r069.{tag}@hospital.test", stored.GetProperty("email").GetString());
        var entries = await admin.GetFromJsonAsync<JsonElement>($"/api/AuditLog?entityType=Patient&entityId={id}", TestData.Json);
        Assert.Contains("Patient.Created", entries.EnumerateArray().Select(e => e.GetProperty("action").GetString()));
        // Positive control for the refused-create check (AssertCreateRefusedAsync): the same audit query, by action and
        // the caller's subject, finds this user's entry. Otherwise its "no entry" could pass on a broken filter.
        var byCaller = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=Patient.Created&userId={Uri.EscapeDataString(staff.Subject)}", TestData.Json);
        Assert.Equal(id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Assert.Single(byCaller.EnumerateArray()).GetProperty("entityId").GetString());
    }

    [Fact]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.1")]
    public async Task UpdatePatient_AsNurse_KeepingTheEmail_Returns200_AndStoresTheChange()
    {
        var patientId = await _data.CreatePatientAsync();
        var tag = Tag();
        using var admin = _data.Admin;
        var email = (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json)).GetProperty("email").GetString()!;
        using var nurse = _factory.ClientFor(TestUser.Nurse());

        // Q-073: a nurse edits name, phone and service; only Admin changes the email (PatientEmailChangeTests).
        var response = await nurse.PutAsJsonAsync($"/api/Patient/{patientId}", await BodyAsync($"Renamed Patient R069 {tag}", email), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json);
        Assert.Equal(($"Renamed Patient R069 {tag}", "+38761400000", email),
            (TestData.FullName(stored), stored.GetProperty("phone").GetString(), stored.GetProperty("email").GetString()));
    }

    // ---------- One allowed role is enough (Q-026, Q-035) ----------

    [Fact]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.1")]
    public async Task CreatePatient_AsDoctorAndNurse_Returns201_AndStoresThePatient()
    {
        var tag = Tag();
        using var client = _factory.ClientFor(TestUser.Create("doctornurse", "Doctor", "Nurse"));

        var response = await client.PostAsJsonAsync("/api/Patient",
            await BodyAsync($"Test Patient R069 {tag}", $"r069.{tag}@hospital.test"), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        using var admin = _data.Admin;
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{id}", TestData.Json);
        Assert.Equal($"Test Patient R069 {tag}", TestData.FullName(stored));
    }

    [Fact]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.1")]
    public async Task UpdatePatient_AsDoctorAndNurse_Returns200_AndStoresTheChange()
    {
        var patientId = await _data.CreatePatientAsync();
        var tag = Tag();
        using var admin = _data.Admin;
        var email = (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json)).GetProperty("email").GetString()!;
        using var client = _factory.ClientFor(TestUser.Create("doctornurse", "Doctor", "Nurse"));

        // Q-073: the email is sent unchanged; only Admin changes it.
        var response = await client.PutAsJsonAsync($"/api/Patient/{patientId}", await BodyAsync($"Renamed Patient R069 {tag}", email), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json);
        Assert.Equal(($"Renamed Patient R069 {tag}", "+38761400000"),
            (TestData.FullName(stored), stored.GetProperty("phone").GetString()));
    }

    [Fact]
    [Trait("Risk", "R-082")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.10")]
    public async Task UpdatePatient_AsDoctorAndNurse_ChangedEmail_Returns403_AndChangesNothing() =>
        // No Admin among the roles (Q-073, Q-081). The 403 comes from the email rule, not the role policy: the same account
        // edits a patient when it keeps the email (positive control, UpdatePatient_AsDoctorAndNurse_Returns200_AndStoresTheChange).
        await AssertUpdateRefusedAsync(TestUser.Create("doctornurse", "Doctor", "Nurse"), changeEmail: true);

    // ---------- Shared checks ----------

    /// <summary>A refused create: 403, empty body, no such patient stored, no Patient.Created entry by this user.</summary>
    private async Task AssertCreateRefusedAsync(TestUser user)
    {
        var tag = Tag();
        var userName = $"Test Patient R069 {tag}";
        using var client = _factory.ClientFor(user);

        var response = await client.PostAsJsonAsync("/api/Patient",
            await BodyAsync(userName, $"r069.{tag}@hospital.test"), TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        using var admin = _data.Admin;
        var patients = await admin.GetFromJsonAsync<JsonElement>("/api/Patient", TestData.Json);
        Assert.DoesNotContain(patients.EnumerateArray(), p => TestData.FullName(p) == userName);
        var created = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=Patient.Created&userId={Uri.EscapeDataString(user.Subject)}", TestData.Json);
        Assert.Empty(created.EnumerateArray());
    }

    /// <summary>A refused update of an existing patient: 403, empty body, the stored patient unchanged, only its creation audited.
    /// The body keeps the patient's email unless <paramref name="changeEmail"/> is set: a changed email is refused to
    /// every role but Admin by the service (R-082), which would hide a role policy that lets the caller in (rule 21).</summary>
    private async Task AssertUpdateRefusedAsync(TestUser user, bool changeEmail = false)
    {
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var stored = await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json);
        var before = stored.GetRawText();
        var email = changeEmail ? "changed.refused@hospital.test" : stored.GetProperty("email").GetString()!;
        using var client = _factory.ClientFor(user);

        var response = await client.PutAsJsonAsync($"/api/Patient/{patientId}",
            await BodyAsync("Changed By A Refused Role", email), TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        var after = (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json)).GetRawText();
        Assert.Equal(before, after);
        var entries = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?entityType=Patient&entityId={patientId}", TestData.Json);
        Assert.Equal(new[] { "Patient.Created" },
            entries.EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToArray());
    }

    // ---------- A registered email gets the same refusal (F-02.9, R-049) ----------

    [Theory]
    [InlineData("linkedDoctor")]
    [InlineData("unlinkedDoctor")]
    [InlineData("linkedPatient")]
    [InlineData("unlinkedPatient")]
    [InlineData("noRole")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.9")]
    public async Task CreatePatient_AsRefusedRole_RegisteredEmail_Returns403LikeANewEmail_AndCreatesNothing(string kind)
    {
        var existingId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var email = (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{existingId}", TestData.Json)).GetProperty("email").GetString()!;
        var user = await RefusedUserAsync(kind);
        var userName = $"Test Patient R049 {Tag()}";
        using var client = _factory.ClientFor(user);

        var response = await client.PostAsJsonAsync("/api/Patient", await BodyAsync(userName, email), TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync()); // as for a new email (CreatePatient_AsDoctor_ValidBody_…)
        // Precondition (rule 18): the email is registered — the same body from a nurse is refused as a duplicate.
        using var nurse = _factory.ClientFor(TestUser.Nurse());
        await ErrorBody.AssertRefusedAsync(await nurse.PostAsJsonAsync("/api/Patient", await BodyAsync(userName, email), TestData.Json),
            HttpStatusCode.Conflict, "A patient with this email is already registered.");
        var patients = await admin.GetFromJsonAsync<JsonElement>("/api/Patient", TestData.Json);
        Assert.Contains(patients.EnumerateArray(), p => p.GetProperty("id").GetInt32() == existingId); // the list is read (rule 4)
        Assert.DoesNotContain(patients.EnumerateArray(), p => TestData.FullName(p) == userName);
        var created = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?action=Patient.Created&userId={Uri.EscapeDataString(user.Subject)}", TestData.Json);
        Assert.Empty(created.EnumerateArray()); // positive control: CreatePatient_AsAdminOrNurse_Returns201_AndStoresThePatient
    }

    [Theory]
    [InlineData("linkedDoctor")]
    [InlineData("unlinkedDoctor")]
    [InlineData("linkedPatient")]
    [InlineData("unlinkedPatient")]
    [InlineData("noRole")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-069")]
    [Trait("Scenario", "F-02.9")]
    public async Task UpdatePatient_AsRefusedRole_ToAnotherPatientsEmail_Returns403_AndChangesNothing(string kind)
    {
        var otherId = await _data.CreatePatientAsync();
        var patientId = await _data.CreatePatientAsync();
        using var admin = _data.Admin;
        var other = (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{otherId}", TestData.Json)).GetRawText();
        var before = (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json)).GetRawText();
        var email = (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{otherId}", TestData.Json)).GetProperty("email").GetString()!;
        using var client = _factory.ClientFor(await RefusedUserAsync(kind));
        var body = await BodyAsync($"Changed R049 {Tag()}", email);

        var response = await client.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        // Precondition (rule 18): the same body from an administrator is refused as a duplicate (only Admin changes an email, Q-073).
        await ErrorBody.AssertRefusedAsync(await admin.PutAsJsonAsync($"/api/Patient/{patientId}", body, TestData.Json),
            HttpStatusCode.Conflict, "A patient with this email is already registered.");
        Assert.Equal((before, other), (
            (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{patientId}", TestData.Json)).GetRawText(),
            (await admin.GetFromJsonAsync<JsonElement>($"/api/Patient/{otherId}", TestData.Json)).GetRawText()));
        var entries = await admin.GetFromJsonAsync<JsonElement>(
            $"/api/AuditLog?entityType=Patient&entityId={patientId}", TestData.Json);
        Assert.Equal(new[] { "Patient.Created" },
            entries.EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToArray());
    }

    private async Task<TestUser> RefusedUserAsync(string kind) => kind switch
    {
        "linkedDoctor" => (await _data.LinkedDoctorAsync()).User,
        "unlinkedDoctor" => TestUser.Doctor(),
        "linkedPatient" => (await _data.LinkedPatientAsync()).User,
        "unlinkedPatient" => TestUser.Patient(),
        "noRole" => TestUser.NoRole(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // A phone other than TestData.Phone, so an edit with this body changes the phone of a patient of CreatePatientAsync.
    private async Task<object> BodyAsync(string name, string email) =>
        TestData.NewPatient(name, email, await _data.ServiceIdAsync(), phone: "+38761400000");

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
}
