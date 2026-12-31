using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// A double click on "Create Patient" registers the person once (UI_TEST_DESIGN UI-CON-01; R-049, BUSINESS_FLOWS
/// F-02.8).
/// </summary>
[Binding]
public sealed class PatientRegistrationSteps
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly ScenarioCleanUp _cleanUp;
    private readonly CatalogueDataSteps _data;
    private readonly List<(string Method, string Path, int Status)> _patientWrites = new();

    public PatientRegistrationSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis,
        ScenarioCleanUp cleanUp, CatalogueDataSteps data)
    {
        _browser = browser;
        _signedIn = signedIn;
        _people = people;
        _apis = apis;
        _cleanUp = cleanUp;
        _data = data;
    }

    [Given("{person} has filled in the form for the new patient {person} on the Patients page")]
    public async Task FillNewPatient(Person nurse, Person patient)
    {
        await _signedIn.ExpectAsync(nurse);
        var page = CataloguePage.Patients(_browser.Page);
        await page.OpenAsync();
        await page.ClickAsync("Add a new Patient");
        await page.Field("First name").FillAsync(patient.FirstName);
        await page.Field("Last name").FillAsync(_people.LastName(patient));
        await page.Field("Date of birth").FillAsync("1990-06-15");
        await page.Field("Patient phone number").FillAsync("+38761123456");
        await page.Field("Patient email").FillAsync(_people.Email(patient));
        await page.Field("Repeat patient email").FillAsync(_people.Email(patient)); // typed twice (R-092, Q-217)
        await page.SelectOneAsync("Select Service", _data.ServiceName); // single choice: no Escape, which would close the drawer
    }

    [When("{person} double-clicks \"Create Patient\"")]
    public async Task DoubleClickCreate(Person nurse)
    {
        await _signedIn.ExpectAsync(nurse);
        var page = _browser.Page;
        page.Response += OnResponse;
        await page.GetByRole(AriaRole.Button, new() { Name = "Create Patient", Exact = true }).DblClickAsync();
        await Assertions.Expect(page.GetByText("Patient created")).ToBeVisibleAsync(); // the first save has finished
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle); // a second POST would have been sent and answered (rule 9)
        page.Response -= OnResponse;
    }

    [Then("{person} is in the list of patients once")]
    public async Task ExactlyOnePatientStored(Person patient)
    {
        var stored = (await _apis.Of(Person.Administrator).ReadExistingAsync("/api/Patient")).EnumerateArray()
            .Where(p => p.GetProperty("email").GetString() == _people.Email(patient)).ToArray();
        foreach (var copy in stored) _cleanUp.Add($"/api/Patient/{copy.GetProperty("id").GetInt32()}");
        Assert.Single(stored);
    }

    // Apart from the list: the API refuses a second patient with the same email address (Q-053), so a second request would
    // not show there.
    [Then("the browser sent the registration once")]
    public void ExactlyOnePost()
    {
        lock (_patientWrites) Assert.Equal(new[] { ("POST", "/api/Patient", 201) }, _patientWrites.ToArray());
    }

    // Records POST and PUT answers for the patient resource; a CORS preflight is OPTIONS and is not a write.
    private void OnResponse(object? sender, IResponse response)
    {
        var path = new Uri(response.Url).AbsolutePath;
        if (response.Request.Method is not ("POST" or "PUT") || !path.StartsWith("/api/Patient", StringComparison.OrdinalIgnoreCase))
            return;
        lock (_patientWrites) _patientWrites.Add((response.Request.Method, path, response.Status));
    }
}
