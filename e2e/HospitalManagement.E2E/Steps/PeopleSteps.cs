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

    public PeopleSteps(BrowserSession browser, ScenarioAccounts accounts, ScenarioPeople people, ScenarioApis apis)
    {
        _browser = browser;
        _accounts = accounts;
        _people = people;
        _apis = apis;
    }

    [Given("{person} has signed in")]
    [Given("{person} has signed in once, so that the application knows the account")]
    public Task SignedIn(Person person) => _apis.SignInAsync(person);

    [Given("{person} has an account with the role {string}")]
    public Task AccountWithRole(Person person, string role)
    {
        Assert.Equal(person.Role, role);
        return _accounts.CreateAsync(person);
    }

    // ---------- Patients ----------

    [Given("{person} has created a patient record for {person}")]
    public async Task PatientRecordCreated(Person administrator, Person patient)
    {
        var admin = _apis.Of(administrator);
        var (servicesStatus, services) = await admin.GetAsync("/api/Service");
        Assert.Equal(HttpStatusCode.OK, servicesStatus);
        // A service already there: one that a patient uses cannot be deleted, so a new one would stay on the stack and
        // fill the service pickers of later scenarios. The first run of a stack without sample data has none.
        var serviceId = services.GetArrayLength() > 0
            ? services.EnumerateArray().Select(s => s.GetProperty("id").GetInt32()).Min()
            : await CreateServiceAsync(admin);
        var (status, record) = await admin.PostAsync("/api/Patient", new
        {
            firstName = patient.FirstName, lastName = _people.LastName(patient), dateOfBirth = "1985-05-20",
            phone = "+447700900100", email = _people.Email(patient), serviceId,
        });
        Assert.Equal(HttpStatusCode.Created, status);
        _people.AddPatientRecord(patient, record.GetProperty("id").GetInt32());
    }

    [Given("the hospital has not created a patient record for {person}")]
    public async Task NoPatientRecord(Person patient)
    {
        var (status, patients) = await _apis.Of(Person.Administrator).GetAsync("/api/Patient");
        Assert.Equal(HttpStatusCode.OK, status);
        // Positive control (rule 4): every patient of the list has a last name, so the search reads the right field.
        Assert.DoesNotContain(patients.EnumerateArray(), p => p.GetProperty("lastName").GetString()! == _people.LastName(patient));
    }

    // The account carries the patient's email, verified by Keycloak, and only the Patient role, so its first sign-in
    // links it to the record (RISK_REGISTER Q-105, F-01.9). The admin's view and the audit entry show the link came from
    // the sign-in, not from an earlier step.
    [Given("the first sign-in of {person} has connected the account to the patient record")]
    public async Task LinkedAtFirstSignIn(Person patient)
    {
        await _apis.SignInAsync(patient);
        // The web application's first request of the session links the account and answers only after the link is
        // saved; a request sent while it runs is not a new sign-in and answers at once. Wait until the browser's
        // requests have been answered (rule 9).
        await _browser.Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        var admin = _apis.Of(Person.Administrator);
        var user = await UserAsync(admin, patient);
        var (auditStatus, audit) = await admin.GetAsync($"/api/AuditLog?entityType=User&entityId={user.GetProperty("id").GetInt32()}");
        Assert.Equal(HttpStatusCode.OK, auditStatus);
        Assert.Equal(_people.PatientId(patient), user.GetProperty("patientId").GetInt32());
        // One sign-in, one link. The browser's first requests run at the same time: one records the sign-in while another
        // may already link the account, so the order of these entries is not fixed.
        Assert.Equal(FirstSignInWithLink,
            audit.EnumerateArray().Select(entry => entry.GetProperty("action").GetString()).Order(StringComparer.Ordinal));
    }

    // PatientRegistry.feature still names nobody (TEST_STRATEGY §9): Nina Kovac in one step.
    [Given("a new patient's own Keycloak account is linked to their new patient record at its first sign-in")]
    public async Task LinkedPatient()
    {
        var nina = Person.Named("Nina Kovac");
        await _apis.SignInAsync(Person.Administrator);
        await PatientRecordCreated(Person.Administrator, nina);
        await _accounts.CreateAsync(nina);
        await LinkedAtFirstSignIn(nina);
    }

    // ---------- Doctors and nurses ----------

    [Given("{person} has added {person} to the list of doctors, in the {string} department")]
    public async Task DoctorAddedToDepartment(Person administrator, Person doctor, string department) =>
        await AddDoctorAsync(administrator, doctor, await DepartmentIdAsync(administrator, department));

    [Given("{person} has added {person} to the list of doctors, without a department")]
    public Task DoctorAdded(Person administrator, Person doctor) => AddDoctorAsync(administrator, doctor, null);

    private async Task AddDoctorAsync(Person administrator, Person doctor, int? departmentId)
    {
        var (status, entry) = await _apis.Of(administrator).PostAsync("/api/Doctor", new
        {
            firstName = doctor.FirstName, lastName = _people.LastName(doctor), departmentId,
            address = "1 Test Street", birthday = "1980-01-02", serviceIds = Array.Empty<int>(),
            // A manual link needs the account's email on the entry (Q-128, R-131).
            email = _people.Email(doctor), employeeNumber = "E2E-" + Guid.NewGuid().ToString("N")[..8],
        });
        Assert.Equal(HttpStatusCode.Created, status);
        _people.AddDoctorEntry(doctor, entry.GetProperty("id").GetInt32());
    }

    [Given("{person} has connected the account of {person} to the entry in the list of doctors")]
    public async Task DoctorLinked(Person administrator, Person doctor)
    {
        var admin = _apis.Of(administrator);
        var userId = (await UserAsync(admin, doctor)).GetProperty("id").GetInt32();
        var (status, _) = await admin.PutAsync($"/api/User/{userId}/link", new { doctorId = _people.DoctorId(doctor) });
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Given("{person} works in the {string} department")]
    public async Task NurseWorksIn(Person nurse, string department)
    {
        Assert.Equal("Nurse", nurse.Role);
        var (status, nurses) = await _apis.Of(Person.Administrator).GetAsync("/api/Nurse");
        Assert.Equal(HttpStatusCode.OK, status);
        var entry = nurses.EnumerateArray().Single(n =>
            $"{n.GetProperty("firstName").GetString()} {n.GetProperty("lastName").GetString()}" == nurse.Name);
        Assert.Equal(await DepartmentIdAsync(Person.Administrator, department), entry.GetProperty("departmentId").GetInt32());
    }

    // ---------- Helpers ----------

    private async Task<int> DepartmentIdAsync(Person administrator, string name)
    {
        var (status, departments) = await _apis.Of(administrator).GetAsync("/api/Department");
        Assert.Equal(HttpStatusCode.OK, status);
        return departments.EnumerateArray().Single(d => d.GetProperty("name").GetString() == name).GetProperty("id").GetInt32();
    }

    private async Task<JsonElement> UserAsync(HospitalApi admin, Person person)
    {
        var (status, users) = await admin.GetAsync("/api/User");
        Assert.Equal(HttpStatusCode.OK, status);
        return users.EnumerateArray().Single(u => u.GetProperty("userName").GetString() == _accounts.CredentialsFor(person).UserName);
    }

    /// <summary>A service for the patient to be registered to, on a stack that has none yet.</summary>
    private async Task<int> CreateServiceAsync(HospitalApi admin)
    {
        var (status, created) = await admin.PostAsync("/api/Service", new { name = $"E2E service {_people.Code}" });
        Assert.Equal(HttpStatusCode.Created, status);
        return created.GetProperty("id").GetInt32();
    }
}
