using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// A double click on "Create Patient" registers the person once (UI_TEST_DESIGN UI-CON-01; R-049, BUSINESS_FLOWS
/// F-02.8). The administrator's real token prepares and removes the data; the nurse signs in on the real Keycloak page
/// (steps of <see cref="PatientRegistrySteps"/>).
/// </summary>
[Binding]
public sealed class PatientRegistrationSteps : IDisposable
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<(string Method, string Path, int Status)> _patientWrites = new();
    private HospitalApi? _admin;
    private int _serviceId;

    public PatientRegistrationSteps(BrowserSession browser, SignedInUser signedIn)
    {
        _browser = browser;
        _signedIn = signedIn;
    }

    private string ServiceName => $"E2E service {_tag}";
    private string Name => $"E2E Double {_tag}";
    private string Email => $"e2e.double.{_tag}@hospital.test";

    [Given("a service patients can be registered to")]
    public async Task AServiceExists()
    {
        await _signedIn.SignInAsync(Person.Administrator);
        _admin = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        var (status, service) = await _admin.PostAsync("/api/Service", new { name = ServiceName, description = "E2E" });
        Assert.Equal(HttpStatusCode.Created, status);
        _serviceId = service.GetProperty("id").GetInt32();
    }

    [When("they click \"Add a new Patient\" and fill in a name, a date of birth, a phone number, an email address no patient has, typed twice, and that service")]
    public async Task FillNewPatient()
    {
        var page = CataloguePage.Patients(_browser.Page);
        await page.ClickAsync("Add a new Patient");
        await page.Field("First name").FillAsync("E2E");
        await page.Field("Last name").FillAsync(Name);
        await page.Field("Date of birth").FillAsync("1990-06-15");
        await page.Field("Patient phone number").FillAsync("+38761123456");
        await page.Field("Patient email").FillAsync(Email);
        await page.Field("Repeat patient email").FillAsync(Email); // typed twice (R-092, Q-217)
        await page.SelectOneAsync("Select Service", ServiceName); // single choice: no Escape, which would close the drawer
    }

    [When("they double-click \"Create Patient\"")]
    public async Task DoubleClickCreate()
    {
        var page = _browser.Page;
        page.Response += OnResponse;
        await page.GetByRole(AriaRole.Button, new() { Name = "Create Patient", Exact = true }).DblClickAsync();
        await Assertions.Expect(page.GetByText("Patient created")).ToBeVisibleAsync(); // the first save has finished
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle); // a second POST would have been sent and answered (rule 9)
        page.Response -= OnResponse;
    }

    [Then("the browser's network log shows exactly one POST \\/api\\/Patient, answered with 201")]
    public void ExactlyOnePost()
    {
        lock (_patientWrites) Assert.Equal(new[] { ("POST", "/api/Patient", 201) }, _patientWrites.ToArray());
    }

    [Then("GET \\/api\\/Patient with their own token lists exactly one patient with that email address")]
    public async Task ExactlyOnePatientStored()
    {
        using var api = new HospitalApi(await _browser.CaptureAccessTokenAsync());
        var (status, body) = await api.GetTextAsync("/api/Patient");
        Assert.Equal(HttpStatusCode.OK, status);
        using var list = JsonDocument.Parse(body);
        Assert.Single(list.RootElement.EnumerateArray(), p => p.GetProperty("email").GetString() == Email);
    }

    // Records POST and PUT answers for the patient resource; a CORS preflight is OPTIONS and is not a write.
    private void OnResponse(object? sender, IResponse response)
    {
        var path = new Uri(response.Url).AbsolutePath;
        if (response.Request.Method is not ("POST" or "PUT") || !path.StartsWith("/api/Patient", StringComparison.OrdinalIgnoreCase))
            return;
        lock (_patientWrites) _patientWrites.Add((response.Request.Method, path, response.Status));
    }

    [AfterScenario]
    public async Task DeleteCreatedDataAsync()
    {
        if (_admin == null) return;
        // Assertion rule 18 exception: clean-up of synthetic data; an error body fails JsonDocument.Parse below anyway.
        var (_, body) = await _admin.GetTextAsync("/api/Patient");
        using var list = JsonDocument.Parse(body);
        // Every copy, also when the scenario failed with two; the patients before the service, which is in use until then.
        foreach (var id in list.RootElement.EnumerateArray().Where(p => p.GetProperty("email").GetString() == Email)
                     .Select(p => p.GetProperty("id").GetInt32()).ToList())
            // Assertion rule 18 exception: clean-up of synthetic data; a failure here would hide the scenario's result.
            await _admin.DeleteAsync($"/api/Patient/{id}");
        // Assertion rule 18 exception: clean-up; the service is kept (409) while an archived patient still uses it.
        if (_serviceId != 0) await _admin.DeleteAsync($"/api/Service/{_serviceId}");
    }

    public void Dispose() => _admin?.Dispose();
}
