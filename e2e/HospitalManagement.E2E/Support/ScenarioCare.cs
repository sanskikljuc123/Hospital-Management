namespace HospitalManagement.E2E.Support;

/// <summary>
/// The appointments, medical records and stays the scenario created, by patient. Reqnroll gives every step class of a
/// scenario the same instance.
/// </summary>
public sealed class ScenarioCare
{
    /// <summary>The appointment ids of each patient, in the order they were booked.</summary>
    public Dictionary<Person, List<int>> Appointments { get; } = new();

    /// <summary>The patient's medical record: its id and the number of its newest version, which a save or a signature names (R-056).</summary>
    public Dictionary<Person, (int Id, int Revision)> Records { get; } = new();

    /// <summary>The diagnosis that was written in the patient's medical record.</summary>
    public Dictionary<Person, string> Diagnoses { get; } = new();

    public Dictionary<Person, int> Stays { get; } = new();

    private readonly List<(Person Patient, Person Doctor, int Id)> _booked = new();

    /// <summary>The newest appointment of the patient with the doctor.</summary>
    public int LastAppointment(Person patient, Person doctor) => _booked.Last(a => a.Patient == patient && a.Doctor == doctor).Id;

    public void AddAppointment(Person patient, Person doctor, int id)
    {
        if (!Appointments.TryGetValue(patient, out var ids)) Appointments[patient] = ids = [];
        ids.Add(id);
        _booked.Add((patient, doctor, id));
    }
}
