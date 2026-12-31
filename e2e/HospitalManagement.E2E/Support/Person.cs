using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// A person of the scenarios, always with the same name and role (TEST_STRATEGY §9). The step's text chooses the
/// person: <c>nurse "Emily Carter"</c> signs in as Emily Carter, and a name or a role that is not in <see cref="Cast"/> fails
/// the step, so the text and the code cannot name different people.
/// </summary>
public sealed record Person(string Name, string Role, bool IsSample)
{
    /// <summary>The roles as Keycloak names them, with the word a step puts before the name.</summary>
    private static readonly Dictionary<string, string> RoleWords = new()
    {
        ["Admin"] = "administrator", ["Doctor"] = "doctor", ["Nurse"] = "nurse", ["Patient"] = "patient",
    };

    /// <summary>
    /// Sample people exist in every test system (docs/SAMPLE_DATA.md). The others are created by the scenario, with a
    /// random code after their name (<see cref="ScenarioPeople"/>).
    /// </summary>
    private static readonly Person[] Cast =
    [
        new("Amelia Hart", "Admin", IsSample: true),
        new("Oliver Bennett", "Doctor", IsSample: true),
        new("Emily Carter", "Nurse", IsSample: true),
        new("James Whitfield", "Nurse", IsSample: true),
        new("Lucy Fletcher", "Patient", IsSample: true),
        new("Nina Kovac", "Patient", IsSample: false),
        new("Marko Juric", "Patient", IsSample: false),
        new("Ana Babic", "Doctor", IsSample: false),
        new("Luka Peric", "Doctor", IsSample: false),
    ];

    public string FirstName => Name.Split(' ')[0];

    public static Person Administrator => Named("Amelia Hart");

    public static Person Named(string name) => Cast.SingleOrDefault(p => p.Name == name)
        ?? throw new ArgumentException($"\"{name}\" is not one of the people of the scenarios ({nameof(Person)}.{nameof(Cast)})", nameof(name));

    /// <summary>
    /// Reads <c>nurse "Emily Carter"</c>, for a patient also <c>"Nina Kovac"</c>, and <c>the nurse</c>: a step that is
    /// about what a role may do names only the role, whose test account is the first sample person of that role.
    /// </summary>
    public static Person Parse(string text)
    {
        if (text.StartsWith("the ", StringComparison.Ordinal))
            return Cast.First(p => p.IsSample && RoleWords[p.Role] == text["the ".Length..]);
        var parts = text.Split('"');
        var person = Named(parts[1]);
        var role = parts[0].TrimEnd();
        if (role != RoleWords[person.Role] && !(role.Length == 0 && person.Role == "Patient"))
            throw new ArgumentException($"{text}: write {person}", nameof(text));
        return person;
    }

    /// <summary>The person of a table row with the columns "name" and "role".</summary>
    public static Person Named(string name, string role) => Named(name) is var person && RoleWords[person.Role] == role
        ? person : throw new ArgumentException($"{name} is not a {role}, but {person}", nameof(role));

    public override string ToString() => $"{RoleWords[Role]} \"{Name}\"";
}

/// <summary>Lets a step name a person or a role: "{person} has signed in to the web application".</summary>
[Binding]
public sealed class PersonTransformation
{
    [StepArgumentTransformation("(the (?:administrator|doctor|nurse|patient)|(?:(?:administrator|doctor|nurse|patient) )?\"[A-Z][a-z]+ [A-Z][a-z]+\")", Name = "person")]
    public static Person ToPerson(string text) => Person.Parse(text);
}
