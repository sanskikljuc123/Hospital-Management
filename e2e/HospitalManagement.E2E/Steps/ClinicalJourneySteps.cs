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

    private readonly ScenarioCleanUp _cleanUp;
    private readonly LastAnswer _answer;
    private JsonElement[] _list = [];
    private string[] _versions = [];

    public ClinicalJourneySteps(ScenarioPeople people, ScenarioApis apis, ScenarioCare care, ScenarioCleanUp cleanUp, LastAnswer answer)
    {
        _people = people;
        _apis = apis;
        _care = care;
        _cleanUp = cleanUp;
        _answer = answer;
    }

    private HospitalApi Admin => _apis.Of(Person.Administrator);

    // ---------- Booking (F-03, F-10) ----------

    // "just started" is three seconds from now: the API books only future visits (R-018), and a record needs one that has
    // started (R-053, Q-131). WriteRecordAsync waits for the start.
    [Given("{person} has booked these appointments")]
    public async Task BookedAll(Person administrator, DataTable table)
    {
        foreach (var row in table.Rows)
            await BookAsync(administrator, Person.Named(row["patient"]), Person.Named(row["doctor"]), row["time"] switch
            {
                "just started" => DateTime.UtcNow.AddSeconds(3),
                "in 3 weeks" => FutureSlot(3),
                var other => throw new ArgumentException($"Write \"just started\" or \"in 3 weeks\" under \"time\", not \"{other}\"", nameof(table)),
            });
    }

    [When("{person} books an appointment with {person} in {int} weeks")]
    public Task BookOwn(Person patient, Person doctor, int weeks) => BookAsync(patient, patient, doctor, FutureSlot(weeks));

    private async Task BookAsync(Person booker, Person patient, Person doctor, DateTime scheduledAt)
    {
        var id = await _cleanUp.CreateAsync(_apis.Of(booker), "/api/Appointment", new
        {
            patientId = _people.PatientId(patient), doctorId = _people.DoctorId(doctor), scheduledAt, durationMinutes = 30,
            reason = "Synthetic check-up",
        });
        _care.AddAppointment(patient, doctor, id);
    }

    [When("{person} tries to book an appointment for {person} with {person}")]
    public async Task BookForOther(Person booker, Person patient, Person doctor) =>
        _answer.Set(await _apis.Of(booker).PostTextAsync("/api/Appointment", new
        {
            patientId = _people.PatientId(patient), doctorId = _people.DoctorId(doctor), scheduledAt = FutureSlot(2),
            durationMinutes = 30,
        }), _ => throw new InvalidOperationException("No scenario expects this booking to be accepted"));

    [Then("the appointment of {person} with {person} has the status {string}")]
    public async Task AppointmentStored(Person patient, Person doctor, string status)
    {
        var appointment = await Admin.ReadExistingAsync($"/api/Appointment/{_care.LastAppointment(patient, doctor)}");
        Assert.Equal((_people.PatientId(patient), _people.DoctorId(doctor), status),
            (appointment.GetProperty("patientId").GetInt32(), appointment.GetProperty("doctorId").GetInt32(),
                appointment.GetProperty("status").GetString()));
    }

    [Then("no appointment was added for {person}")]
    public async Task NoAppointmentAdded(Person patient)
    {
        _list = await ListAsync(Person.Administrator, $"/api/Appointment?patientId={_people.PatientId(patient)}");
        AllAndNoOther(patient);
    }

    [When("{person} asks for the appointments of {person}")]
    public async Task ListAppointmentsOf(Person person, Person patient) =>
        _list = await ListAsync(person, $"/api/Appointment?patientId={_people.PatientId(patient)}");

    [Then("the list has all appointments of {person} and no other")]
    public void AllAndNoOther(Person patient)
    {
        Assert.NotEmpty(_care.Appointments[patient]); // rule 7
        Assert.Equal(_care.Appointments[patient].Order(), _list.Select(a => a.GetProperty("id").GetInt32()).Order());
        Assert.Equal([_people.PatientId(patient)], _list.Select(a => a.GetProperty("patientId").GetInt32()).Distinct());
    }

    // ---------- Medical records (F-08, F-09) ----------

    [Given("doctors have written these medical records about them")]
    public async Task Written(DataTable table)
    {
        foreach (var row in table.Rows)
        {
            var (patient, doctor) = (Person.Named(row["patient"]), Person.Named(row["doctor"]));
            await WriteRecordAsync(doctor, patient, _care.LastAppointment(patient, doctor), row["diagnosis"]);
            if (row["signed"] == "yes") await Sign(doctor, patient);
            else if (row["signed"] != "no")
                throw new ArgumentException($"Write \"yes\" or \"no\" under \"signed\", not \"{row["signed"]}\"", nameof(table));
        }
    }

    private async Task WriteRecordAsync(Person doctor, Person patient, int appointmentId, string diagnosis)
    {
        var record = await WriteRecordOnceStartedAsync(_apis.Of(doctor),
            new { patientId = _people.PatientId(patient), appointmentId, diagnosis });
        Assert.Equal("Draft", record.GetProperty("status").GetString());
        _care.Records[patient] = (record.GetProperty("id").GetInt32(), Revision: 1);
        _care.Diagnoses[patient] = diagnosis;
    }

    [Given("{person} has changed the diagnosis of {person} to {string}")]
    public async Task Amend(Person doctor, Person patient, string diagnosis)
    {
        var (id, revision) = _care.Records[patient];
        var (status, _) = await _apis.Of(doctor).PutAsync($"/api/MedicalRecord/{id}", new { revision, diagnosis });
        Assert.Equal(HttpStatusCode.OK, status);
        _care.Records[patient] = (id, revision + 1);
    }

    // A patient sees only signed records (R-101): the doctor of the visit signs the version they wrote (Q-136).
    [Given("{person} has signed the medical record of {person}")]
    public async Task Sign(Person doctor, Person patient)
    {
        var (id, revision) = _care.Records[patient];
        var (status, record) = await _apis.Of(doctor).PostAsync($"/api/MedicalRecord/{id}/sign", new { revision });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("Signed", _people.DoctorId(doctor), _people.PatientId(patient)),
            (record.GetProperty("status").GetString(), record.GetProperty("signedByDoctorId").GetInt32(),
                record.GetProperty("patientId").GetInt32()));
    }

    [When("{person} asks for the list of medical records")]
    public async Task ListRecords(Person person) => _list = await ListAsync(person, "/api/MedicalRecord");

    [Then("the list has only the medical record of {person}")]
    public void OnlyOwnRecord(Person patient)
    {
        var record = Assert.Single(_list);
        Assert.Equal((_care.Records[patient].Id, _people.PatientId(patient)),
            (record.GetProperty("id").GetInt32(), record.GetProperty("patientId").GetInt32()));
    }

    [Then("that medical record has the diagnosis {string} of {person}")]
    public void DiagnosisAndAuthor(string diagnosis, Person doctor)
    {
        var record = Assert.Single(_list);
        Assert.Equal((diagnosis, _people.DoctorId(doctor)),
            (record.GetProperty("diagnosis").GetString(), record.GetProperty("doctorId").GetInt32()));
    }

    // The accepted row is the precondition of the refused one (rule 18): a record that does not exist is refused the same
    // way, so without it a wrong id would pass too.
    [When("{person} opens the medical record of {person}")]
    public async Task OpenRecord(Person reader, Person patient) =>
        _answer.Set(await _apis.Of(reader).GetTextAsync($"/api/MedicalRecord/{_care.Records[patient].Id}"), record =>
            Assert.Equal((_care.Records[patient].Id, _people.PatientId(patient)),
                (record.GetProperty("id").GetInt32(), record.GetProperty("patientId").GetInt32())));

    // int.MaxValue: the stack persists between runs, so a guessed id could exist one day; this one never does
    // (TEST_STRATEGY §6, identity integers counted up from 1).
    [When("{person} opens a medical record that does not exist")]
    public async Task OpenMissingRecord(Person reader) =>
        _answer.Set(await _apis.Of(reader).GetTextAsync($"/api/MedicalRecord/{int.MaxValue}"),
            _ => throw new InvalidOperationException("No scenario expects this medical record to be there"));

    [When("{person} asks for the versions of the medical record of {person}")]
    public async Task AskForVersions(Person reader, Person patient) =>
        _answer.Set(await _apis.Of(reader).GetTextAsync($"/api/MedicalRecord/{_care.Records[patient].Id}/history"), versions =>
        {
            _versions = versions.EnumerateArray().Select(v => v.GetProperty("diagnosis").GetString()!).ToArray();
            Assert.Equal(_care.Records[patient].Revision, _versions.Length);
        });

    [Then("the versions have these diagnoses")]
    public void Versions(DataTable table)
    {
        _answer.Accepted();
        Assert.Equal(table.Rows.Select(r => r[0]).Prepend(table.Header.Single()), _versions);
    }

    // ---------- Stays (F-22) ----------

    /// <summary>Stays that start now and end at once, so no scenario leaves a patient in the hospital.</summary>
    [Given("these patients have been admitted to the hospital and discharged")]
    public async Task Stayed(DataTable table)
    {
        foreach (var row in table.Rows)
            await StayAsync(Person.Named(row["patient"]), Person.Named(row["doctor"]), row["department"]);
    }

    private async Task StayAsync(Person patient, Person doctor, string department)
    {
        var api = _apis.Of(doctor);
        var departmentId = (await api.ReadExistingAsync("/api/Department")).EnumerateArray()
            .Single(d => d.GetProperty("name").GetString() == department).GetProperty("id").GetInt32();
        var id = await api.CreateAsync("/api/Admission",
            new { patientId = _people.PatientId(patient), departmentId, responsibleDoctorId = _people.DoctorId(doctor), type = "Planned" });
        var (status, ended) = await api.PostAsync($"/api/Admission/{id}/discharge", new { });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("Discharged", _people.PatientId(patient)),
            (ended.GetProperty("status").GetString(), ended.GetProperty("patientId").GetInt32()));
        _care.Stays[patient] = id;
    }

    // ---------- Helpers ----------

    private async Task<JsonElement[]> ListAsync(Person person, string path) =>
        (await _apis.Of(person).ReadExistingAsync(path)).EnumerateArray().ToArray();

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
