using System.Text.Json;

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

    /// <summary>The appointment "it" of the next step: the last one booked, with its patient.</summary>
    public (Person Patient, int Id)? LastAppointment { get; private set; }

    public void AddAppointment(Person patient, JsonElement appointment)
    {
        var id = appointment.GetProperty("id").GetInt32();
        if (!Appointments.TryGetValue(patient, out var ids)) Appointments[patient] = ids = [];
        ids.Add(id);
        LastAppointment = (patient, id);
    }
}
