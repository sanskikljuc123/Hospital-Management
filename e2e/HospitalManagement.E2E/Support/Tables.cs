using Reqnroll;

namespace HospitalManagement.E2E.Support;

/// <summary>Reads the tables of the steps.</summary>
public static class Tables
{
    /// <summary>
    /// A table of two columns without a header row, one property per line ("Department | Cardiology"). Exactly the
    /// properties in <paramref name="names"/>, so a property that nothing checks cannot stand in the text.
    /// </summary>
    public static Dictionary<string, string> Properties(this DataTable table, params string[] names)
    {
        var properties = table.Rows.Select(r => (Name: r[0], Value: r[1])) // the first line is Reqnroll's header row
            .Prepend((Name: table.Header.First(), Value: table.Header.Last())).ToDictionary(p => p.Name, p => p.Value);
        Assert.Equal(names.Order(StringComparer.Ordinal), properties.Keys.Order(StringComparer.Ordinal));
        return properties;
    }
}
