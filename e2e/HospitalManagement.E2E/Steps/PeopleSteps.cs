using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// The people of a scenario: their accounts, patient records and entries in the list of doctors (BUSINESS_FLOWS F-01,
/// F-02). Data is synthetic and created for the scenario (BUSINESS_FLOWS §4).
/// </summary>
[Binding]
public sealed class PeopleSteps
{
    private static readonly string[] FirstSignInWithLink = ["User.AutoLinked", "User.Login", "User.Provisioned"];

    private readonly BrowserSession _browser;
    private readonly ScenarioAccounts _accounts;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly ScenarioCleanUp _cleanUp;

    public PeopleSteps(BrowserSession browser, ScenarioAccounts accounts, ScenarioPeople people, ScenarioApis apis, ScenarioCleanUp cleanUp)
    {
        _browser = browser;
        _accounts = accounts;
        _people = people;
        _apis = apis;
        _cleanUp = cleanUp;
    }

    [Given("{person} has signed in")]
    public Task SignedIn(Person person) => _apis.SignInAsync(person);

    /// <summary>
    /// One row per person: a patient record or an entry in the list of doctors, and with "yes" under "account" a
    /// Keycloak account of that role that is connected to it.
    /// </summary>
    [Given("{person} has registered these people")]
    public async Task Registered(Person administrator, DataTable table)
    {
        await _apis.SignInAsync(administrator);
        foreach (var row in table.Rows)
        {
            var person = Person.Named(row["name"], row["role"]);
            var withAccount = row["account"] switch
            {
                "yes" => true,
                "no" => false,
                var other => throw new ArgumentException($"Write \"yes\" or \"no\" under \"account\", not \"{other}\"", nameof(table)),
            };
            if (person.Role == "Patient" && row["department"].Length == 0) await RegisterPatientAsync(administrator, person, withAccount);
            else if (person.Role == "Doctor") await RegisterDoctorAsync(administrator, person, row["department"], withAccount);
            else throw new ArgumentException($"Only patients, without a department, and doctors can be registered, not {person}", nameof(table));
        }
    }

    // ---------- Patients ----------

    private async Task RegisterPatientAsync(Person administrator, Person patient, bool withAccount)
    {
        var admin = _apis.Of(administrator);
        var services = await admin.ReadExistingAsync("/api/Service");
        // A service already there: one that a patient uses cannot be deleted, so a new one would stay on the stack and
        // fill the service pickers of later scenarios. The first run of a stack without sample data has none.
        var serviceId = services.GetArrayLength() > 0
            ? services.EnumerateArray().Select(s => s.GetProperty("id").GetInt32()).Min()
            : await admin.CreateAsync("/api/Service", new { name = $"E2E service {_people.Code}" });
        _people.AddPatientRecord(patient, await _cleanUp.CreateAsync(admin, "/api/Patient", new
        {
            firstName = patient.FirstName, lastName = _people.LastName(patient), dateOfBirth = "1985-05-20",
            phone = "+447700900100", email = _people.Email(patient), serviceId,
        }));
        if (withAccount) await ConnectAccountAsync(patient);
    }

    private async Task ConnectAccountAsync(Person patient)
    {
        await _accounts.CreateAsync(patient);
        await FirstSignInAsync(patient);
        // One precondition, so a failure shows what the first sign-in did instead (rule 18).
        Assert.Equal((_people.PatientId(patient), string.Join(", ", FirstSignInWithLink)),
            (await LinkedPatientIdAsync(patient), string.Join(", ", await AuditedAsync(patient))));
    }

    /// <summary>
    /// The account carries the patient's email, verified by Keycloak, and only the Patient role, so its first sign-in
    /// links it to the record (RISK_REGISTER Q-105, F-01.9).
    /// </summary>
    private async Task FirstSignInAsync(Person patient)
    {
        await _apis.SignInAsync(patient);
        // The web application's first request of the session links the account and answers only after the link is
        // saved; a request sent while it runs is not a new sign-in and answers at once. Wait until the browser's
        // requests have been answered (rule 9).
        await _browser.Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    }

    private async Task<int?> LinkedPatientIdAsync(Person patient)
    {
        var patientId = (await UserAsync(patient)).GetProperty("patientId");
        return patientId.ValueKind == JsonValueKind.Null ? null : patientId.GetInt32();
    }

    // The browser's first requests run at the same time: one records the sign-in while another may already link the
    // account, so the order of these entries is not fixed.
    private async Task<string[]> AuditedAsync(Person person)
    {
        var userId = (await UserAsync(person)).GetProperty("id").GetInt32();
        var audit = await _apis.Of(Person.Administrator).ReadExistingAsync($"/api/AuditLog?entityType=User&entityId={userId}");
        return audit.EnumerateArray().Select(e => e.GetProperty("action").GetString()!).Order(StringComparer.Ordinal).ToArray();
    }

    // The same preparation step by step, for the scenario of SignIn.feature that is about it.
    [Given("{person} has an account with the same email address")]
    public Task AccountWithTheSameEmail(Person patient) => _accounts.CreateAsync(patient);

    [When("{person} signs in for the first time")]
    public Task SignsInForTheFirstTime(Person patient) => FirstSignInAsync(patient);

    [Then("the account is connected to the patient {person}")]
    public async Task AccountConnected(Person patient) =>
        Assert.Equal(_people.PatientId(patient), await LinkedPatientIdAsync(patient));

    [Then("the audit log has {string}, {string} and {string} once each for the account")]
    public async Task AccountAudited(string first, string second, string third) =>
        Assert.Equal(new[] { first, second, third }.Order(StringComparer.Ordinal), await AuditedAsync(Person.Named("Nina Kovac")));

    // ---------- Doctors and nurses ----------

    /// <summary>
    /// The account signs in once before the entry exists, because a doctor's sign-in links an entry with its email on
    /// its own (Q-147), and here the administrator links it.
    /// </summary>
    private async Task RegisterDoctorAsync(Person administrator, Person doctor, string department, bool withAccount)
    {
        if (withAccount)
        {
            await _accounts.CreateAsync(doctor);
            await _apis.SignInAsync(doctor);
        }
        var admin = _apis.Of(administrator);
        _people.AddDoctorEntry(doctor, await _cleanUp.CreateAsync(admin, "/api/Doctor", new
        {
            firstName = doctor.FirstName, lastName = _people.LastName(doctor),
            departmentId = department.Length > 0 ? await DepartmentIdAsync(department) : (int?)null,
            address = "1 Test Street", birthday = "1980-01-02", serviceIds = Array.Empty<int>(),
            // A manual link needs the account's email on the entry (Q-128, R-131).
            email = _people.Email(doctor), employeeNumber = $"E2E-{doctor.FirstName[0]}{_people.Code}",
        }));
        if (!withAccount) return;
        var userId = (await UserAsync(doctor)).GetProperty("id").GetInt32();
        var (status, _) = await admin.PutAsync($"/api/User/{userId}/link", new { doctorId = _people.DoctorId(doctor) });
        if (status != HttpStatusCode.OK)
            throw new InvalidOperationException($"The account of {doctor} was not linked: {(int)status}");
    }

    [Given("{person} works in the {string} department")]
    public async Task NurseWorksIn(Person nurse, string department)
    {
        Assert.Equal("Nurse", nurse.Role);
        var nurses = await _apis.Of(Person.Administrator).ReadExistingAsync("/api/Nurse");
        var entry = nurses.EnumerateArray().Single(n =>
            $"{n.GetProperty("firstName").GetString()} {n.GetProperty("lastName").GetString()}" == nurse.Name);
        Assert.Equal(await DepartmentIdAsync(department), entry.GetProperty("departmentId").GetInt32());
    }

    // ---------- Helpers ----------

    private async Task<int> DepartmentIdAsync(string name) =>
        (await _apis.Of(Person.Administrator).ReadExistingAsync("/api/Department")).EnumerateArray()
            .Single(d => d.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();

    private async Task<JsonElement> UserAsync(Person person) =>
        (await _apis.Of(Person.Administrator).ReadExistingAsync("/api/User")).EnumerateArray()
            .Single(u => u.GetProperty("userName").GetString() == _accounts.CredentialsFor(person).UserName);
}
