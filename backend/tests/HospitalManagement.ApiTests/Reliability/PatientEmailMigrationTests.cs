using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-049, R-038: the migration that makes the patient email required and unique (RISK_REGISTER Q-054, Q-056). If the
/// stored data already breaks the rule it stops with a message that gives counts and patient ids but no personal data,
/// and changes nothing; otherwise it stores every email trimmed and in lower case. Each test has its own database in the
/// shared PostgreSQL container, migrated to the migration before this one.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class PatientEmailMigrationTests : IAsyncLifetime
{
    private const string Previous = "20261120093756_AppointmentNoOverlap";
    private const string DuplicateDetail = "A patient with this email is already registered."; // Q-056 (rule 2)

    private readonly ApiFixture _fixture;
    private readonly List<string> _databases = new();

    public PatientEmailMigrationTests(ApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var connection = new NpgsqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        foreach (var name in _databases)
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    // Emails separated by "|"; "<null>" is a missing email. The expected message (Q-056) names the inserted patients'
    // ids as {0}, {1}, … in insertion order.
    [Theory]
    [InlineData("dup.{t}@hospital.test|dup.{t}@hospital.test",
        "Cannot make the patient email unique: 1 email is shared by patients {0}, {1}. Fix these records and restart.")]
    [InlineData("dup.{t}@hospital.test| DUP.{t}@Hospital.Test ",
        "Cannot make the patient email unique: 1 email is shared by patients {0}, {1}. Fix these records and restart.")]
    [InlineData("one.{t}@hospital.test|<null>",
        "Cannot make the patient email unique: 1 patient has no email (id {1}). Fix these records and restart.")]
    [InlineData("one.{t}@hospital.test|",
        "Cannot make the patient email unique: 1 patient has no email (id {1}). Fix these records and restart.")]
    [InlineData("<null>|   |a.{t}@hospital.test|A.{t}@hospital.test|b.{t}@hospital.test|B.{t}@hospital.test",
        "Cannot make the patient email unique: 2 patients have no email (ids {0}, {1}) and 2 emails are shared by patients {2}, {3}; {4}, {5}. Fix these records and restart.")]
    [Trait("Risk", "R-049")]
    [Trait("Risk", "R-038")]
    public async Task Migration_DuplicateOrMissingEmails_StopsWithCountsAndIdsButNoPersonalData_AndChangesNothing(string emails, string expected)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var cs = await NewDatabaseAsync(tag);
        await using var db = Context(cs);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        var values = emails.Split('|').Select(e => e == "<null>" ? null : e.Replace("{t}", tag, StringComparison.Ordinal)).ToArray();
        var names = values.Select((_, i) => $"Mig Patient {tag} {i}").ToArray();
        var ids = await InsertPatientsAsync(cs, names, values);
        var before = await PatientsAsync(cs);

        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());

        Assert.Equal(string.Format(CultureInfo.InvariantCulture, expected, ids.Cast<object>().ToArray()), error.MessageText);
        var text = error.ToString();
        var personal = names.Concat(values).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        Assert.Equal(names.Length, personal.Count(n => n.StartsWith("Mig Patient", StringComparison.Ordinal))); // the names are searched (rule 4)
        Assert.DoesNotContain(personal, v => text.Contains(v, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Previous, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(before, await PatientsAsync(cs)); // nothing deleted or rewritten (Q-054: cleaned by hand)
    }

    [Fact]
    [Trait("Risk", "R-049")]
    [Trait("Scenario", "F-02.3")]
    public async Task Migration_UniqueEmailsInMixedCase_AreStoredNormalised_AndALaterRegistrationInAnotherCaseGets409()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var cs = await NewDatabaseAsync(tag);
        await using (var db = Context(cs))
            await db.GetService<IMigrator>().MigrateAsync(Previous);
        var ids = await InsertPatientsAsync(cs, [$"Mixed {tag}", $"Other {tag}"], [$" Mixed.{tag}@Hospital.Test ", $"other.{tag}@hospital.test"]);
        await using var factory = new ApiFactory(cs); // migrates on start-up, as the API does
        var data = new TestData(factory);
        using var nurse = factory.ClientFor(TestUser.Nurse());

        var response = await nurse.PostAsJsonAsync("/api/Patient",
            TestData.NewPatient($"Second {tag}", $"mixed.{tag}@hospital.test", await data.ServiceIdAsync()), TestData.Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(DuplicateDetail, (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestData.Json))
            .GetProperty("detail").GetString());
        // QD-7 (Q-056): the stored email itself is rewritten, not only compared.
        Assert.Equal(new[] { (ids[0], $"Mixed {tag}", (string?)$"mixed.{tag}@hospital.test"), (ids[1], $"Other {tag}", (string?)$"other.{tag}@hospital.test") },
            await PatientsAsync(cs, r044: true));
    }

    private static ApplicationDbContext Context(string cs) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs).Options);

    private async Task<string> NewDatabaseAsync(string tag)
    {
        var name = $"mig_{tag}";
        await using var connection = new NpgsqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection))
            await create.ExecuteNonQueryAsync();
        _databases.Add(name);
        return new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>A service and the patients, by plain SQL on the schema before the migration; returns the patient ids.</summary>
    private static async Task<int[]> InsertPatientsAsync(string cs, string[] names, string?[] emails)
    {
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await using var service = new NpgsqlCommand("""INSERT INTO "Services" ("Name") VALUES ('Migration service') RETURNING "Id" """, connection);
        var serviceId = (int)(await service.ExecuteScalarAsync())!;
        var ids = new List<int>();
        for (var i = 0; i < names.Length; i++)
        {
            await using var insert = new NpgsqlCommand(
                """INSERT INTO "Patients" ("UserName", "Phone", "Email", "ServiceId") VALUES (@name, 0, @email, @service) RETURNING "Id" """,
                connection);
            insert.Parameters.AddWithValue("name", names[i]);
            insert.Parameters.AddWithValue("email", (object?)emails[i] ?? DBNull.Value);
            insert.Parameters.AddWithValue("service", serviceId);
            ids.Add((int)(await insert.ExecuteScalarAsync())!);
        }
        return ids.ToArray();
    }

    /// <param name="r044">The schema after the R-044 migration, where the name is two columns.</param>
    private static async Task<(int, string, string?)[]> PatientsAsync(string cs, bool r044 = false)
    {
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        // After the R-044 migration the name is two columns; the first space joins them back (Q-094).
        var name = r044 ? """ "FirstName" || ' ' || "LastName" """ : "\"UserName\"";
        await using var query = new NpgsqlCommand($"""SELECT "Id", {name}, "Email" FROM "Patients" ORDER BY "Id" """, connection);
        await using var reader = await query.ExecuteReaderAsync();
        var rows = new List<(int, string, string?)>();
        while (await reader.ReadAsync())
            rows.Add((reader.GetInt32(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return rows.ToArray();
    }
}
