using System.Net;
using System.Text.Json;
using HospitalManagement.E2E.Support;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// Appointments, medical records and stays through the deployed API. Every token is a real Keycloak token taken from a
/// browser sign-in (A-001), never a test token. Data is synthetic and created for this scenario (BUSINESS_FLOWS §4).
/// </summary>
[Binding]
public sealed class ClinicalJourneySteps
{
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly ScenarioCare _care;

    /// <summary>The last answer, and who asked for it: a step that names somebody else fails.</summary>
    private (Person Person, HttpStatusCode Status, string Body)? _answer;
    private JsonElement[] _list = [];

    public ClinicalJourneySteps(ScenarioPeople people, ScenarioApis apis, ScenarioCare care)
    {
        _people = people;
        _apis = apis;
        _care = care;
    }

    // ---------- Booking (F-03, F-10) ----------

    // Three seconds from now: the API books only future visits (R-018), and a record needs one that has started (R-053,
    // Q-131). WriteRecordAsync waits for the start.
    [Given("{person} has booked an appointment for {person} with {person} that has just started")]
    public Task BookedStartingNow(Person administrator, Person patient, Person doctor) =>
        BookAsync(administrator, patient, doctor, DateTime.UtcNow.AddSeconds(3));

    [Given("{person} has booked an appointment for {person} with {person} in {int} weeks")]
    public Task Booked(Person administrator, Person patient, Person doctor, int weeks) =>
        BookAsync(administrator, patient, doctor, FutureSlot(weeks));

    [When("{person} books an appointment with {person} in {int} weeks \\(POST \\/api\\/Appointment)")]
    public Task BookOwn(Person patient, Person doctor, int weeks) => BookAsync(patient, patient, doctor, FutureSlot(weeks));

    private async Task BookAsync(Person booker, Person patient, Person doctor, DateTime scheduledAt)
    {
        var (status, appointment) = await _apis.Of(booker).PostAsync("/api/Appointment", new
        {
            patientId = _people.PatientId(patient), doctorId = _people.DoctorId(doctor), scheduledAt, durationMinutes = 30,
            reason = "Synthetic check-up",
        });
        Assert.Equal(HttpStatusCode.Created, status);
        _care.AddAppointment(patient, appointment);
    }

    [When("{person} tries to book an appointment for {person} with {person} \\(POST \\/api\\/Appointment)")]
    public async Task BookForOther(Person booker, Person patient, Person doctor)
    {
        var (status, body) = await _apis.Of(booker).PostTextAsync("/api/Appointment", new
        {
            patientId = _people.PatientId(patient), doctorId = _people.DoctorId(doctor), scheduledAt = FutureSlot(2),
            durationMinutes = 30,
        });
        _answer = (booker, status, body);
    }

    [When("{person} asks for the list of appointments \\(GET \\/api\\/Appointment)")]
    public Task ListAppointments(Person person) => ListAsync(person, "/api/Appointment");

    [When("{person} asks for the appointments of {person} \\(GET \\/api\\/Appointment?patientId=)")]
    public Task ListAppointmentsOf(Person person, Person patient) =>
        ListAsync(person, $"/api/Appointment?patientId={_people.PatientId(patient)}");

    [Then("the list has the appointment of {person} with {person}, with the status {string}")]
    public void AppointmentListed(Person patient, Person doctor, string status)
    {
        var appointment = Assert.Single(_list, a => a.GetProperty("id").GetInt32() == Assert.Single(_care.Appointments[patient]));
        Assert.Equal((_people.PatientId(patient), _people.DoctorId(doctor), status),
            (appointment.GetProperty("patientId").GetInt32(), appointment.GetProperty("doctorId").GetInt32(),
                appointment.GetProperty("status").GetString()));
    }

    // The steps around it are its positive controls (rule 4): the list has the patient's own appointment, so the filter
    // was overridden, not obeyed, and the same query as the administrator finds the other patient's two.
    [Then("the list has no appointment of anybody but {person}")]
    [Then("the list has no medical record of anybody but {person}")]
    public void OnlyOwn(Person patient)
    {
        Assert.NotEmpty(_list); // rule 7
        Assert.All(_list, item => Assert.Equal(_people.PatientId(patient), item.GetProperty("patientId").GetInt32()));
    }

    [Then("the list has exactly the two appointments of {person} from the Background")]
    public void ExactlyTheBackgroundAppointments(Person patient)
    {
        Assert.Equal(2, _care.Appointments[patient].Count);
        Assert.Equal(_care.Appointments[patient].Order(), _list.Select(a => a.GetProperty("id").GetInt32()).Order());
    }

    // ---------- Refusals ----------

    // From the ownership or role check, which says nothing (R-017, Q-073): a 403 with a reason, or a 404, comes from
    // another check (assertion rule 21).
    [Then("{person} is refused, without any explanation in the answer \\(403)")]
    public void Refused(Person person)
    {
        var (asked, status, body) = _answer!.Value;
        Assert.Equal(person, asked);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Empty(body);
    }

    // ---------- Medical records (F-08, F-09) ----------

    [Given("{person} has written a medical record about it with the diagnosis {string}")]
    [When("{person} writes a medical record about it with the diagnosis {string} \\(POST \\/api\\/MedicalRecord)")]
    public async Task WriteRecord(Person doctor, string diagnosis)
    {
        var (patient, appointmentId) = _care.LastAppointment!.Value;
        var record = await WriteRecordOnceStartedAsync(_apis.Of(doctor),
            new { patientId = _people.PatientId(patient), appointmentId, diagnosis });
        Assert.Equal("Draft", record.GetProperty("status").GetString());
        _care.Records[patient] = (record.GetProperty("id").GetInt32(), Revision: 1);
        _care.Diagnoses[patient] = diagnosis;
    }

    [When("{person} changes the diagnosis of {person} to {string} \\(PUT \\/api\\/MedicalRecord\\/:id)")]
    public async Task Amend(Person doctor, Person patient, string diagnosis)
    {
        var (id, revision) = _care.Records[patient];
        var (status, _) = await _apis.Of(doctor).PutAsync($"/api/MedicalRecord/{id}", new { revision, diagnosis });
        Assert.Equal(HttpStatusCode.OK, status);
        _care.Records[patient] = (id, revision + 1);
    }

    // A patient sees only signed records (R-101): the doctor of the visit signs the version they wrote (Q-136).
    [Given("{person} has signed the medical record of {person}")]
    [When("{person} signs the medical record of {person} \\(POST \\/api\\/MedicalRecord\\/:id\\/sign)")]
    public async Task Sign(Person doctor, Person patient)
    {
        var (id, revision) = _care.Records[patient];
        var (status, record) = await _apis.Of(doctor).PostAsync($"/api/MedicalRecord/{id}/sign", new { revision });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("Signed", _people.DoctorId(doctor), _people.PatientId(patient)),
            (record.GetProperty("status").GetString(), record.GetProperty("signedByDoctorId").GetInt32(),
                record.GetProperty("patientId").GetInt32()));
    }

    [Then("{person} is the author of the medical record of {person} \\(GET \\/api\\/MedicalRecord\\/:id)")]
    public async Task Author(Person doctor, Person patient)
    {
        var (status, record) = await _apis.Of(doctor).GetAsync($"/api/MedicalRecord/{_care.Records[patient].Id}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(_people.DoctorId(doctor), record.GetProperty("doctorId").GetInt32());
    }

    [When("{person} asks for the list of medical records \\(GET \\/api\\/MedicalRecord)")]
    public Task ListRecords(Person person) => ListAsync(person, "/api/MedicalRecord");

    [Then("the list has the diagnosis {string}")]
    public void DiagnosisListed(string diagnosis) =>
        Assert.Contains(_list, r => r.GetProperty("diagnosis").GetString() == diagnosis);

    [When("{person} opens the medical record of {person} \\(GET \\/api\\/MedicalRecord\\/:id)")]
    [When("{person} tries to open the medical record of {person} \\(GET \\/api\\/MedicalRecord\\/:id)")]
    public Task OpenRecord(Person reader, Person patient) => AskAsync(reader, $"/api/MedicalRecord/{_care.Records[patient].Id}");

    // Before a refusal of the same record it is the precondition (rule 18): a record that does not exist is refused the
    // same way, so without it a wrong id would pass too.
    [Then("{person} receives the medical record of {person} \\(200)")]
    public void RecordReceived(Person reader, Person patient)
    {
        var (asked, status, body) = _answer!.Value;
        Assert.Equal(reader, asked);
        Assert.Equal(HttpStatusCode.OK, status);
        using var record = JsonDocument.Parse(body);
        Assert.Equal((_care.Records[patient].Id, _people.PatientId(patient)),
            (record.RootElement.GetProperty("id").GetInt32(), record.RootElement.GetProperty("patientId").GetInt32()));
    }

    // int.MaxValue: the stack persists between runs, so a guessed id could exist one day; this one never does
    // (TEST_STRATEGY §6, identity integers counted up from 1).
    [When("{person} tries to open a medical record that does not exist \\(GET \\/api\\/MedicalRecord\\/2147483647)")]
    public Task OpenMissingRecord(Person reader) => AskAsync(reader, $"/api/MedicalRecord/{int.MaxValue}");

    [When("{person} asks for the versions of the medical record of {person} \\(GET \\/api\\/MedicalRecord\\/:id\\/history)")]
    public Task AskForVersions(Person reader, Person patient) =>
        AskAsync(reader, $"/api/MedicalRecord/{_care.Records[patient].Id}/history");

    [Then("{person} receives two versions, first {string} and then {string}")]
    public void TwoVersions(Person reader, string first, string second)
    {
        var (asked, status, body) = _answer!.Value;
        Assert.Equal(reader, asked);
        Assert.Equal(HttpStatusCode.OK, status);
        using var history = JsonDocument.Parse(body);
        Assert.Equal(new[] { first, second },
            history.RootElement.EnumerateArray().Select(r => r.GetProperty("diagnosis").GetString()).ToArray());
    }

    // ---------- Stays (F-22) ----------

    /// <summary>A stay that starts now and ends at once, so no scenario leaves a patient in the hospital.</summary>
    [Given("{person} has admitted {person} to the {string} department and discharged {person} at once")]
    public async Task Stayed(Person doctor, Person patient, string department, Person discharged)
    {
        Assert.Equal(patient, discharged);
        var api = _apis.Of(doctor);
        var (departmentsStatus, departments) = await api.GetAsync("/api/Department");
        Assert.Equal(HttpStatusCode.OK, departmentsStatus);
        var departmentId = departments.EnumerateArray().Single(d => d.GetProperty("name").GetString() == department)
            .GetProperty("id").GetInt32();
        var (status, stay) = await api.PostAsync("/api/Admission",
            new { patientId = _people.PatientId(patient), departmentId, responsibleDoctorId = _people.DoctorId(doctor), type = "Planned" });
        Assert.Equal(HttpStatusCode.Created, status);
        var id = stay.GetProperty("id").GetInt32();
        var (dischargeStatus, ended) = await api.PostAsync($"/api/Admission/{id}/discharge", new { });
        Assert.Equal(HttpStatusCode.OK, dischargeStatus);
        Assert.Equal(("Discharged", _people.PatientId(patient)),
            (ended.GetProperty("status").GetString(), ended.GetProperty("patientId").GetInt32()));
        _care.Stays[patient] = id;
    }

    [When("{person} asks for the list of hospital stays \\(GET \\/api\\/Admission)")]
    public Task ListStays(Person person) => ListAsync(person, "/api/Admission");

    // Positive control (rule 4) for the patient's pages, which must not show it.
    [Then("the list has the hospital stay of {person}")]
    public void StayListed(Person patient) =>
        Assert.Equal(_people.PatientId(patient),
            Assert.Single(_list, s => s.GetProperty("id").GetInt32() == _care.Stays[patient]).GetProperty("patientId").GetInt32());

    // ---------- Helpers ----------

    private async Task ListAsync(Person person, string path)
    {
        var (status, list) = await _apis.Of(person).GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, status);
        _list = list.EnumerateArray().ToArray();
    }

    private async Task AskAsync(Person person, string path)
    {
        var (status, body) = await _apis.Of(person).GetTextAsync(path);
        _answer = (person, status, body);
    }

    /// <summary>
    /// Writes the record as soon as its visit has started. Until then the API answers 409 (F-08.4); the step asks again
    /// every half second, for at most 30 seconds (assertion rule 9), and then expects 201.
    /// </summary>
    private static async Task<JsonElement> WriteRecordOnceStartedAsync(HospitalApi doctor, object body)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var (status, record) = await doctor.PostAsync("/api/MedicalRecord", body);
        while (status == HttpStatusCode.Conflict && DateTime.UtcNow < deadline)
        {
            await Task.Delay(500);
            (status, record) = await doctor.PostAsync("/api/MedicalRecord", body);
        }
        Assert.True(status == HttpStatusCode.Created,
            $"the record must be written once its visit has started (within 30 s); the API answered {(int)status}: {record}");
        return record;
    }

    /// <summary>
    /// A free slot: the doctor is new for every scenario, and a scenario books each doctor at most once a week, so any
    /// time on that day works.
    /// </summary>
    private static DateTime FutureSlot(int weeks) =>
        DateTime.UtcNow.Date.AddDays(7.0 * weeks).AddHours(9).AddMinutes(Random.Shared.Next(0, 40) * 15.0);
}
