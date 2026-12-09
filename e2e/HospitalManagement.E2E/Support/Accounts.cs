namespace HospitalManagement.E2E.Support;

/// <summary>
/// The named sample users of the realm file (keycloak/realms/HospitalRealm-realm.json), two per role (product owner,
/// 2026-12-08, RISK_REGISTER Q-128), with the name the web application shows for each.
/// </summary>
public static class Accounts
{
    public const string Admin = "amelia.hart";
    public const string Nurse = "emily.carter";

    public static readonly IReadOnlyDictionary<string, string> DisplayNames = new Dictionary<string, string>
    {
        ["amelia.hart"] = "Amelia Hart",
        ["thomas.reed"] = "Thomas Reed",
        ["oliver.bennett"] = "Oliver Bennett",
        ["grace.holloway"] = "Grace Holloway",
        ["emily.carter"] = "Emily Carter",
        ["james.whitfield"] = "James Whitfield",
        ["lucy.fletcher"] = "Lucy Fletcher",
        ["henry.walsh"] = "Henry Walsh",
    };
}
