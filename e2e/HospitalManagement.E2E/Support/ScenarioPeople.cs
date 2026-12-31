namespace HospitalManagement.E2E.Support;

/// <summary>
/// What the scenario knows about its people: their names on the screen and the ids of the records it created for them.
/// Reqnroll gives every step class of a scenario the same instance.
/// </summary>
public sealed class ScenarioPeople
{
    private readonly Dictionary<Person, int> _patientRecords = new();
    private readonly Dictionary<Person, int> _doctorEntries = new();

    /// <summary>
    /// The random code after the name of everybody and everything the scenario creates. Patients stay in the database
    /// after a run (an archive keeps them, RISK_REGISTER Q-094), so without it the next run would find two of each.
    /// </summary>
    public string Code { get; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Only the last name carries the code, so it alone finds the person's row or a leaked name.</summary>
    public string LastName(Person person) => person.Name.Split(' ')[1] + (person.IsSample ? "" : $" {Code}");
    public string FullName(Person person) => $"{person.FirstName} {LastName(person)}";

    /// <summary>A user name for the account, and with @hospital.test the email address of the account and the records.</summary>
    public string UserName(Person person) => $"e2e.{person.Name.ToLowerInvariant().Replace(' ', '.')}.{Code}";
    public string Email(Person person) => $"{UserName(person)}@hospital.test";

    public void AddPatientRecord(Person person, int id) => _patientRecords.Add(person, id);
    public void AddDoctorEntry(Person person, int id) => _doctorEntries.Add(person, id);

    public int PatientId(Person person) => _patientRecords.TryGetValue(person, out var id)
        ? id : throw new InvalidOperationException($"The scenario does not say that {person} has a patient record");
    public int DoctorId(Person person) => _doctorEntries.TryGetValue(person, out var id)
        ? id : throw new InvalidOperationException($"The scenario does not say that {person} is in the list of doctors");
}
