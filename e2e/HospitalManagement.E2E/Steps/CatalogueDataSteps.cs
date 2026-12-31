using HospitalManagement.E2E.Support;
using Reqnroll;

namespace HospitalManagement.E2E.Steps;

/// <summary>
/// One doctor, one service and one patient without a name in the text, for the features about the three lists. Every name
/// ends with the scenario's code, which finds its row. ScenarioCleanUp removes them.
/// </summary>
[Binding]
public sealed class CatalogueDataSteps
{
    private readonly ScenarioPeople _people;
    private readonly ScenarioApis _apis;
    private readonly ScenarioCleanUp _cleanUp;

    public CatalogueDataSteps(ScenarioPeople people, ScenarioApis apis, ScenarioCleanUp cleanUp)
    {
        _people = people;
        _apis = apis;
        _cleanUp = cleanUp;
    }

    public int DoctorId { get; private set; }
    public int ServiceId { get; private set; }
    public int PatientId { get; private set; }
    public string ServiceName => $"E2E Service {_people.Code}";
    public const string ServiceDescription = "E2E";

    /// <summary>The API path of "doctor", "service" or "patient".</summary>
    public string PathOf(string record) => record switch
    {
        "doctor" => $"/api/Doctor/{DoctorId}",
        "service" => $"/api/Service/{ServiceId}",
        "patient" => $"/api/Patient/{PatientId}",
        _ => throw new ArgumentException($"There is no {record}", nameof(record)),
    };

    [Given("{person} has added a service")]
    public async Task ServiceAdded(Person administrator) =>
        ServiceId = await _cleanUp.CreateAsync(_apis.Of(administrator), "/api/Service", new
        {
            name = ServiceName, description = ServiceDescription, departmentId = await CardiologyAsync(administrator),
        });

    [Given("{person} has added a doctor")]
    public Task DoctorAdded(Person administrator) => AddDoctorAsync(administrator, []);

    [Given("{person} has added a doctor who offers that service")]
    public Task DoctorOfThatServiceAdded(Person administrator) => AddDoctorAsync(administrator, [ServiceId]);

    [Given("{person} has registered a patient for that service")]
    public Task PatientOfThatServiceRegistered(Person administrator) => RegisterPatientAsync(administrator, ServiceId);

    // A sample service: one in use cannot be deleted (409), so the scenario's own stays free to delete.
    [Given("{person} has registered a patient for another service")]
    public async Task PatientOfAnotherServiceRegistered(Person administrator) =>
        await RegisterPatientAsync(administrator, (await _apis.Of(administrator).ReadExistingAsync("/api/Service")).EnumerateArray()
            .Select(s => s.GetProperty("id").GetInt32()).First(id => id != ServiceId));

    private async Task AddDoctorAsync(Person administrator, int[] serviceIds) =>
        DoctorId = await _cleanUp.CreateAsync(_apis.Of(administrator), "/api/Doctor", new
        {
            firstName = "E2E", lastName = $"Doctor {_people.Code}", address = "1 Test Street", birthday = "1980-01-02",
            departmentId = await CardiologyAsync(administrator), serviceIds,
            email = $"e2e.doctor.{_people.Code}@hospital.test", employeeNumber = $"E2E-D{_people.Code}",
        });

    private async Task RegisterPatientAsync(Person administrator, int serviceId) =>
        PatientId = await _cleanUp.CreateAsync(_apis.Of(administrator), "/api/Patient", new
        {
            firstName = "E2E", lastName = $"Patient {_people.Code}", dateOfBirth = "1985-05-20", phone = "+447700900100",
            email = $"e2e.patient.{_people.Code}@hospital.test", serviceId,
        });

    private async Task<int> CardiologyAsync(Person administrator) =>
        (await _apis.Of(administrator).ReadExistingAsync("/api/Department")).EnumerateArray()
            .Single(d => d.GetProperty("name").GetString() == "Cardiology").GetProperty("id").GetInt32();
}
