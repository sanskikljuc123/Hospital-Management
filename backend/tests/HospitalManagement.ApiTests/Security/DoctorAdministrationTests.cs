using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// A doctor's HR data (RISK_REGISTER Q-147, BUSINESS_FLOWS F-18): the administrator enters the official email and the
/// employee number, unique among doctors and nurses; only an administrator reads them and the linked account; the
/// email of a linked doctor is kept. The service rules are unit tested (DoctorServiceTests); these tests check what
/// only the API sees: the DTO attributes, the unique indexes and the JSON each role receives.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Security")]
public class DoctorAdministrationTests
{
    private const string EmailTaken = "An employee with this email already exists.";
    private const string NumberTaken = "An employee with this employee number already exists.";

    // What every role but Admin reads about a doctor: a closed list, without the HR fields (Q-147 1) and without the
    // birthday and home address (Q-148, Q-151).
    private static readonly string[] PublicFields = ["id", "firstName", "lastName", "departmentId", "serviceIds", "acceptsAppointments"];

    private readonly ApiFactory _factory;
    private readonly TestData _data;

    public DoctorAdministrationTests(ApiFixture fixture)
    {
        _factory = fixture.Factory;
        _data = new TestData(_factory);
    }

    private static string UniqueEmail() => $"doctor.{Guid.NewGuid():N}@hospital.test";

    private static string UniqueNumber() => "TEST-" + Guid.NewGuid().ToString("N")[..12];

    private static Dictionary<string, object?> Body(string lastName, string email, string number) => new()
    {
        ["firstName"] = "Test", ["lastName"] = lastName, ["serviceIds"] = Array.Empty<int>(), ["email"] = email,
        ["employeeNumber"] = number
    };

    private async Task<JsonElement> DoctorAsAdminAsync(int doctorId)
    {
        using var admin = _data.Admin;
        return await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);
    }

    [Theory]
    [InlineData("POST", "email", null, "Email")]
    [InlineData("POST", "email", "   ", "Email")]
    [InlineData("POST", "email", "no-at-sign", "Email")]
    [InlineData("POST", "email", "321", "Email")]
    [InlineData("POST", "employeeNumber", null, "EmployeeNumber")]
    [InlineData("POST", "employeeNumber", "", "EmployeeNumber")]
    [InlineData("POST", "employeeNumber", "21", "EmployeeNumber")]
    [InlineData("PUT", "email", null, "Email")]
    [InlineData("PUT", "employeeNumber", "21", "EmployeeNumber")]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.1")]
    public async Task CreateOrUpdateDoctor_EmailOrEmployeeNumberMissingBlankMalformedOrTooLong_Returns400NamingTheField(
        string method, string member, string? value, string field)
    {
        var lastName = "Contact " + Guid.NewGuid().ToString("N")[..8];
        var body = Body(lastName, UniqueEmail(), UniqueNumber());
        // "321" and "21" stand for one character over the limit (Q-147: 320 and 20).
        body[member] = value switch
        {
            "321" => new string('a', 307) + "@hospital.test",
            "21" => new string('D', 21),
            _ => value
        };
        // The doctor a PUT row edits; a POST row must leave it unchanged too.
        var existingId = await _data.CreateDoctorAsync();
        var before = await DoctorAsAdminAsync(existingId);
        using var admin = _data.Admin;

        var response = method == "POST"
            ? await admin.PostAsJsonAsync("/api/Doctor", body, TestData.Json)
            : await admin.PutAsJsonAsync($"/api/Doctor/{existingId}", body, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.BadRequest, []);
        Assert.Equal(new[] { field }, problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).ToArray());
        var doctors = await admin.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json);
        Assert.DoesNotContain(doctors.EnumerateArray(), d => d.GetProperty("lastName").GetString() == lastName);
        Assert.Equal(before.GetRawText(), (await DoctorAsAdminAsync(existingId)).GetRawText());
    }

    [Fact]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.1")]
    public async Task CreateDoctor_EmailOf320AndNumberOf20Characters_Returns201_AndIsReadNormalised()
    {
        var local = "D" + Guid.NewGuid().ToString("N") + new string('A', 320 - 33 - "@HOSPITAL.TEST".Length);
        var email = local + "@HOSPITAL.TEST"; // exactly 320: the length limit applies to the text as sent
        var number = "T" + Guid.NewGuid().ToString("N")[..19];
        using var admin = _data.Admin;

        using var response = await admin.PostAsJsonAsync("/api/Doctor", Body("Limit", email, number), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        var read = await DoctorAsAdminAsync(id);
        Assert.Equal((email.ToLowerInvariant(), number, 320, false),
            (read.GetProperty("email").GetString(), read.GetProperty("employeeNumber").GetString(),
                read.GetProperty("email").GetString()!.Length, read.TryGetProperty("linkedUserName", out _)));
    }

    [Theory]
    [InlineData("doctor", "email", EmailTaken)]
    [InlineData("doctor", "employeeNumber", NumberTaken)]
    [InlineData("nurse", "email", EmailTaken)]
    [InlineData("nurse", "employeeNumber", NumberTaken)]
    [Trait("Risk", "R-133")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.2")]
    public async Task CreateDoctor_EmailOrNumberUsedByADoctorOrANurse_Returns409WithTheFixedDetail_RevealingNothing(string holder,
        string member, string detail)
    {
        var email = UniqueEmail();
        var number = UniqueNumber();
        var holderName = "Holder " + Guid.NewGuid().ToString("N")[..8];
        using var admin = _data.Admin;
        using var first = holder == "doctor"
            ? await admin.PostAsJsonAsync("/api/Doctor", Body(holderName, email, number), TestData.Json)
            : await admin.PostAsJsonAsync("/api/Nurse",
                new { firstName = "Test", lastName = holderName, email, employeeNumber = number }, TestData.Json);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode); // rule 18
        var lastName = "Second " + Guid.NewGuid().ToString("N")[..8];
        var body = Body(lastName, UniqueEmail(), UniqueNumber());
        // The same value in another letter case and with spaces around it, for the email.
        body[member] = member == "email" ? "  " + email.ToUpperInvariant() + " " : number;

        var response = await admin.PostAsJsonAsync("/api/Doctor", body, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [email, number, holderName]);
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        var doctors = await admin.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json);
        Assert.DoesNotContain(doctors.EnumerateArray(), d => d.GetProperty("lastName").GetString() == lastName);
    }

    [Theory]
    [InlineData("email", EmailTaken)]
    [InlineData("employeeNumber", NumberTaken)]
    [Trait("Risk", "R-133")]
    [Trait("Risk", "R-017")]
    [Trait("Scenario", "F-18.2")]
    public async Task CreateNurse_EmailOrNumberUsedByADoctor_Returns409WithTheFixedDetail_RevealingNothing(string member, string detail)
    {
        var email = UniqueEmail();
        var number = UniqueNumber();
        using var admin = _data.Admin;
        using var first = await admin.PostAsJsonAsync("/api/Doctor", Body("Holder", email, number), TestData.Json);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode); // rule 18
        var lastName = "Second " + Guid.NewGuid().ToString("N")[..8];
        var body = new Dictionary<string, object>
        {
            ["firstName"] = "Test", ["lastName"] = lastName, ["email"] = UniqueEmail(), ["employeeNumber"] = UniqueNumber()
        };
        body[member] = member == "email" ? email : number;

        var response = await admin.PostAsJsonAsync("/api/Nurse", body, TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [email, number]);
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
        var nurses = await admin.GetFromJsonAsync<JsonElement>("/api/Nurse", TestData.Json);
        Assert.DoesNotContain(nurses.EnumerateArray(), n => n.GetProperty("lastName").GetString() == lastName);
    }

    [Fact]
    [Trait("Risk", "R-133")]
    [Trait("Scenario", "F-18.2")]
    public async Task CreateDoctor_EmailOfAPatient_Returns201()
    {
        // A doctor may be a patient of the hospital too (Q-147 5).
        var email = UniqueEmail();
        await _data.CreatePatientAsync(email);
        using var admin = _data.Admin;

        using var response = await admin.PostAsJsonAsync("/api/Doctor", Body("Patient Too", email, UniqueNumber()), TestData.Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>(TestData.Json)).GetProperty("id").GetInt32();
        Assert.Equal(email, (await DoctorAsAdminAsync(id)).GetProperty("email").GetString());
    }

    public static TheoryData<string, string> NonAdminReads => new()
    {
        { "the linked doctor", "list" }, { "the linked doctor", "by id" },
        { "a nurse", "list" }, { "a nurse", "by id" },
        { "a patient", "list" }, { "a patient", "by id" },
    };

    [Theory]
    [InlineData("Admin")]
    [InlineData("Nurse")]
    [InlineData("Patient")]
    [Trait("Risk", "R-055")]
    [Trait("Risk", "R-132")]
    [Trait("Scenario", "F-12.4")]
    public async Task GetDoctor_AcceptsAppointments_IsTheSameForEveryRole(string role)
    {
        var (left, leftId) = await _data.LinkedDoctorAsync();
        var (_, activeId) = await _data.LinkedDoctorAsync();
        using var admin = _data.Admin;
        using var deactivated = await admin.PutAsJsonAsync($"/api/User/{await _data.ProvisionAsync(left)}/status", new { isActive = false }, TestData.Json);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode); // setup (rule 18)
        using var client = _factory.ClientFor(TestUser.Create("reader", role));

        var list = (await client.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json)).EnumerateArray()
            .ToDictionary(d => d.GetProperty("id").GetInt32(), d => d.GetProperty("acceptsAppointments").GetBoolean());
        var single = await client.GetFromJsonAsync<JsonElement>($"/api/Doctor/{leftId}", TestData.Json);

        Assert.Equal((false, true), (list[leftId], list[activeId]));
        Assert.False(single.GetProperty("acceptsAppointments").GetBoolean(), "a doctor with a deactivated account takes no appointments");
    }

    [Theory]
    [MemberData(nameof(NonAdminReads))]
    [Trait("Risk", "R-132")]
    [Trait("Risk", "R-068")]
    [Trait("Risk", "R-054")]
    [Trait("Scenario", "F-18.7")]
    [Trait("Scenario", "F-18.10")]
    public async Task GetDoctor_NonAdminRole_SeesOnlyTheDirectoryEntry(string reader, string read)
    {
        var (account, doctorId) = await _data.LinkedDoctorAsync();
        var admin = await DoctorAsAdminAsync(doctorId);
        var number = admin.GetProperty("employeeNumber").GetString()!;
        // Positive control: the fields exist and hold these values (rule 4); TestData stores this address.
        Assert.Equal((account.Email, "1 Test Street"),
            (admin.GetProperty("email").GetString(), admin.GetProperty("address").GetString()));
        var user = reader switch
        {
            "the linked doctor" => account,
            "a nurse" => TestUser.Nurse(),
            _ => TestUser.Patient()
        };
        using var client = _factory.ClientFor(user);

        using var response = await client.GetAsync(read == "list" ? "/api/Doctor" : $"/api/Doctor/{doctorId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        var item = read == "list"
            ? Assert.Single(json.RootElement.EnumerateArray(), d => d.GetProperty("id").GetInt32() == doctorId)
            : json.RootElement;
        Assert.Equal(PublicFields, item.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.All(new[] { account.Email!, account.UserName, number, "1 Test Street", "1980-01-01" },
            value => Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("list")]
    [InlineData("by id")]
    [Trait("Risk", "R-068")]
    [Trait("Risk", "R-059")]
    [Trait("Scenario", "F-18.10")]
    public async Task GetDoctor_Admin_SeesBirthdayAndAddress(string read)
    {
        // The edit form needs both: a PUT replaces every field (R-059).
        var doctorId = await _data.CreateDoctorAsync();
        using var admin = _data.Admin;

        var doctor = read == "list"
            ? Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json)).EnumerateArray(),
                d => d.GetProperty("id").GetInt32() == doctorId)
            : await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{doctorId}", TestData.Json);

        // The values TestData.CreateDoctorAsync stores; the birthday compared as a date (rule 17).
        Assert.Equal((new DateTime(1980, 1, 1), "1 Test Street"),
            (JsonBody.Member(doctor, "birthday").GetDateTime().Date, JsonBody.Member(doctor, "address").GetString()));
    }

    /// <summary>
    /// Only the doctor endpoints may answer with a doctor's birthday or home address: the two reads leave them out for
    /// every role but Admin, and the writes are Admin-only. A new endpoint that declares such an answer fails here
    /// until it is reviewed and filtered (R-137, Q-151).
    /// </summary>
    [Fact]
    [Trait("Risk", "R-137")]
    [Trait("Scenario", "F-18.10")]
    public void OnlyTheDoctorEndpoints_DeclareAnAnswerWithABirthdayOrAddress()
    {
        static Type Element(Type type) =>
            type.IsArray ? type.GetElementType()!
            : type.IsGenericType && typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ? type.GetGenericArguments()[0]
            : type;
        static bool HasPersonalField(Type type) =>
            Element(type).GetProperty("Birthday") != null || Element(type).GetProperty("Address") != null;
        // The answer itself, or one of its properties (e.g. an appointment that embeds a doctor).
        static bool Carries(Type type) =>
            HasPersonalField(type) || Element(type).GetProperties().Any(p => p.PropertyType != typeof(string) && HasPersonalField(p.PropertyType));

        var found = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            // The actions' own [ProducesResponseType] attributes: reading them as IProducesResponseTypeMetadata found none.
            .Where(e => e.Metadata.OfType<Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute>()
                .Any(m => m.StatusCode is >= 200 and < 300 && m.Type is { } type && Carries(type)))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                .Select(m => $"{m} /{e.RoutePattern.RawText?.TrimStart('/')}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "GET /api/Doctor", "GET /api/Doctor/{id}", "POST /api/Doctor", "PUT /api/Doctor/{id}" }, found);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("by id")]
    [Trait("Risk", "R-132")]
    [Trait("Risk", "R-136")]
    [Trait("Scenario", "F-18.7")]
    public async Task GetDoctor_Admin_SeesEmailNumberAndLinkedUserName_LeftOutBeforeTheFirstSignIn(string read)
    {
        var (account, linkedId) = await _data.LinkedDoctorAsync();
        var waitingEmail = UniqueEmail();
        var waitingId = await _data.CreateDoctorAsync(email: waitingEmail);
        using var admin = _data.Admin;

        async Task<JsonElement> ReadAsync(int id) => read == "list"
            ? Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json)).EnumerateArray(),
                d => d.GetProperty("id").GetInt32() == id)
            : await admin.GetFromJsonAsync<JsonElement>($"/api/Doctor/{id}", TestData.Json);
        var linked = await ReadAsync(linkedId);
        var waiting = await ReadAsync(waitingId);

        Assert.Equal<(string?, string?, string?, bool)>((account.Email, account.UserName, waitingEmail, false),
            (JsonBody.Member(linked, "email").GetString(), JsonBody.Member(linked, "linkedUserName").GetString(),
                JsonBody.Member(waiting, "email").GetString(), waiting.TryGetProperty("linkedUserName", out _)));
        Assert.StartsWith("TEST-D", JsonBody.Member(linked, "employeeNumber").GetString());
    }

    [Fact]
    [Trait("Risk", "R-134")]
    [Trait("Scenario", "F-18.3")]
    public async Task PutDoctor_UnknownId_Returns404WithTheReason_AndCreatesNothing()
    {
        // The row is read with a lock (FOR UPDATE); an id with no row is a 404, not a server error.
        const int unknownId = int.MaxValue;
        var lastName = "Missing " + Guid.NewGuid().ToString("N")[..8];
        using var admin = _data.Admin;

        var response = await admin.PutAsJsonAsync($"/api/Doctor/{unknownId}", Body(lastName, UniqueEmail(), UniqueNumber()),
            TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.NotFound, []);
        Assert.Equal($"Doctor with ID {unknownId} not found", problem.GetProperty("detail").GetString());
        var doctors = await admin.GetFromJsonAsync<JsonElement>("/api/Doctor", TestData.Json);
        Assert.DoesNotContain(doctors.EnumerateArray(), d => d.GetProperty("lastName").GetString() == lastName);
    }

    [Fact]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.3")]
    public async Task PutDoctor_NewEmailOfALinkedDoctor_Returns409WithTheFixedDetail_AndChangesNothing()
    {
        var (account, doctorId) = await _data.LinkedDoctorAsync();
        var userId = await _data.ProvisionAsync(account);
        var auditBefore = await _data.AuditActionsAsync("Doctor", doctorId);
        var before = await DoctorAsAdminAsync(doctorId);
        using var admin = _data.Admin;

        var response = await admin.PutAsJsonAsync($"/api/Doctor/{doctorId}",
            Body(before.GetProperty("lastName").GetString()!, UniqueEmail(), before.GetProperty("employeeNumber").GetString()!),
            TestData.Json);

        var problem = ErrorBody.AssertRevealsNothing(response, await response.Content.ReadAsStringAsync(), HttpStatusCode.Conflict,
            [account.Email!]);
        Assert.Equal("The email of a doctor who is linked to an account cannot be changed. Remove the link first.",
            problem.GetProperty("detail").GetString());
        Assert.Equal(account.Email, (await DoctorAsAdminAsync(doctorId)).GetProperty("email").GetString());
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToDoctorAsync(doctorId));
        Assert.Equal(auditBefore, await _data.AuditActionsAsync("Doctor", doctorId));
    }

    [Fact]
    [Trait("Risk", "R-130")]
    [Trait("Scenario", "F-18.4")]
    public async Task PutDoctor_LinkedToAPatientAccountBeforeTheRules_NameChanged_Returns200_AndKeepsTheLink()
    {
        // A link made before Q-147 to an account without the Doctor role is kept (Q-147 4).
        var account = TestUser.Patient();
        var doctorId = await _data.CreateDoctorAsync();
        await _data.LinkDoctorInDatabaseAsync(account, doctorId);
        var userId = await _data.ProvisionAsync(account);
        var before = await DoctorAsAdminAsync(doctorId);
        var lastName = "Renamed " + Guid.NewGuid().ToString("N")[..8];
        using var admin = _data.Admin;

        using var response = await admin.PutAsJsonAsync($"/api/Doctor/{doctorId}",
            Body(lastName, before.GetProperty("email").GetString()!, before.GetProperty("employeeNumber").GetString()!), TestData.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(lastName, (await DoctorAsAdminAsync(doctorId)).GetProperty("lastName").GetString());
        Assert.Equal(new[] { userId }, await _data.UsersLinkedToDoctorAsync(doctorId));
    }
}
