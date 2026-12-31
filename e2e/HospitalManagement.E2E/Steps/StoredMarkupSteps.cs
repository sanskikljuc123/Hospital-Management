using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Stored HTML and script on the catalogue pages (UI_TEST_DESIGN UI-SEC-01, R-023). The administrator's real token,
/// taken from the browser, creates, checks and removes the data.
/// </summary>
[Binding]
public sealed class StoredMarkupSteps
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioApis _apis;
    private readonly BrowserLog _log;
    private readonly string _tag;
    private readonly List<string> _createdPaths = new();
    private readonly List<string> _shown = new();

    public StoredMarkupSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis, BrowserLog log)
    {
        _browser = browser;
        _signedIn = signedIn;
        _tag = people.Code;
        _apis = apis;
        _log = log;
    }

    private static readonly string[] ControlDialog = { "alert: e2e control" };

    private HospitalApi Admin => _apis.Of(Person.Administrator);

    /// <summary>Every row of the scenario carries it, so a row is found even when its payload rendered as HTML.</summary>
    private string Tag => $"XSS {_tag}";
    /// <summary>A site on no list, which never answers (.invalid is reserved, RFC 2606).</summary>
    private const string ForeignControl = "http://e2e-control.invalid";
    private string ControlImage => $"/e2e-control-{_tag}.png";

    /// <summary>What the text of the scenario says, "service name" → the text to type, with the tag in place of "...".</summary>
    private Dictionary<string, string> _texts = new();
    private readonly List<(string Text, string? Stored)> _stored = new();

    private string ServiceName => _texts["service name"];
    private string ServiceDescription => _texts["service description"];
    private string DoctorFirstName => _texts["doctor first name"];
    private string DoctorLastName => _texts["doctor last name"];
    private string DoctorAddress => _texts["doctor address"];
    private string PatientFirstName => _texts["patient first name"];
    private string PatientLastName => _texts["patient last name"];

    [Given("{person} has created a service, a doctor who offers it and a patient with these texts")]
    public async Task Created(Person administrator, DataTable table)
    {
        Assert.Equal(Person.Administrator, administrator);
        _texts = table.Rows.ToDictionary(r => $"{r["record"]} {r["field"]}", r => r["text"].Replace("...", Tag, StringComparison.Ordinal));
        // The patient's own service, with a plain name: deleting the patient archives it, and a service an archived
        // patient uses is kept on purpose (Q-094), like the one CatalogueEditingSteps leaves.
        var patientServiceId = await CreateAsync("/api/Service", new { name = $"E2E patient service {_tag}", description = "E2E" });
        var serviceId = await CreateAsync("/api/Service", new { name = ServiceName, description = ServiceDescription });
        var doctorId = await CreateAsync("/api/Doctor", new
        {
            firstName = DoctorFirstName, lastName = DoctorLastName, address = DoctorAddress, serviceIds = new[] { serviceId },
            email = $"e2e.xss.doctor.{_tag}@hospital.test", employeeNumber = $"E2E-X{_tag}",
        });
        var patientId = await CreateAsync("/api/Patient", new
        {
            firstName = PatientFirstName, lastName = PatientLastName, dateOfBirth = "1985-05-20", phone = "+447700900100",
            email = $"e2e.xss.patient.{_tag}@hospital.test", serviceId = patientServiceId,
        });
        var service = await GetAsync($"/api/Service/{serviceId}");
        var doctor = await GetAsync($"/api/Doctor/{doctorId}");
        var patient = await GetAsync($"/api/Patient/{patientId}");
        _stored.AddRange([
            (ServiceName, Text(service, "name")), (ServiceDescription, Text(service, "description")),
            (DoctorFirstName, Text(doctor, "firstName")), (DoctorLastName, Text(doctor, "lastName")), (DoctorAddress, Text(doctor, "address")),
            (PatientFirstName, Text(patient, "firstName")), (PatientLastName, Text(patient, "lastName")),
        ]);
    }

    // Precondition (rule 18): the API stored each value as typed, so what the page shows is the page's doing.
    [Given("the server has stored each text exactly as typed")]
    public void StoredAsTyped()
    {
        Assert.Equal(_texts.Count, _stored.Count); // every text of the table was sent and read back
        Assert.Equal(_stored.Select(s => s.Text), _stored.Select(s => s.Stored));
    }

    [When("{person} opens the Services, Doctors and Patients pages and clicks \"View\" next to each record")]
    public async Task ViewAll(Person administrator)
    {
        await _signedIn.ExpectAsync(administrator);
        await ViewAsync("Services", CataloguePage.Services(_browser.Page));
        await ViewAsync("Doctors", CataloguePage.Doctors(_browser.Page));
        await ViewAsync("Patients", CataloguePage.Patients(_browser.Page));
    }

    [Then("the font of the page's text loads")]
    public async Task FontLoads()
    {
        // Before the check of the sites contacted, so the font's own request is among them: a font that loads from nowhere
        // would contact no other site either (Q-200).
        var loaded = await _browser.Page.EvaluateAsync<string[]>(
            "async () => (await document.fonts.load('16px ' + getComputedStyle(document.body).fontFamily)).map(f => f.family + ' ' + f.status)");
        var font = Assert.Single(loaded);
        Assert.Equal("Inter Variable loaded", font.Replace("\"", "", StringComparison.Ordinal));
    }

    // The positive control of the three steps below (rule 4): the log does see images, sites and message boxes. The image
    // is answered like the payloads' "x" (the frontend serves both) and awaited, so every payload image of the last View
    // has been answered too.
    [When("the test itself loads an image, contacts an unknown site and opens a message box, to show that they are recorded")]
    public async Task OwnImageSiteAndMessageBox()
    {
        await _browser.Page.EvaluateAsync(
            "src => new Promise(done => { const i = new Image(); i.onload = i.onerror = done; i.src = src; })", ControlImage);
        await _browser.Page.EvaluateAsync($"() => fetch('{ForeignControl}/e2e').catch(() => null)");
        await _browser.Page.EvaluateAsync("() => alert('e2e control')");
    }

    private IRequest[] Requests => _log.Requests.Where(r => r.Url.StartsWith("http", StringComparison.Ordinal)).ToArray();

    [Then("the only image that was loaded is the one of the test")]
    public void OnlyOwnImage() =>
        Assert.Equal(new[] { ControlImage }, Requests.Where(r => r.ResourceType == "image").Select(r => new Uri(r.Url).AbsolutePath));

    [Then("the only unknown site that was contacted is the one of the test")]
    public void OnlyOwnSite()
    {
        var known = new[] { E2EConfig.FrontendUrl, E2EConfig.ApiUrl, E2EConfig.KeycloakUrl }.Select(Origin).ToHashSet();
        Assert.Equal(new[] { ForeignControl }, Requests.Select(r => Origin(r.Url)).Where(o => !known.Contains(o)).Distinct());
    }

    [Then("the only message box that opened is the one of the test")]
    public void OnlyOwnMessageBox() => Assert.Equal(ControlDialog, _log.Dialogs);

    [Then("each list and each \"View\" shows each text exactly as typed")]
    public void ShownAsTyped()
    {
        var expected = new[]
        {
            $"Services table: {ServiceName}", $"Services table: {ServiceDescription}",
            $"Services View: Name: {ServiceName}", $"Services View: Description: {ServiceDescription}",
            $"Doctors table: {DoctorFirstName}", $"Doctors table: {DoctorLastName}", $"Doctors table: {DoctorAddress}",
            $"Doctors table: {ServiceName}",
            $"Doctors View: Doctor First Name: {DoctorFirstName}", $"Doctors View: Doctor Last Name: {DoctorLastName}",
            $"Doctors View: Address: {DoctorAddress}", $"Doctors View: Services: {ServiceName}",
            $"Patients table: {PatientFirstName}", $"Patients table: {PatientLastName}",
            $"Patients View: Patient Name: {PatientFirstName} {PatientLastName}",
        };
        var missing = expected.Except(_shown).Select(e =>
            $"{e}\n  shown: {string.Join(" | ", _shown.Where(s => s.StartsWith(e[..e.IndexOf(':')], StringComparison.Ordinal)))}").ToArray();
        // One message with each value not shown as typed and what its page did show, whole, not cut (rule 19).
        Assert.True(missing.Length == 0, $"Not shown as typed:\n{string.Join("\n", missing)}");
    }

    /// <summary>
    /// Opens the page, keeps the text of each cell of the scenario's row, clicks its View and keeps each line of the
    /// drawer. The next page is opened by its address, which closes the drawer.
    /// </summary>
    private async Task ViewAsync(string name, CataloguePage page)
    {
        await page.OpenAsync();
        var row = page.Row(Tag);
        // Precondition (rule 18): the scenario's own record, found by the tag alone.
        await Assertions.Expect(row).ToHaveCountAsync(1);
        _shown.AddRange((await row.GetByRole(AriaRole.Cell).AllInnerTextsAsync()).Select(t => $"{name} table: {t.Trim()}"));
        await row.GetByRole(AriaRole.Button, new() { Name = "View", Exact = true }).ClickAsync();
        var lines = _browser.Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Paragraph);
        await Assertions.Expect(lines.First).ToBeVisibleAsync();
        _shown.AddRange((await lines.AllInnerTextsAsync()).Select(t => $"{name} View: {t.Trim()}"));
    }

    private static string Origin(string url) => new Uri(url).GetLeftPart(UriPartial.Authority);

    private static string? Text(JsonElement element, string property) => element.GetProperty(property).GetString();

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
        // Doctors and patients first, then the service the doctor used.
        var order = new[] { "/api/Doctor/", "/api/Patient/", "/api/Service/" };
        // Assertion rule 18 exception: clean-up of synthetic data; a failure here would hide the scenario's own result.
        foreach (var path in _createdPaths.OrderBy(p => Array.FindIndex(order, o => p.StartsWith(o, StringComparison.Ordinal))))
            await Admin.DeleteAsync(path);
    }
}
