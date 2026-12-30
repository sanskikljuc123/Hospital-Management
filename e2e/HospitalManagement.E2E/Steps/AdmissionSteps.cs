using System.Text.RegularExpressions;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// A stay from admission to discharge on the pages of the web application (BUSINESS_FLOWS F-22). The API tests prove
/// each rule for requests they write themselves; this proves that the pages send the right requests for the right
/// patient and stay, with real Keycloak tokens, on the deployed stack.
/// </summary>
[Binding]
public sealed class AdmissionSteps
{
    private const string Nurse = "Emily Carter"; // Accounts.DisplayNames, and her sample nurse profile
    private static readonly Regex LocalTime = new(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$");
    private static readonly Regex FromTheStay = new(@"^Stay from \d{4}-\d{2}-\d{2} \d{2}:\d{2}$");
    private static readonly Regex Empty = new("^$");

    private readonly IPage _page;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPatients _people;
    private string _staffHistory = "", _patientRecords = "";

    public AdmissionSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPatients people)
    {
        _page = browser.Page;
        _signedIn = signedIn;
        _people = people;
    }

    // ---------- The Admissions page ----------

    [When("the nurse admits the patient to Cardiology under the linked doctor on the Admissions page")]
    public async Task Admit()
    {
        await OpenAsync("Admissions", "/api/Admission");
        await ButtonAsync("Admit a patient");
        await PickAsync("Patient", new Regex($"^{Regex.Escape(_people.PatientName)} \\("), search: _people.PatientName);
        await PickAsync("Department", new Regex("^Cardiology$"));
        await PickAsync("Responsible doctor", new Regex($"^{Regex.Escape(_people.DoctorName)}$"), search: _people.DoctorName);
        await PickAsync("Type", new Regex("^Emergency$"));
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Admit", Exact = true }).ClickAsync();
        await ShownAsync("Patient admitted.");
    }

    [Then("the Admissions page lists the patient's stay in Cardiology under that doctor as {string}")]
    public async Task StayListed(string status)
    {
        await OpenAsync("Admissions", "/api/Admission");
        var cells = PatientsRow.GetByRole(AriaRole.Cell);
        await Assertions.Expect(cells.Nth(1)).ToHaveTextAsync("Emergency");
        await Assertions.Expect(cells.Nth(2)).ToHaveTextAsync("Cardiology");
        await Assertions.Expect(cells.Nth(3)).ToHaveTextAsync(_people.DoctorName);
        await Assertions.Expect(cells.Nth(4)).ToHaveTextAsync(status);
        await Assertions.Expect(cells.Nth(5)).ToHaveTextAsync(LocalTime);
        await Assertions.Expect(cells.Nth(6)).ToHaveTextAsync(status == "Discharged" ? LocalTime : Empty);
    }

    // The stay is listed (the step before), so its row is there and has no button; the discharge step finds one by the
    // same row as the doctor (positive control, rule 4).
    [Then("the Admissions page offers the patient no action")]
    public async Task NoAction()
    {
        await Assertions.Expect(PatientsRow).ToHaveCountAsync(1);
        await Assertions.Expect(_page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
    }

    [When("the doctor opens the discharge of the patient with the keyboard on the Admissions page and closes it with Escape")]
    public async Task OpenAndCloseWithTheKeyboard()
    {
        await OpenAsync("Admissions", "/api/Admission");
        await DischargeButton.FocusAsync();
        await _page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(Dialog).ToContainTextAsync(_people.PatientName);
        // The focus moves into the dialog once it has opened; only then does Escape reach it.
        await Assertions.Expect(DischargeButton).Not.ToBeFocusedAsync();
        await _page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Dialog).ToBeHiddenAsync();
    }

    // antd's focus handling runs only with its animations, which the component tests turn off (render.tsx).
    [Then("the focus is back on the button that opened it, and the stay is still {string}")]
    public async Task FocusIsBack(string status)
    {
        await Assertions.Expect(DischargeButton).ToBeFocusedAsync();
        await StayListed(status);
    }

    [When("the doctor discharges the patient on the Admissions page")]
    public async Task Discharge()
    {
        await OpenAsync("Admissions", "/api/Admission");
        await DischargeButton.ClickAsync();
        await Assertions.Expect(Dialog).ToContainTextAsync(_people.PatientName); // rule 18: the dialog of this patient
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Discharge", Exact = true }).ClickAsync();
        await ShownAsync("Patient discharged.");
    }

    // ---------- The Medical Records page ----------

    [When("the nurse records a pulse of {int} bpm on that stay on the Medical Records page")]
    public async Task RecordPulse(int pulse)
    {
        await OpenRecordsAsync();
        await ButtonAsync("Create a record");
        // The patient has no visit and one stay, so one source is offered.
        await PickAsync("Visit or stay", FromTheStay);
        await _page.GetByLabel("Pulse (bpm)").FillAsync(pulse.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await ButtonAsync("Create");
        await ShownAsync("Medical record created");
    }

    [Then("the Medical Records page lists that record with {string}, documented on the stay, as {string}")]
    public async Task RecordListed(string vitals, string status)
    {
        var cells = RecordRow.GetByRole(AriaRole.Cell);
        await Assertions.Expect(cells.Nth(1)).ToHaveTextAsync(FromTheStay);
        await Assertions.Expect(cells.Nth(2)).ToHaveTextAsync(_people.DoctorName);
        await Assertions.Expect(cells.Nth(3)).ToContainTextAsync(status);
        await Assertions.Expect(cells.Nth(4)).ToHaveTextAsync(Empty); // no diagnosis yet
        await Assertions.Expect(cells.Nth(7)).ToHaveTextAsync(vitals);
    }

    // The draft exists (the nurse's list showed it), so the empty list means that it is hidden (R-101).
    [Then("the Medical Records page shows the patient no record")]
    public async Task NoRecord()
    {
        Assert.Equal("[]", await OpenAsync("Medical Records", "/api/MedicalRecord"));
        await Assertions.Expect(RecordRow).ToHaveCountAsync(0);
    }

    [When("the doctor adds the diagnosis {string} to that record and signs it on the Medical Records page")]
    public async Task AddDiagnosisAndSign(string diagnosis)
    {
        await OpenRecordsAsync();
        // Who wrote each version, as staff see it: the positive control of NurseNotNamed (rule 4).
        _staffHistory = await ReadHistoryAsync();
        await RecordRow.GetByRole(AriaRole.Button, new() { Name = "Edit", Exact = true }).ClickAsync();
        await _page.GetByLabel("Diagnosis", new() { Exact = true }).FillAsync(diagnosis);
        await ButtonAsync("Save");
        await ShownAsync("Medical record saved");
        await Assertions.Expect(RecordRow).ToContainTextAsync(diagnosis); // the page signs the revision it shows
        await RecordRow.GetByRole(AriaRole.Button, new() { Name = "Sign", Exact = true }).ClickAsync();
        await _page.GetByRole(AriaRole.Tooltip).GetByRole(AriaRole.Button, new() { Name = "Sign", Exact = true }).ClickAsync();
        await ShownAsync("Medical record signed");
    }

    [Then("the Medical Records page shows the patient {string} and {string}, signed by that doctor and documented on the stay")]
    public async Task PatientReadsTheRecord(string diagnosis, string vitals)
    {
        _patientRecords = await OpenAsync("Medical Records", "/api/MedicalRecord");
        var cells = RecordRow.GetByRole(AriaRole.Cell);
        await Assertions.Expect(cells.Nth(1)).ToHaveTextAsync(FromTheStay);
        await Assertions.Expect(cells.Nth(3)).ToContainTextAsync($"Signed by {_people.DoctorName}");
        await Assertions.Expect(cells.Nth(4)).ToHaveTextAsync(diagnosis);
        await Assertions.Expect(cells.Nth(7)).ToHaveTextAsync(vitals);
    }

    [Then("nothing the Medical Records page received names the nurse who measured")]
    public async Task NurseNotNamed()
    {
        Assert.Contains(Nurse, _staffHistory, StringComparison.Ordinal); // positive control: the doctor's history names her
        Assert.DoesNotContain(Nurse, _patientRecords, StringComparison.Ordinal);
        await Assertions.Expect(_page.GetByRole(AriaRole.Main)).Not.ToContainTextAsync(Nurse);
    }

    // ---------- Helpers: roles, labels and names only (UI_TEST_DESIGN §8) ----------

    private ILocator Dialog => _page.GetByRole(AriaRole.Dialog);
    private ILocator PatientsRow => _page.GetByRole(AriaRole.Row).Filter(new() { HasText = _people.PatientName });
    private ILocator DischargeButton =>
        PatientsRow.GetByRole(AriaRole.Button, new() { Name = $"Discharge: {_people.PatientName} (" });
    /// <summary>The scenario's only record: the row of the doctor who is new in this scenario.</summary>
    private ILocator RecordRow => _page.GetByRole(AriaRole.Row).Filter(new() { HasText = _people.DoctorName });

    /// <summary>Opens a page from the menu and returns the body of the list it loaded (rule 9).</summary>
    private async Task<string> OpenAsync(string menuItem, string listPath)
    {
        await _signedIn.ExpectShownAsync();
        // From another page, so the list is loaded anew even if this page is already open.
        await _page.GetByRole(AriaRole.Menuitem, new() { Name = "Home", Exact = true }).ClickAsync();
        return await ListAfterAsync(
            () => _page.GetByRole(AriaRole.Menuitem, new() { Name = menuItem, Exact = true }).ClickAsync(), listPath);
    }

    /// <summary>Opens the Medical Records page as staff and chooses the patient, whose records it then loads.</summary>
    private async Task<string> OpenRecordsAsync()
    {
        await _signedIn.ExpectShownAsync();
        await _page.GetByRole(AriaRole.Menuitem, new() { Name = "Medical Records", Exact = true }).ClickAsync();
        return await ListAfterAsync(
            () => PickAsync("Patient", new Regex($"^{Regex.Escape(_people.PatientName)} \\("), search: _people.PatientName),
            "/api/MedicalRecord");
    }

    /// <summary>Opens the record's history as staff, returns what the API sent for it, and closes it again.</summary>
    private async Task<string> ReadHistoryAsync()
    {
        var response = await _page.RunAndWaitForResponseAsync(
            () => RecordRow.GetByRole(AriaRole.Button, new() { Name = "History", Exact = true }).ClickAsync(),
            r => r.Request.Method == "GET" && r.Url.EndsWith("/history", StringComparison.Ordinal));
        Assert.Equal(200, response.Status);
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true }).ClickAsync();
        return await response.TextAsync();
    }

    private async Task<string> ListAfterAsync(Func<Task> action, string listPath)
    {
        var response = await _page.RunAndWaitForResponseAsync(action,
            r => r.Request.Method == "GET" && new Uri(r.Url).AbsolutePath == listPath);
        Assert.Equal(200, response.Status);
        return await response.TextAsync();
    }

    private Task ButtonAsync(string name) =>
        _page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();

    /// <summary>Picks the option of an antd select by its title; a long list is first narrowed by typing.</summary>
    private async Task PickAsync(string label, Regex option, string? search = null)
    {
        var field = _page.GetByLabel(label, new() { Exact = true });
        await field.ClickAsync();
        if (search != null) await field.FillAsync(search);
        await _page.GetByTitle(option).Last.ClickAsync();
    }

    private Task ShownAsync(string message) => Assertions.Expect(_page.GetByText(message)).ToBeVisibleAsync();
}
