using HospitalManagement.ApiTests.Infrastructure;

namespace HospitalManagement.ApiTests.Security;

/// <summary>
/// The role-by-endpoint matrix of docs/testing/SECURITY_TESTING.md §2, in code. One row per endpoint.
/// "Own" (a patient may reach only their own record) is not a role decision; it is tested by the BOLA
/// tests, so the patient column of those rows is checked there and not here. "Team" (a doctor or nurse may reach a
/// record only in their care team, Q-139/Q-140) is not a role decision either: with a missing id an outsider and an
/// unknown record get the same empty 403 (R-108), so the doctor and nurse columns of those rows are checked by
/// CareTeamAccessTests, RecordSigningTests and RecordAuthorTests with team members, and not here. "Holder" (only the
/// holder of an emergency access or an administrator ends it, Q-173) is not a role decision either: a non-holder and an
/// unknown id get the same empty 403 (R-156), so the allowed cells of those rows are checked by EmergencyAccessTests.
/// </summary>
public static class AuthorizationMatrix
{
    public sealed record Row(string Method, string Template, string AllowedRoles, bool PatientOwnOnly = false, bool TeamOnly = false,
        bool HolderOnly = false);

    // A = Admin, D = Doctor, N = Nurse, P = Patient
    public static readonly Row[] Rows =
    {
        new("GET", "/api/Appointment", "ADN", PatientOwnOnly: true),
        new("GET", "/api/Appointment/{id}", "ADN", PatientOwnOnly: true),
        new("POST", "/api/Appointment", "ADN", PatientOwnOnly: true),
        new("PUT", "/api/Appointment/{id}", "ADN"),
        new("POST", "/api/Appointment/{id}/cancel", "ADN", PatientOwnOnly: true),
        new("POST", "/api/Appointment/{id}/correct-status", "A"),
        new("DELETE", "/api/Appointment/{id}", "A"),

        // F-22, Q-177 … Q-181: all staff read every stay; clinical staff admit and cancel in their own department, a doctor of
        // it discharges, an administrator only reopens a mistaken discharge.
        new("GET", "/api/Admission", "ADN", PatientOwnOnly: true),
        new("GET", "/api/Admission/{id}", "ADN", PatientOwnOnly: true),
        new("POST", "/api/Admission", "DN"),
        new("POST", "/api/Admission/{id}/transfer", "D"),
        new("POST", "/api/Admission/{id}/correct-transfer", "A"),
        new("POST", "/api/Admission/{id}/responsible-doctor", "D"),
        new("POST", "/api/Admission/{id}/discharge", "D"),
        new("POST", "/api/Admission/{id}/cancel", "DN"),
        new("POST", "/api/Admission/{id}/correct-discharge", "A"),

        new("GET", "/api/AuditLog", "A"),

        // Q-170 … Q-173: a linked doctor or nurse outside the care team opens emergency access (read only, 24 hours); the
        // holder or an administrator ends it.
        new("POST", "/api/EmergencyAccess", "DN"),
        new("GET", "/api/EmergencyAccess/patient/{id}", "DN"),
        new("POST", "/api/EmergencyAccess/{id}/end", "ADN", HolderOnly: true),

        new("GET", "/api/Department", "ADNP"),
        new("GET", "/api/Department/{id}", "ADNP"),
        new("POST", "/api/Department", "A"),
        new("PUT", "/api/Department/{id}", "A"),
        new("DELETE", "/api/Department/{id}", "A"),

        new("GET", "/api/Doctor", "ADNP"),
        new("GET", "/api/Doctor/{id}", "ADNP"),
        new("POST", "/api/Doctor", "A"),
        new("PUT", "/api/Doctor/{id}", "A"),
        new("DELETE", "/api/Doctor/{id}", "A"),

        new("GET", "/api/MedicalRecord", "DN", PatientOwnOnly: true),
        new("GET", "/api/MedicalRecord/{id}", "DN", PatientOwnOnly: true, TeamOnly: true),
        // Q-158: a linked nurse writes drafts of visits in her department, only their vital signs and notes (Q-159).
        new("POST", "/api/MedicalRecord", "DN"),
        new("PUT", "/api/MedicalRecord/{id}", "DN"),
        new("DELETE", "/api/MedicalRecord/{id}", "DN", TeamOnly: true),
        new("POST", "/api/MedicalRecord/{id}/sign", "D"),
        new("GET", "/api/MedicalRecord/{id}/history", "DN", TeamOnly: true),
        // Q-163 … Q-167: addenda by the care team; correction requests sent and withdrawn by the patient, answered by a doctor.
        new("POST", "/api/MedicalRecord/{id}/addenda", "DN", TeamOnly: true),
        new("POST", "/api/MedicalRecord/{id}/correction-requests", "P", PatientOwnOnly: true),
        new("GET", "/api/MedicalRecord/correction-requests", "DP"),
        new("POST", "/api/MedicalRecord/correction-requests/{id}/accept", "D", TeamOnly: true),
        new("POST", "/api/MedicalRecord/correction-requests/{id}/refuse", "D", TeamOnly: true),
        new("POST", "/api/MedicalRecord/correction-requests/{id}/withdraw", "P", PatientOwnOnly: true),

        // Q-140: only an administrator keeps the nurse profiles and their assignments to another department (R-110).
        new("GET", "/api/Nurse", "A"),
        new("GET", "/api/Nurse/{id}", "A"),
        new("POST", "/api/Nurse", "A"),
        new("PUT", "/api/Nurse/{id}", "A"),
        new("POST", "/api/Nurse/{id}/assignment", "A"),
        new("DELETE", "/api/Nurse/{id}/assignment", "A"),

        new("GET", "/api/Patient", "ADN"),
        new("GET", "/api/Patient/{id}", "ADN", PatientOwnOnly: true),
        // Q-017, Q-024: a doctor neither registers nor edits patients (R-069); a nurse or an administrator does (F-02).
        new("POST", "/api/Patient", "AN"),
        new("PUT", "/api/Patient/{id}", "AN"),
        // Q-094, Q-095 A: deleting archives the patient; only an administrator archives or restores one (R-044).
        new("DELETE", "/api/Patient/{id}", "A"),
        new("POST", "/api/Patient/{id}/restore", "A"),

        new("GET", "/api/Service", "ADNP"),
        new("GET", "/api/Service/{id}", "ADNP"),
        new("POST", "/api/Service", "A"),
        new("PUT", "/api/Service/{id}", "A"),
        new("DELETE", "/api/Service/{id}", "A"),

        new("GET", "/api/User/me", "ADNP"),
        new("GET", "/api/User", "A"),
        new("GET", "/api/User/{id}", "A"),
        new("PUT", "/api/User/{id}/status", "A"),
        new("PUT", "/api/User/{id}/link", "A"),
    };

    public static readonly string[] Identities = { "Anonymous", "NoRole", "Admin", "Doctor", "Nurse", "Patient" };

    /// <summary>A new test user for an identity of the matrix; <c>null</c> for an anonymous caller.</summary>
    public static TestUser? UserFor(string identity) => identity switch
    {
        "Anonymous" => null,
        "NoRole" => TestUser.NoRole(),
        "Admin" => TestUser.Admin(),
        "Doctor" => TestUser.Doctor(),
        "Nurse" => TestUser.Nurse(),
        "Patient" => TestUser.Patient(),
        _ => throw new ArgumentOutOfRangeException(nameof(identity))
    };

    /// <summary>Every (row, identity) pair, with "401", "403" or "allowed".</summary>
    public static IEnumerable<(Row Row, string Identity, string Expected)> Cases()
    {
        foreach (var row in Rows)
            foreach (var identity in Identities)
            {
                if (identity == "Patient" && row.PatientOwnOnly) continue;
                if (row.TeamOnly && identity is "Doctor" or "Nurse" && Expected(row, identity) == "allowed") continue;
                if (row.HolderOnly && Expected(row, identity) == "allowed") continue;
                yield return (row, identity, Expected(row, identity));
            }
    }

    /// <summary>The pairs that must be refused, with the exact status (401 or 403).</summary>
    public static IEnumerable<object[]> RefusedCases() =>
        Cases().Where(c => c.Expected != "allowed")
            .Select(c => new object[] { c.Row.Method, c.Row.Template, c.Identity, int.Parse(c.Expected, System.Globalization.CultureInfo.InvariantCulture) });

    /// <summary>The pairs that must pass authorization.</summary>
    public static IEnumerable<object[]> AllowedCases() =>
        Cases().Where(c => c.Expected == "allowed").Select(c => new object[] { c.Row.Method, c.Row.Template, c.Identity });

    /// <summary>"401", "403", or "allowed" (anything but 401/403: the role passed authorization).</summary>
    private static string Expected(Row row, string identity) => identity switch
    {
        "Anonymous" => "401",
        "NoRole" => "403",
        _ => row.AllowedRoles.Contains(identity[0]) ? "allowed" : "403"
    };
}
