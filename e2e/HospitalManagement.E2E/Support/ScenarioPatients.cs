namespace HospitalManagement.E2E.Support;

/// <summary>
/// The patients a scenario created and the profile of its doctor, for the step classes that use the pages (UI_TEST_DESIGN UI-SEC-04).
/// Reqnroll gives every step class of a scenario the same instance.
/// </summary>
public sealed class ScenarioPatients
{
    /// <summary>The "first last" name of the profile linked to "the doctor"; not the name of their account.</summary>
    public string DoctorName { get; set; } = "";

    public int PatientId { get; set; }
    public int OtherPatientId { get; set; }

    /// <summary>The linked patient's "first last" name, as the pages show it; the tag in it is unique to the scenario.</summary>
    public string PatientName { get; set; } = "";
}
