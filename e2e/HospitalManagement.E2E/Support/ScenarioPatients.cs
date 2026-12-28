namespace HospitalManagement.E2E.Support;

/// <summary>
/// The patients a scenario created, for step classes that check what reached a browser (UI_TEST_DESIGN UI-SEC-04).
/// Reqnroll gives every step class of a scenario the same instance.
/// </summary>
public sealed class ScenarioPatients
{
    public int PatientId { get; set; }
    public int OtherPatientId { get; set; }
}
