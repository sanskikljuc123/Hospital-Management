using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Microsoft.Playwright;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Edits in the web application compared with what the API stored (R-059, R-060). The browser does the edit; the
/// administrator's real Keycloak token prepares and checks the data.
/// </summary>
[Binding]
public sealed class CatalogueEditingSteps
{
    private readonly BrowserSession _browser;
    private readonly SignedInUser _signedIn;
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly ScenarioCleanUp _cleanUp;
    private readonly CatalogueDataSteps _data;
    private JsonElement _before;
    private int _newDoctorId;

    public CatalogueEditingSteps(BrowserSession browser, SignedInUser signedIn, ScenarioPeople people, ScenarioApis apis,
        ScenarioCleanUp cleanUp, CatalogueDataSteps data)
    {
        _browser = browser;
        _signedIn = signedIn;
        _people = people;
        _apis = apis;
        _cleanUp = cleanUp;
        _data = data;
    }

    private HospitalApi Admin => _apis.Of(Person.Administrator);
    private string Code => _people.Code;
    private string NewValue => $"Changed {Code}";

    // ---------- Changing one field (R-059) ----------

    // Precondition (rule 18): an empty field could not show that the form loses it.
    [Given("^every field of the (doctor|patient|service) that can be filled in has a value$")]
    public async Task EveryFieldFilled(string record)
    {
        _before = await Admin.ReadExistingAsync(_data.PathOf(record));
        // "archivedAt" is the one field nobody fills in: the API sets it when the patient is archived.
        Assert.Empty(_before.EnumerateObject().Where(p => p.Name != "archivedAt" && p.Value.GetRawText() is "null" or "\"\"" or "[]").Select(p => p.Name));
    }

    [When("^the administrator changes the (first name|last name|description) of the (doctor|patient|service) on the (?:Doctors|Patients|Services) page$")]
    public async Task ChangeField(string field, string record)
    {
        await _signedIn.ExpectAsync(Person.Administrator);
        var (page, label, button) = (record, field) switch
        {
            ("doctor", "first name") => (CataloguePage.Doctors(_browser.Page), "Doctor First Name", "Update Doctor"),
            ("patient", "last name") => (CataloguePage.Patients(_browser.Page), "Last name", "Update Patient"),
            ("service", "description") => (CataloguePage.Services(_browser.Page), "Description", "Update Service"),
            _ => throw new ArgumentException($"No form is known for the {field} of the {record}", nameof(field)),
        };
        await page.OpenAsync();
        await page.EditAsync(Code);
        await page.Field(label).FillAsync(NewValue);
        var saved = await page.SubmitAsync(button);
        Assert.Equal(("PUT", (int)HttpStatusCode.OK), (saved.Request.Method, saved.Status));
    }

    [Then("^the list shows the new (?:first name|last name|description) of the (doctor|patient|service)$")]
    public Task ListUpdated(string record) => Assertions.Expect((record switch
    {
        "doctor" => CataloguePage.Doctors(_browser.Page),
        "patient" => CataloguePage.Patients(_browser.Page),
        _ => CataloguePage.Services(_browser.Page),
    }).Row(Code)).ToContainTextAsync(NewValue);

    [Then("^the new (first name|last name|description) of the (doctor|patient|service) is stored$")]
    public async Task NewValueStored(string field, string record) =>
        Assert.Equal(NewValue, (await Admin.ReadExistingAsync(_data.PathOf(record))).GetProperty(JsonName(field)).GetString());

    /// <summary>
    /// R-059 is about the fields the form does not show, so every field is compared, not a chosen few: a field added
    /// to the API later, and cleared by the form, fails here too. Only the changed one may differ.
    /// </summary>
    [Then("^every other field of the (doctor|patient|service) is stored as before$")]
    public async Task OthersUnchanged(string record)
    {
        var after = await Admin.ReadExistingAsync(_data.PathOf(record));
        var names = _before.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(names, after.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        var changed = JsonName(record switch { "doctor" => "first name", "patient" => "last name", _ => "description" });
        Assert.Equal([changed], names.Where(n => _before.GetProperty(n).GetRawText() != after.GetProperty(n).GetRawText()));
    }

    private static string JsonName(string field) => field switch
    {
        "first name" => "firstName",
        "last name" => "lastName",
        _ => field,
    };

    // ---------- Birthdays (R-060) ----------

    // Precondition (rule 18): the @timezone tag set the browser's zone that the step names.
    [Given("the clock of the browser is in the time zone {word}")]
    public async Task TimeZone(string zone) =>
        Assert.Equal(zone, await _browser.Page.EvaluateAsync<string>("Intl.DateTimeFormat().resolvedOptions().timeZone"));

    [When("{person} adds a doctor born on {word} on the Doctors page")]
    public async Task AddDoctor(Person administrator, string birthday)
    {
        await _signedIn.ExpectAsync(administrator);
        var page = CataloguePage.Doctors(_browser.Page);
        await page.OpenAsync();
        await page.ClickAsync("Add a new Doctor");
        await page.Field("Doctor First Name").FillAsync("New");
        await page.Field("Doctor Last Name").FillAsync($"Doctor {Code}");
        await page.Field("Doctor Address").FillAsync("2 Test Street");
        await page.Field("Email").FillAsync($"e2e.doctor.new.{Code}@hospital.test");
        await page.Field("Employee number").FillAsync($"E2E-N{Code}");
        await page.PickDateAsync("Doctor Birthday", birthday);
        var saved = await page.SubmitAsync("Create Doctor");
        Assert.Equal(("POST", (int)HttpStatusCode.Created), (saved.Request.Method, saved.Status));
        _newDoctorId = (await saved.JsonAsync())!.Value.GetProperty("id").GetInt32();
        _cleanUp.Add($"/api/Doctor/{_newDoctorId}");
    }

    [Then("the birthday of the new doctor is stored as {word}")]
    public async Task StoredBirthday(string birthday) =>
        Assert.Equal($"{birthday}T00:00:00Z",
            (await Admin.ReadExistingAsync($"/api/Doctor/{_newDoctorId}")).GetProperty("birthday").GetString());

    [Then("the edit form of the new doctor shows the birthday {word}")]
    public async Task EditShowsBirthday(string birthday)
    {
        var page = CataloguePage.Doctors(_browser.Page);
        await page.OpenAsync();
        await page.EditAsync(Code);
        await Assertions.Expect(page.Field("Doctor Birthday")).ToHaveValueAsync(birthday);
    }
}
