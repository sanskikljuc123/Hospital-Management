using System.Net;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Deletes the API refuses, as the administrator sees them on the page (UI_TEST_DESIGN UI-NEG-02, UI-NEG-03; R-019,
/// R-062).
/// </summary>
[Binding]
public sealed class CatalogueRefusalsSteps
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly CatalogueDataSteps _data;
    private string _apiPath = "", _before = "";

    public CatalogueRefusalsSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis,
        CatalogueDataSteps data)
    {
        _browser = browser;
        _signedIn = signedIn;
        _people = people;
        _apis = apis;
        _data = data;
    }

    private HospitalApi Admin => _apis.Of(Person.Administrator);

    [When("{person} clicks \"Delete\" next to the service on the Services page")]
    public Task DeleteService(Person administrator) =>
        ClickDeleteAsync(administrator, CataloguePage.Services(_browser.Page), _data.ServiceName, _data.PathOf("service"));

    [When("{person} clicks \"Delete\" next to {person} on the Patients page")]
    public Task DeletePatient(Person administrator, Person patient) =>
        ClickDeleteAsync(administrator, CataloguePage.Patients(_browser.Page), _people.LastName(patient), PathOf(patient));

    private async Task ClickDeleteAsync(Person administrator, CataloguePage page, string rowText, string apiPath)
    {
        await _signedIn.ExpectAsync(administrator);
        _apiPath = apiPath;
        _before = (await Admin.ReadExistingAsync(apiPath)).GetRawText();
        await page.OpenAsync();
        await page.Row(rowText).GetByRole(AriaRole.Button, new() { Name = "Delete", Exact = true }).ClickAsync();
    }

    [When("{person} confirms the question {string}")]
    public async Task Confirm(Person administrator, string question)
    {
        await _signedIn.ExpectAsync(administrator);
        var confirm = _browser.Page.GetByRole(AriaRole.Tooltip).Filter(new() { HasText = question });
        // Precondition (rule 18): the confirmation names what the delete does.
        await Assertions.Expect(confirm.GetByText(question, new() { Exact = true })).ToBeVisibleAsync();
        var delete = await _browser.Page.RunAndWaitForResponseAsync(
            () => confirm.GetByRole(AriaRole.Button, new() { Name = "OK", Exact = true }).ClickAsync(),
            r => string.Equals(new Uri(r.Url).AbsolutePath, _apiPath, StringComparison.OrdinalIgnoreCase) && r.Request.Method != "OPTIONS");
        Assert.Equal(("DELETE", (int)HttpStatusCode.Conflict), (delete.Request.Method, delete.Status));
    }

    // The whole text of one element, so a shortened or generic message ("Delete failed") fails (rule 3).
    [Then("the page shows the message {string}")]
    public Task PageShowsMessage(string text) =>
        Assertions.Expect(_browser.Page.GetByText(text, new() { Exact = true })).ToBeVisibleAsync();

    [Then("the service is still in the list on the page")]
    public Task ServiceRowStays() =>
        Assertions.Expect(CataloguePage.Services(_browser.Page).Row(_data.ServiceName)).ToBeVisibleAsync();

    [Then("{person} is still in the list on the page")]
    public Task PatientRowStays(Person patient) =>
        Assertions.Expect(CataloguePage.Patients(_browser.Page).Row(_people.LastName(patient))).ToBeVisibleAsync();

    [Then("the service is stored as before")]
    public async Task ServiceUnchanged() =>
        Assert.Equal(_before, (await Admin.ReadExistingAsync(_data.PathOf("service"))).GetRawText());

    [Then("the patient {person} is stored as before")]
    public async Task PatientUnchanged(Person patient)
    {
        Assert.Equal(_before, (await Admin.ReadExistingAsync(PathOf(patient))).GetRawText());
        // The active list is the one an archive leaves the patient out of (F-02.12).
        Assert.Contains((await Admin.ReadExistingAsync("/api/Patient")).EnumerateArray(),
            p => p.GetProperty("id").GetInt32() == _people.PatientId(patient));
    }

    private string PathOf(Person patient) => $"/api/Patient/{_people.PatientId(patient)}";
}
