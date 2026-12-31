using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// Removes what the administrator created for the scenario, after it. Reqnroll gives every step class of a scenario the
/// same instance.
/// </summary>
[Binding]
public sealed class ScenarioCleanUp
{
    /// <summary>
    /// Appointments first, then doctors and patients, then services: the API refuses (409) to archive a patient with a
    /// future appointment and to delete a service still in use.
    /// </summary>
    private static readonly string[] Order = ["/api/Appointment/", "/api/Doctor/", "/api/Patient/", "/api/Service/"];

    private readonly ScenarioApis _apis;
    private readonly List<string> _paths = new();

    public ScenarioCleanUp(ScenarioApis apis) => _apis = apis;

    public async Task<int> CreateAsync(HospitalApi api, string path, object body)
    {
        var id = await api.CreateAsync(path, body);
        Add($"{path}/{id}");
        return id;
    }

    public void Add(string path) => _paths.Add(path);

    [AfterScenario]
    public async Task DeleteCreatedDataAsync()
    {
        // Assertion rule 18 exception: clean-up of synthetic data. A record the scenario already deleted answers 404; an
        // appointment with a medical record, a doctor or patient who has one, and a service an archived patient uses, are kept on purpose (409, Q-094).
        // A failure here would hide the scenario's own result.
        foreach (var path in _paths.OrderBy(p => Array.FindIndex(Order, o => p.StartsWith(o, StringComparison.Ordinal))))
            await _apis.Of(Person.Administrator).DeleteAsync(path);
    }
}
