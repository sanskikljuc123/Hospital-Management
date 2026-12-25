using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Stored HTML and script on the catalogue pages (UI_TEST_DESIGN UI-SEC-01, R-023). The administrator's real token,
/// taken from the browser by the Background (CatalogueEditingSteps), creates, checks and removes the data.
/// </summary>
[Binding]
public sealed class StoredMarkupSteps
{
    private readonly BrowserSession _browser;
    private readonly CatalogueEditingSteps _background;
    private readonly BrowserLog _log;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> _createdPaths = new();
    private readonly List<string> _shown = new();

    public StoredMarkupSteps(BrowserSession browser, CatalogueEditingSteps background, BrowserLog log)
    {
        _browser = browser;
        _background = background;
        _log = log;
    }

    private static readonly string[] AppFontOrigins = { "https://fonts.googleapis.com", "https://fonts.gstatic.com" };
    private static readonly string[] ControlDialog = { "alert: e2e control" };

    private HospitalApi Admin => _background.Admin;

    /// <summary>Every row of the scenario carries it, so a row is found even when its payload rendered as HTML.</summary>
    private string Tag => $"XSS {_tag}";
    /// <summary>A site on no list, which never answers (.invalid is reserved, RFC 2606).</summary>
    private const string ForeignControl = "http://e2e-control.invalid";
    private string ControlImage => $"/e2e-control-{_tag}.png";

    private string ServiceName => $"{Tag} <img src=x onerror=alert(1)>";
    private string ServiceDescription => $"{Tag} <script>alert(2)</script>";
    private const string DoctorFirstName = "<img src=x onerror=alert(3)>";
    private string DoctorLastName => $"{Tag} <script>alert(4)</script>";
    private const string DoctorAddress = "<img src=x onerror=alert(5)> 1 Test Street";
    private const string PatientFirstName = "<img src=x onerror=alert(6)>";
    private string PatientLastName => $"{Tag} <script>alert(7)</script>";

    [Given("a service, a doctor with that service and a patient whose text fields hold HTML and script, stored by the API as typed")]
    public async Task Created()
    {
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
        // Precondition (rule 18): the API stored each value as typed, so what the page shows is the page's doing.
        Assert.Equal(
            new[] { ServiceName, ServiceDescription, DoctorFirstName, DoctorLastName, DoctorAddress, PatientFirstName, PatientLastName },
            new[]
            {
                Text(service, "name"), Text(service, "description"), Text(doctor, "firstName"), Text(doctor, "lastName"),
                Text(doctor, "address"), Text(patient, "firstName"), Text(patient, "lastName"),
            });
    }

    [When("the administrator opens the Services, Doctors and Patients pages by typing their addresses and clicks View on each record")]
    public async Task ViewAll()
    {
        await ViewAsync("Services", CataloguePage.Services(_browser.Page));
        await ViewAsync("Doctors", CataloguePage.Doctors(_browser.Page));
        await ViewAsync("Patients", CataloguePage.Patients(_browser.Page));
    }

    [Then("the browser loaded no image and called no site but the web application, the API, Keycloak and the app's font stylesheet")]
    public async Task NoImageNoOtherSite()
    {
        // The test's own image, answered like the payloads' "x" (the frontend serves both), and a call to a site on no
        // list. Awaited, so every payload image of the last View has been answered too before the message box step.
        await _browser.Page.EvaluateAsync(
            "src => new Promise(done => { const i = new Image(); i.onload = i.onerror = done; i.src = src; })", ControlImage);
        await _browser.Page.EvaluateAsync($"() => fetch('{ForeignControl}/e2e').catch(() => null)");
        var requests = _log.Requests.Where(r => r.Url.StartsWith("http", StringComparison.Ordinal)).ToArray();
        // Positive control (rule 4): the test's own image is the only one, so the log does see images.
        Assert.Equal(new[] { ControlImage }, requests.Where(r => r.ResourceType == "image").Select(r => new Uri(r.Url).AbsolutePath));
        // The app's own font stylesheet is the one other site (styles/typography/headings.css imports Google Fonts,
        // UI_TEST_DESIGN UI-SEC-06); it is listed by name, so any other site still fails.
        var known = new[] { E2EConfig.FrontendUrl, E2EConfig.ApiUrl, E2EConfig.KeycloakUrl }.Select(Origin)
            .Concat(AppFontOrigins).ToHashSet();
        // Positive control (rule 4): the test's own call to an unknown site is the only one off the list.
        Assert.Equal(new[] { ForeignControl }, requests.Select(r => Origin(r.Url)).Where(o => !known.Contains(o)).Distinct());
    }

    [Then("no message box opened")]
    public async Task NoMessageBox()
    {
        await _browser.Page.EvaluateAsync("() => alert('e2e control')");
        // Positive control (rule 4): the log records a message box the test itself opens after the views, so an
        // empty log is not a blind one.
        Assert.Equal(ControlDialog, _log.Dialogs);
    }

    [Then("each list and each View shows every one of these values exactly as typed")]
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
