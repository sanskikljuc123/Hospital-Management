using System.Globalization;
using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Edits in the web application compared with what the API stored (R-059, R-060). The browser does the edit; the
/// administrator's real Keycloak token, taken from that browser, prepares and checks the data. Everything the
/// scenario creates is deleted afterwards.
/// </summary>
[Binding]
public sealed class CatalogueEditingSteps : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly List<string> _createdPaths = new(); // deleted in reverse order after the scenario
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private HospitalApi? _admin;

    private int _departmentId, _serviceId, _doctorId, _patientId;
    private JsonElement _before;
    private string _newValue = "";
    private IResponse? _lastWrite;

    public CatalogueEditingSteps(BrowserSession browser, SignedInUser signedIn)
    {
        _browser = browser;
        _signedIn = signedIn;
    }

    /// <summary>
    /// The token the administrator's browser holds, taken once by the Background. Other step classes of a feature with
    /// this Background use it too: a second capture right after the sign-in can be interrupted by the sign-in's own
    /// redirect.
    /// </summary>
    public HospitalApi Admin => _admin ?? throw new InvalidOperationException("The administrator is not signed in.");
    private string LastName => $"E2E-{_tag}";

    /// <summary>The service of "a service with a department", for the step classes that use it.</summary>
    public string ServiceName => $"E2E service {_tag}";
    public int ServiceId => _serviceId;

    [Given("the administrator has signed in to the web application through the Keycloak login page")]
    public async Task AdministratorSignedIn()
    {
        await _signedIn.SignInAsync(Person.Administrator);
        _admin = new HospitalApi(await _browser.CaptureAccessTokenAsync());
    }

    // ---------- Data prepared through the API ----------

    [Given("a service with a department")]
    public async Task ServiceWithDepartment()
    {
        _departmentId = await CreateAsync("/api/Department", new { name = $"E2E department {_tag}", description = "E2E" });
        _serviceId = await CreateAsync("/api/Service", new { name = ServiceName, description = "E2E", departmentId = _departmentId });
        _before = await GetAsync($"/api/Service/{_serviceId}");
    }

    [Given("a doctor born on {string} with a department and a service")]
    public async Task DoctorWithDepartmentAndService(string birthday)
    {
        await ServiceWithDepartment();
        _doctorId = await CreateAsync("/api/Doctor", new
        {
            firstName = "Before", lastName = LastName, address = "1 Test Street", birthday,
            departmentId = _departmentId, serviceIds = new[] { _serviceId },
            email = $"e2e.doctor.before.{_tag}@hospital.test", employeeNumber = $"E2E-B{_tag}",
        });
        _before = await GetAsync($"/api/Doctor/{_doctorId}");
    }

    [Given("a patient with an email address")]
    public async Task PatientWithEmail()
    {
        await ServiceWithDepartment();
        _patientId = await CreateAsync("/api/Patient", new
        {
            // The whole name in the last name, so the row and the JSON still carry it as one text (R-044, Q-094).
            firstName = "E2E", dateOfBirth = "1985-05-20", phone = "+447700900100", lastName = $"E2E Patient {_tag}", email = $"e2e.{_tag}@hospital.test",
            serviceId = _serviceId,
        });
        _before = await GetAsync($"/api/Patient/{_patientId}");
    }

    // ---------- Actions in the web application ----------

    [When("the administrator changes the doctor's first name on the Doctors page and clicks {string}")]
    public async Task RenameDoctor(string button)
    {
        var page = CataloguePage.Doctors(_browser.Page);
        await page.OpenAsync();
        await page.EditAsync(LastName);
        _newValue = $"After{_tag}";
        await page.Field("Doctor First Name").FillAsync(_newValue);
        _lastWrite = await page.SubmitAsync(button);
    }

    [When("the administrator changes the patient's last name on the Patients page and clicks {string}")]
    public async Task RenamePatient(string button)
    {
        var page = CataloguePage.Patients(_browser.Page);
        await page.OpenAsync();
        await page.EditAsync($"E2E Patient {_tag}");
        _newValue = $"E2E Patient {_tag} renamed";
        await page.Field("Last name").FillAsync(_newValue);
        _lastWrite = await page.SubmitAsync(button);
    }

    [When("the administrator changes the service's description on the Services page and clicks {string}")]
    public async Task ChangeServiceDescription(string button)
    {
        var page = CataloguePage.Services(_browser.Page);
        await page.OpenAsync();
        await page.EditAsync(ServiceName);
        _newValue = $"Changed {_tag}";
        await page.Field("Description").FillAsync(_newValue);
        _lastWrite = await page.SubmitAsync(button);
    }

    [When("the administrator, in the time zone {word}, adds a doctor born on {string} on the Doctors page with that service")]
    public async Task AddDoctor(string zone, string birthday)
    {
        // Precondition (rule 18): the @timezone tag set the browser's zone that the step names.
        Assert.Equal(zone, await _browser.Page.EvaluateAsync<string>("Intl.DateTimeFormat().resolvedOptions().timeZone"));
        var page = CataloguePage.Doctors(_browser.Page);
        await page.OpenAsync();
        await page.ClickAsync("Add a new Doctor");
        await page.Field("Doctor First Name").FillAsync("New");
        await page.Field("Doctor Last Name").FillAsync(LastName);
        await page.Field("Doctor Address").FillAsync("2 Test Street");
        await page.Field("Email").FillAsync($"e2e.doctor.new.{_tag}@hospital.test");
        await page.Field("Employee number").FillAsync($"E2E-N{_tag}");
        await page.PickDateAsync("Doctor Birthday", birthday);
        await page.SelectAsync("Select Service", ServiceName);
        _lastWrite = await page.SubmitAsync("Create Doctor");
        if (_lastWrite.Status == (int)HttpStatusCode.Created)
        {
            _doctorId = (await _lastWrite.JsonAsync())!.Value.GetProperty("id").GetInt32();
            _createdPaths.Add($"/api/Doctor/{_doctorId}");
        }
    }

    // ---------- Outcomes ----------

    [Then("the browser's network log shows the save as a PUT answered with 200")]
    public void SavedWithPut()
    {
        Assert.NotNull(_lastWrite);
        Assert.Equal("PUT", _lastWrite!.Request.Method);
        Assert.Equal((int)HttpStatusCode.OK, _lastWrite.Status);
    }

    [Then("the browser's network log shows the save as a POST answered with 201")]
    public void SavedNewRecord()
    {
        Assert.NotNull(_lastWrite);
        Assert.Equal("POST", _lastWrite!.Request.Method);
        Assert.Equal((int)HttpStatusCode.Created, _lastWrite!.Status);
    }

    [Then("the list shows the doctor's new name")]
    public Task DoctorListUpdated() =>
        Assertions.Expect(CataloguePage.Doctors(_browser.Page).Row(LastName)).ToContainTextAsync(_newValue);

    [Then("the list shows the patient's new name")]
    public Task PatientListUpdated() =>
        Assertions.Expect(CataloguePage.Patients(_browser.Page).Row(_newValue)).ToBeVisibleAsync();

    [Then("GET \\/api\\/Doctor\\/:id shows the new first name and every other field unchanged, including birthday, department and services")]
    public async Task DoctorUnchanged()
    {
        var after = await GetAsync($"/api/Doctor/{_doctorId}");
        Assert.Equal(_newValue, after.GetProperty("firstName").GetString());
        Assert.Equal(_before.GetProperty("birthday").GetString(), after.GetProperty("birthday").GetString());
        Assert.Equal(_departmentId.ToString(CultureInfo.InvariantCulture), after.GetProperty("departmentId").GetRawText());
        Assert.Equal(new[] { _serviceId }, after.GetProperty("serviceIds").EnumerateArray().Select(s => s.GetInt32()));
        Assert.Equal(_before.GetProperty("address").GetString(), after.GetProperty("address").GetString());
        AssertOnlyChanged(_before, after, "firstName");
    }

    [Then("GET \\/api\\/Patient\\/:id shows the new name and every other field unchanged, including email address, phone and service")]
    public async Task PatientUnchanged()
    {
        var after = await GetAsync($"/api/Patient/{_patientId}");
        Assert.Equal(_newValue, after.GetProperty("lastName").GetString());
        Assert.Equal(_before.GetProperty("email").GetString(), after.GetProperty("email").GetString());
        Assert.Equal(_before.GetProperty("phone").GetString(), after.GetProperty("phone").GetString());
        Assert.Equal(_serviceId, after.GetProperty("serviceId").GetInt32());
        AssertOnlyChanged(_before, after, "lastName");
    }

    [Then("GET \\/api\\/Service\\/:id shows the new description and every other field unchanged, including the department")]
    public async Task ServiceUnchanged()
    {
        var after = await GetAsync($"/api/Service/{_serviceId}");
        Assert.Equal(_newValue, after.GetProperty("description").GetString());
        Assert.Equal(_before.GetProperty("name").GetString(), after.GetProperty("name").GetString());
        Assert.Equal(_departmentId.ToString(CultureInfo.InvariantCulture), after.GetProperty("departmentId").GetRawText());
        AssertOnlyChanged(_before, after, "description");
    }

    [Then("GET \\/api\\/Doctor\\/:id for the new doctor returns the birthday {string} at 00:00 UTC")]
    public async Task StoredBirthday(string birthday)
    {
        var doctor = await GetAsync($"/api/Doctor/{_doctorId}");
        Assert.Equal($"{birthday}T00:00:00Z", doctor.GetProperty("birthday").GetString());
    }

    [Then("editing the new doctor shows the birthday {string}")]
    public async Task EditShowsBirthday(string birthday)
    {
        var page = CataloguePage.Doctors(_browser.Page);
        await page.OpenAsync();
        await page.EditAsync(LastName);
        await Assertions.Expect(page.Field("Doctor Birthday")).ToHaveValueAsync(birthday);
    }

    // ---------- Helpers ----------

    /// <summary>
    /// R-059 is about the fields the form does not show, so every field is compared, not a chosen few: a field added
    /// to the API later, and cleared by the form, fails here too. Only <paramref name="changed"/> may differ.
    /// </summary>
    private static void AssertOnlyChanged(JsonElement before, JsonElement after, string changed)
    {
        var names = before.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(names, after.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains(changed, names);
        var cleared = names.Where(n => n != changed)
            .Where(n => before.GetProperty(n).GetRawText() != after.GetProperty(n).GetRawText())
            .Select(n => $"{n}: {before.GetProperty(n).GetRawText()} -> {after.GetProperty(n).GetRawText()}");
        Assert.Empty(cleared);
    }

    private async Task<int> CreateAsync(string path, object body)
    {
        var (status, created) = await Admin.PostAsync(path, body);
        Assert.Equal(HttpStatusCode.Created, status);
        var id = created.GetProperty("id").GetInt32();
        _createdPaths.Add($"{path}/{id}");
        return id;
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        var (status, body) = await Admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    [AfterScenario]
    public async Task DeleteCreatedDataAsync()
    {
        if (_admin == null) return;
        // Doctors and patients first, then services, then departments: the API refuses (409) to delete a
        // service or department that is still used. Deleting a patient archives it (Q-094), so its service stays in use
        // and is kept, and so is that service's department (R-096): the E2E stack is synthetic and starts empty on every run.
        var order = new[] { "/api/Doctor/", "/api/Patient/", "/api/Service/", "/api/Department/" };
        // Assertion rule 18 exception: clean-up of synthetic data; a service or department still in use is refused (409)
        // and kept on purpose, and a failure here would hide the scenario's own result.
        foreach (var path in _createdPaths.OrderBy(p => Array.FindIndex(order, o => p.StartsWith(o, StringComparison.Ordinal))))
            await _admin.DeleteAsync(path);
    }

    public void Dispose() => _admin?.Dispose();
}
