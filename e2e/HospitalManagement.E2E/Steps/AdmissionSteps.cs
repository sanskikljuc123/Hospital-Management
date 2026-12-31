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
    private static readonly Regex LocalTime = new(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$");
    private static readonly Regex FromTheStay = new(@"^Stay from \d{4}-\d{2}-\d{2} \d{2}:\d{2}$");
    private static readonly Regex Empty = new("^$");

    private readonly IPage _page;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private Person? _patient, _doctor; // of the stay, set when it is admitted
    private string _receivedRecords = "";

    public AdmissionSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis)
    {
        _page = browser.Page;
        _signedIn = signedIn;
        _people = people;
        _apis = apis;
    }

    // ---------- The Admissions page ----------

    [Given("{person} has admitted {person} to the hospital on the Admissions page with")]
    [When("{person} admits {person} to the hospital on the Admissions page with")]
    public async Task Admit(Person nurse, Person patient, DataTable table)
    {
        var stay = table.Properties("Department", "Responsible doctor", "Type");
        _patient = patient;
        _doctor = Person.Named(stay["Responsible doctor"]);
        await OpenAdmissions(nurse);
        await ButtonAsync("Admit a patient");
        await PickAsync("Patient", PatientOption(patient), search: _people.FullName(patient));
        await PickAsync("Department", Exactly(stay["Department"]));
        await PickAsync("Responsible doctor", Exactly(_people.FullName(_doctor)), search: _people.FullName(_doctor));
        await PickAsync("Type", Exactly(stay["Type"]));
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Admit", Exact = true }).ClickAsync();
        await ShownAsync("Patient admitted.");
    }

    [When("{person} opens the Admissions page")]
    public async Task OpenAdmissions(Person person)
    {
        await _signedIn.ExpectAsync(person);
        await OpenFromMenuAsync("Admissions", "/api/Admission");
    }

    [Then("the Admissions page shows {person} one stay of {person} with")]
    public async Task StayShown(Person reader, Person patient, DataTable table)
    {
        await _signedIn.ExpectAsync(reader);
        var stay = table.Properties("Department", "Responsible doctor", "Type", "Status", "Admitted", "Discharged");
        await Assertions.Expect(StayRow(patient)).ToHaveCountAsync(1);
        var cells = StayRow(patient).GetByRole(AriaRole.Cell);
        await Assertions.Expect(cells.Nth(1)).ToHaveTextAsync(stay["Type"]);
        await Assertions.Expect(cells.Nth(2)).ToHaveTextAsync(stay["Department"]);
        await Assertions.Expect(cells.Nth(3)).ToHaveTextAsync(_people.FullName(Person.Named(stay["Responsible doctor"])));
        await Assertions.Expect(cells.Nth(4)).ToHaveTextAsync(stay["Status"]);
        await Assertions.Expect(cells.Nth(5)).ToHaveTextAsync(TimeCell(stay["Admitted"]));
        await Assertions.Expect(cells.Nth(6)).ToHaveTextAsync(TimeCell(stay["Discharged"]));
    }

    private static Regex TimeCell(string text) => text switch
    {
        "a date and time" => LocalTime,
        "not yet" => Empty,
        _ => throw new ArgumentException($"Write \"a date and time\" or \"not yet\", not \"{text}\"", nameof(text)),
    };

    // The stay is listed (the step before), so its row is there and has no button; the discharge step finds one by the
    // same row as the doctor (positive control, rule 4).
    [Then("the Admissions page offers {person} no button")]
    public async Task NoButton(Person patient)
    {
        await _signedIn.ExpectAsync(patient);
        await Assertions.Expect(StayRow(patient)).ToHaveCountAsync(1);
        await Assertions.Expect(_page.GetByRole(AriaRole.Main).GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
    }

    [Given("{person} has opened the discharge window of {person} on the Admissions page with the Enter key")]
    public async Task OpenDischargeWithTheKeyboard(Person doctor, Person patient)
    {
        await OpenAdmissions(doctor);
        await DischargeButton(patient).FocusAsync();
        await _page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(Dialog).ToContainTextAsync(_people.FullName(patient));
        // The focus moves into the dialog once it has opened; only then does Escape reach it.
        await Assertions.Expect(DischargeButton(patient)).Not.ToBeFocusedAsync();
    }

    [When("{person} closes the discharge window with the Escape key")]
    public async Task CloseWithEscape(Person doctor)
    {
        await _signedIn.ExpectAsync(doctor);
        await _page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Dialog).ToBeHiddenAsync();
    }

    // antd's focus handling runs only with its animations, which the component tests turn off (render.tsx).
    [Then("the keyboard is back on the button that opened the discharge window")]
    public Task FocusIsBack() => Assertions.Expect(DischargeButton(_patient!)).ToBeFocusedAsync();

    [Then("the stay of {person} is still {string} when the page is opened again")]
    public async Task StatusIsStill(Person patient, string status)
    {
        await OpenFromMenuAsync("Admissions", "/api/Admission");
        await Assertions.Expect(StayRow(patient).GetByRole(AriaRole.Cell).Nth(4)).ToHaveTextAsync(status);
    }

    [When("{person} clicks the discharge button of {person} on the Admissions page")]
    public async Task ClickDischarge(Person doctor, Person patient)
    {
        await OpenAdmissions(doctor);
        await DischargeButton(patient).ClickAsync();
        await Assertions.Expect(Dialog).ToContainTextAsync(_people.FullName(patient)); // rule 18: the dialog of this patient
    }

    [When("{person} confirms the discharge")]
    public async Task ConfirmDischarge(Person doctor)
    {
        await _signedIn.ExpectAsync(doctor);
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Discharge", Exact = true }).ClickAsync();
        await ShownAsync("Patient discharged.");
    }

    // ---------- The Medical Records page ----------

    [When("{person} records a pulse of {int} bpm about that stay of {person} on the Medical Records page")]
    public async Task RecordPulse(Person nurse, int pulse, Person patient)
    {
        await OpenRecordsOf(nurse, patient);
        await ButtonAsync("Create a record");
        // The patient has no visit and one stay, so one source is offered.
        await PickAsync("Visit or stay", FromTheStay);
        await _page.GetByLabel("Pulse (bpm)").FillAsync(pulse.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await ButtonAsync("Create");
        await ShownAsync("Medical record created");
    }

    /// <summary>Opens the Medical Records page as staff and chooses the patient, whose records it then loads.</summary>
    [When("{person} opens the medical records of {person} on the Medical Records page")]
    public async Task OpenRecordsOf(Person staff, Person patient)
    {
        await _signedIn.ExpectAsync(staff);
        await _page.GetByRole(AriaRole.Menuitem, new() { Name = "Medical Records", Exact = true }).ClickAsync();
        await ListAfterAsync(
            () => PickAsync("Patient", PatientOption(patient), search: _people.FullName(patient)), "/api/MedicalRecord");
    }

    [When("{person} opens the Medical Records page")]
    public async Task OpenOwnRecords(Person patient)
    {
        await _signedIn.ExpectAsync(patient);
        _receivedRecords = await OpenFromMenuAsync("Medical Records", "/api/MedicalRecord");
    }

    [Then("the Medical Records page shows {person} one medical record of {person} with")]
    public async Task RecordShown(Person reader, Person patient, DataTable table)
    {
        await _signedIn.ExpectAsync(reader);
        Assert.Equal(_patient, patient); // the page lists the records of the patient chosen or signed in
        var record = table.Properties("Written about", "Doctor", "Status", "Diagnosis", "Pulse");
        await Assertions.Expect(RecordRow).ToHaveCountAsync(1);
        var cells = RecordRow.GetByRole(AriaRole.Cell);
        Assert.Equal("the hospital stay", record["Written about"]);
        await Assertions.Expect(cells.Nth(1)).ToHaveTextAsync(FromTheStay);
        await Assertions.Expect(cells.Nth(2)).ToHaveTextAsync(_people.FullName(Person.Named(record["Doctor"])));
        await Assertions.Expect(cells.Nth(3)).ToContainTextAsync(record["Status"].Replace(
            _doctor!.Name, _people.FullName(_doctor), StringComparison.Ordinal)); // "Signed by Ana Babic <code>"
        await Assertions.Expect(cells.Nth(4)).ToHaveTextAsync(record["Diagnosis"] == "none" ? Empty : Exactly(record["Diagnosis"]));
        await Assertions.Expect(cells.Nth(7)).ToHaveTextAsync(record["Pulse"]);
    }

    // The draft exists (the nurse's list showed it), so the empty list means that it is hidden (R-101).
    [Then("the Medical Records page shows {person} no medical record")]
    public async Task NoRecord(Person patient)
    {
        await _signedIn.ExpectAsync(patient);
        Assert.Equal("[]", _receivedRecords);
        await Assertions.Expect(RecordRow).ToHaveCountAsync(0);
    }

    // Who wrote each version, as staff see it: the positive control of NurseNotNamed (rule 4).
    [Then("the history of the medical record tells {person} that {person} wrote in it")]
    public async Task HistoryNames(Person doctor, Person nurse)
    {
        await _signedIn.ExpectAsync(doctor);
        Assert.Contains(_people.FullName(nurse), await ReadHistoryAsync(), StringComparison.Ordinal);
    }

    [When("{person} adds the diagnosis {string} to the medical record")]
    public async Task AddDiagnosis(Person doctor, string diagnosis)
    {
        await _signedIn.ExpectAsync(doctor);
        await RecordRow.GetByRole(AriaRole.Button, new() { Name = "Edit", Exact = true }).ClickAsync();
        await _page.GetByLabel("Diagnosis", new() { Exact = true }).FillAsync(diagnosis);
        await ButtonAsync("Save");
        await ShownAsync("Medical record saved");
        await Assertions.Expect(RecordRow).ToContainTextAsync(diagnosis); // the page signs the revision it shows
    }

    [When("{person} signs the medical record")]
    public async Task Sign(Person doctor)
    {
        await _signedIn.ExpectAsync(doctor);
        await RecordRow.GetByRole(AriaRole.Button, new() { Name = "Sign", Exact = true }).ClickAsync();
        await _page.GetByRole(AriaRole.Tooltip).GetByRole(AriaRole.Button, new() { Name = "Sign", Exact = true }).ClickAsync();
        await ShownAsync("Medical record signed");
    }

    [Then("nothing that {person} received on the Medical Records page names {person}")]
    public async Task NurseNotNamed(Person patient, Person nurse)
    {
        await _signedIn.ExpectAsync(patient);
        Assert.Contains(_people.FullName(_doctor!), _receivedRecords, StringComparison.Ordinal); // rule 18: the record arrived
        Assert.DoesNotContain(_people.FullName(nurse), _receivedRecords, StringComparison.Ordinal);
        await Assertions.Expect(_page.GetByRole(AriaRole.Main)).Not.ToContainTextAsync(_people.FullName(nurse));
    }

    /// <summary>No scenario leaves a patient in the hospital: a stay still open at its end is discharged by its doctor.</summary>
    [AfterScenario]
    public async Task DischargeOpenStayAsync()
    {
        if (_patient == null || _doctor == null) return;
        var doctor = _apis.Of(_doctor);
        // Assertion rule 18 exception: clean-up of synthetic data; a failure here would hide the scenario's own result.
        var (_, stays) = await doctor.GetAsync("/api/Admission");
        if (stays.ValueKind != System.Text.Json.JsonValueKind.Array) return;
        var patientId = _people.PatientId(_patient);
        foreach (var stay in stays.EnumerateArray().Where(s => s.GetProperty("patientId").GetInt32() == patientId
                     && s.GetProperty("status").GetString() == "Open").ToList())
            // Assertion rule 18 exception: clean-up, as above.
            await doctor.PostAsync($"/api/Admission/{stay.GetProperty("id").GetInt32()}/discharge", new { });
    }

    // ---------- Helpers: roles, labels and names only (UI_TEST_DESIGN §8) ----------

    private ILocator Dialog => _page.GetByRole(AriaRole.Dialog);
    private ILocator StayRow(Person patient) => _page.GetByRole(AriaRole.Row).Filter(new() { HasText = _people.FullName(patient) });
    private ILocator DischargeButton(Person patient) =>
        StayRow(patient).GetByRole(AriaRole.Button, new() { Name = $"Discharge: {_people.FullName(patient)} (" });
    /// <summary>The scenario's only record: the row of the doctor who is new in this scenario.</summary>
    private ILocator RecordRow => _page.GetByRole(AriaRole.Row).Filter(new() { HasText = _people.FullName(_doctor!) });

    private static Regex Exactly(string text) => new($"^{Regex.Escape(text)}$");

    /// <summary>The patient in a list to choose from, where the date of birth follows the name.</summary>
    private Regex PatientOption(Person patient) => new($"^{Regex.Escape(_people.FullName(patient))} \\(");

    /// <summary>Opens a page from the menu and returns the body of the list it loaded (rule 9).</summary>
    private async Task<string> OpenFromMenuAsync(string menuItem, string listPath)
    {
        // From another page, so the list is loaded anew even if this page is already open.
        await _page.GetByRole(AriaRole.Menuitem, new() { Name = "Home", Exact = true }).ClickAsync();
        return await ListAfterAsync(
            () => _page.GetByRole(AriaRole.Menuitem, new() { Name = menuItem, Exact = true }).ClickAsync(), listPath);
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
