using System.Globalization;
using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Deletes the API refuses, as the administrator sees them on the page (UI_TEST_DESIGN UI-NEG-02, UI-NEG-03; R-019,
/// R-062). The browser is signed in as the administrator by the Background (CatalogueEditingSteps); the token it
/// took from that browser prepares, checks and removes the data.
/// </summary>
[Binding]
public sealed class CatalogueRefusalsSteps
{
    private readonly BrowserSession _browser;
    private readonly CatalogueEditingSteps _background;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> _createdPaths = new();
    private int _serviceId, _patientId, _appointmentId;
    private JsonElement _serviceBefore, _patientBefore;
    private IResponse? _delete;

    public CatalogueRefusalsSteps(BrowserSession browser, CatalogueEditingSteps background)
    {
        _browser = browser;
        _background = background;
    }

    private HospitalApi Admin => _background.Admin;

    private string ServiceName => $"E2E used service {_tag}";
    private string PatientLastName => $"E2E Booked Patient {_tag}";

    // ---------- Arrange ----------

    [Given("a service that a patient is registered to")]
    public async Task ServiceInUse()
    {
        _serviceId = await CreateAsync("/api/Service", new { name = ServiceName, description = "E2E" });
        _patientId = await CreatePatientAsync(_serviceId);
        _serviceBefore = await GetAsync($"/api/Service/{_serviceId}");
        // Precondition (rule 18): the patient is registered to the service, which is why the delete is refused.
        Assert.Equal(_serviceId, (await GetAsync($"/api/Patient/{_patientId}")).GetProperty("serviceId").GetInt32());
    }

    [Given("a patient with a Scheduled appointment a week from now")]
    public async Task PatientWithFutureAppointment()
    {
        // A service already there: a service an archived patient uses cannot be deleted, so a new one would stay on the
        // stack and fill the service pickers of later scenarios. The Background's sample data has services.
        _serviceId = (await GetAsync("/api/Service")).EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).Min();
        _patientId = await CreatePatientAsync(_serviceId);
        var doctorId = await CreateAsync("/api/Doctor", new
        {
            firstName = "E2E", lastName = $"E2E-Booked-{_tag}", serviceIds = Array.Empty<int>(),
            email = $"e2e.booked.doctor.{_tag}@hospital.test", employeeNumber = $"E2E-K{_tag}",
        });
        var scheduledAt = DateTime.UtcNow.Date.AddDays(7).AddHours(9).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var (status, appointment) = await Admin.PostAsync("/api/Appointment",
            new { patientId = _patientId, doctorId, scheduledAt, durationMinutes = 30, reason = "Synthetic check-up" });
        Assert.Equal(HttpStatusCode.Created, status);
        _appointmentId = appointment.GetProperty("id").GetInt32();
        _createdPaths.Insert(0, $"/api/Appointment/{_appointmentId}"); // removed first, so the patient can be archived
        // Precondition (rule 18): the appointment is the future Scheduled one that blocks the archive (Q-094).
        Assert.Equal("Scheduled", appointment.GetProperty("status").GetString());
        _patientBefore = await GetAsync($"/api/Patient/{_patientId}");
    }

    // ---------- Actions in the web application ----------

    [When("the administrator deletes the service on the Services page and confirms {string}")]
    public Task DeleteService(string confirmation) =>
        DeleteOnPageAsync(CataloguePage.Services(_browser.Page), ServiceName, confirmation, $"/api/Service/{_serviceId}");

    [When("the administrator deletes the patient on the Patients page and confirms {string}")]
    public Task DeletePatient(string confirmation) =>
        DeleteOnPageAsync(CataloguePage.Patients(_browser.Page), PatientLastName, confirmation, $"/api/Patient/{_patientId}");

    // ---------- Outcomes ----------

    [Then("the browser's network log shows the delete as a DELETE answered with 409")]
    public void DeleteRefused()
    {
        Assert.NotNull(_delete);
        Assert.Equal("DELETE", _delete!.Request.Method);
        Assert.Equal((int)HttpStatusCode.Conflict, _delete.Status);
    }

    [Then("the page shows the message {string}")]
    public Task PageShowsMessage(string text) =>
        // The whole text of one element, so a shortened or generic message ("Delete failed") fails (rule 3).
        Assertions.Expect(_browser.Page.GetByText(text, new() { Exact = true })).ToBeVisibleAsync();

    [Then("the Services page still lists the service")]
    public Task ServiceRowStays() =>
        Assertions.Expect(CataloguePage.Services(_browser.Page).Row(ServiceName)).ToBeVisibleAsync();

    [Then("the Patients page still lists the patient")]
    public Task PatientRowStays() =>
        Assertions.Expect(CataloguePage.Patients(_browser.Page).Row(PatientLastName)).ToBeVisibleAsync();

    [Then("GET \\/api\\/Service\\/:id shows the service unchanged")]
    public async Task ServiceUnchanged() =>
        Assert.Equal(_serviceBefore.GetRawText(), (await GetAsync($"/api/Service/{_serviceId}")).GetRawText());

    [Then("GET \\/api\\/Patient\\/:id shows the patient active and unchanged, and the appointment still Scheduled")]
    public async Task PatientActive()
    {
        Assert.Equal(_patientBefore.GetRawText(), (await GetAsync($"/api/Patient/{_patientId}")).GetRawText());
        // The active list is the one an archive leaves the patient out of (F-02.12).
        Assert.Contains((await GetAsync("/api/Patient")).EnumerateArray(), p => p.GetProperty("id").GetInt32() == _patientId);
        Assert.Equal("Scheduled", (await GetAsync($"/api/Appointment/{_appointmentId}")).GetProperty("status").GetString());
    }

    // ---------- Helpers ----------

    /// <summary>
    /// Clicks the row's Delete, then OK in the confirmation with <paramref name="confirmation"/>, and keeps the API's
    /// answer to the DELETE that sends.
    /// </summary>
    private async Task DeleteOnPageAsync(CataloguePage page, string rowText, string confirmation, string apiPath)
    {
        await page.OpenAsync();
        await page.Row(rowText).GetByRole(AriaRole.Button, new() { Name = "Delete", Exact = true }).ClickAsync();
        var confirm = _browser.Page.GetByRole(AriaRole.Tooltip).Filter(new() { HasText = confirmation });
        // Precondition (rule 18): the confirmation names what the delete does.
        await Assertions.Expect(confirm.GetByText(confirmation, new() { Exact = true })).ToBeVisibleAsync();
        _delete = await _browser.Page.RunAndWaitForResponseAsync(
            () => confirm.GetByRole(AriaRole.Button, new() { Name = "OK", Exact = true }).ClickAsync(),
            r => string.Equals(new Uri(r.Url).AbsolutePath, apiPath, StringComparison.OrdinalIgnoreCase) && r.Request.Method != "OPTIONS");
    }

    private async Task<int> CreatePatientAsync(int serviceId) =>
        await CreateAsync("/api/Patient", new
        {
            firstName = "E2E", dateOfBirth = "1985-05-20", phone = "+447700900100", lastName = PatientLastName,
            email = $"e2e.booked.{_tag}@hospital.test", serviceId,
        });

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
        if (_createdPaths.Count == 0) return;
        // The appointment first, then doctors and patients, then services: the API refuses (409) to archive a patient
        // with a future appointment and to delete a service still in use.
        var order = new[] { "/api/Appointment/", "/api/Doctor/", "/api/Patient/", "/api/Service/" };
        // Assertion rule 18 exception: clean-up of synthetic data; a service still used by the archived patient is
        // refused (409) and kept on purpose, and a failure here would hide the scenario's own result.
        foreach (var path in _createdPaths.OrderBy(p => Array.FindIndex(order, o => p.StartsWith(o, StringComparison.Ordinal))))
            await Admin.DeleteAsync(path);
    }
}
