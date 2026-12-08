namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// A synthetic identity as Keycloak would describe it in a token. Every test creates its own users with
/// unique subjects, so no test depends on another test's data.
/// </summary>
public sealed record TestUser(string Subject, string UserName, IReadOnlyList<string> Roles)
{
    /// <summary>The token's email claim. Null leaves the claim out, as Keycloak does for an account without email (Q-067).</summary>
    public string? Email { get; init; }

    /// <summary>
    /// The token's email_verified claim. Null (the default) leaves it out, so no test account is linked at sign-in
    /// unless the test asks for it (RISK_REGISTER Q-105); the admin link tests stay about the admin link.
    /// </summary>
    public bool? EmailVerified { get; init; }

    public static TestUser Create(string prefix, params string[] roles)
    {
        var id = Guid.NewGuid().ToString("N")[..10];
        var userName = $"{prefix}.{id}";
        return new TestUser($"sub-{prefix}-{id}", userName, roles) { Email = $"{userName}@hospital.test" };
    }

    public static TestUser Admin() => Create("admin", "Admin");
    public static TestUser Doctor() => Create("doctor", "Doctor");
    public static TestUser Nurse() => Create("nurse", "Nurse");
    public static TestUser Patient() => Create("patient", "Patient");

    /// <summary>Valid token, but only Keycloak's built-in roles: no hospital role.</summary>
    public static TestUser NoRole() => Create("norole", "offline_access", "default-roles-hospitalrealm");
}
