using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>
/// A person of the scenarios, always with the same name and role (TEST_STRATEGY §9). The step's text chooses the
/// person: "nurse Emily Carter" signs in as Emily Carter, and a name or a role that is not in <see cref="Cast"/> fails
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

    /// <summary>Reads "nurse Emily Carter" or, for a patient, also "Nina Kovac". Staff are always named with their role.</summary>
    public static Person Parse(string text)
    {
        var words = text.Split(' ');
        var person = Named(string.Join(' ', words[^2..]));
        var role = words.Length == 3 ? words[0] : null;
        if (role != RoleWords[person.Role] && !(role == null && person.Role == "Patient"))
            throw new ArgumentException($"\"{text}\": write \"{person}\"", nameof(text));
        return person;
    }

    public override string ToString() => $"{RoleWords[Role]} {Name}";
}

/// <summary>Lets a step name a person: "{person} has signed in to the web application".</summary>
[Binding]
public sealed class PersonTransformation
{
    [StepArgumentTransformation("((?:administrator |doctor |nurse |patient )?[A-Z][a-z]+ [A-Z][a-z]+)", Name = "person")]
    public static Person ToPerson(string text) => Person.Parse(text);
}
