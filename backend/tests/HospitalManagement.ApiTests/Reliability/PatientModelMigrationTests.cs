using System.Globalization;
using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-086: the migration of the patient model (R-044, RISK_REGISTER Q-094, Q-095 G) converts the stored rows instead of
/// losing them. Names are split at the first space after trimming; a name without a space is a last name with the first
/// name "Unknown"; an empty or missing one is "Unknown Unknown". Phones become "+447700900" and the last three digits of
/// the id. Every patient gets a date of birth between 1950 and 1999. Each test has its own database in the shared
/// PostgreSQL container, migrated to the migration before this one.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class PatientModelMigrationTests : IAsyncLifetime
{
    private const string Previous = "20261201135355_PatientEmailUnique";

    private readonly ApiFixture _fixture;
    private readonly List<string> _databases = new();

    public PatientModelMigrationTests(ApiFixture fixture) => _fixture = fixture;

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

    [Fact]
    [Trait("Risk", "R-086")]
    [Trait("Risk", "R-044")]
    public async Task Migration_SplitsNames_ReplacesPhones_AndGivesEveryPatientADateOfBirth()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var cs = await NewDatabaseAsync(tag);
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs).Options);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        string?[] names = ["Ana Maria Example", "Solo", "", null, "  Lead   Space Name ", "   "];
        var ids = await InsertPatientsAsync(cs, names);

        await db.Database.MigrateAsync();

        var rows = await PatientsAsync(cs);
        Assert.Equal(new[]
        {
            (ids[0], "Ana", "Maria Example"), (ids[1], "Unknown", "Solo"), (ids[2], "Unknown", "Unknown"),
            (ids[3], "Unknown", "Unknown"), (ids[4], "Lead", "Space Name"), (ids[5], "Unknown", "Unknown"),
        }, rows.Select(r => (r.Id, r.First, r.Last)).ToArray());
        // From the ids the test inserted (rule 3): "+447700900" and the id's last three digits, zero-padded.
        Assert.Equal(ids.Select(id => "+447700900" + (id % 1000).ToString("000", CultureInfo.InvariantCulture)).ToArray(),
            rows.Select(r => r.Phone).ToArray());
        // The documented synthetic date, from the ids the test inserted (rule 3): 1950-01-01 plus (id × 37 mod 18262) days,
        // which stays between 1950 and 1999.
        Assert.Equal(ids.Select(id => new DateOnly(1950, 1, 1).AddDays(id * 37 % 18262)).ToArray(), rows.Select(r => r.DateOfBirth).ToArray());
        Assert.Equal(ids.Select(_ => (DateTime?)null).ToArray(), rows.Select(r => r.ArchivedAt).ToArray());
    }

    [Fact]
    [Trait("Risk", "R-086")]
    public async Task Migration_PhoneRule_IsEnforcedByTheDatabase()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var cs = await NewDatabaseAsync(tag);
        await using (var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs).Options))
            await db.Database.MigrateAsync();
        var ids = await InsertPatientsAsync(cs, ["Ana Example"], migrated: true, phone: "+38761123456"); // positive control

        var error = await Assert.ThrowsAsync<PostgresException>(() => InsertPatientsAsync(cs, ["Ben Example"], migrated: true, phone: "38761123456"));

        Assert.Equal(("23514", "CK_Patients_Phone"), (error.SqlState, error.ConstraintName)); // check_violation
        Assert.Equal(ids.Select(id => id).ToArray(), (await PatientsAsync(cs)).Select(r => r.Id).ToArray());
    }

    private async Task<string> NewDatabaseAsync(string tag)
    {
        var name = $"pmig_{tag}";
        await using var connection = new NpgsqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection))
            await create.ExecuteNonQueryAsync();
        _databases.Add(name);
        return new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>A service and the patients, by plain SQL on the schema before or after the migration; returns the ids.</summary>
    private static async Task<int[]> InsertPatientsAsync(string cs, string?[] names, bool migrated = false, string phone = "")
    {
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await using var service = new NpgsqlCommand("""INSERT INTO "Services" ("Name") VALUES ('Migration service') RETURNING "Id" """, connection);
        var serviceId = (int)(await service.ExecuteScalarAsync())!;
        var ids = new List<int>();
        for (var i = 0; i < names.Length; i++)
        {
            await using var insert = new NpgsqlCommand(migrated
                ? """
                  INSERT INTO "Patients" ("FirstName", "LastName", "DateOfBirth", "Phone", "Email", "ServiceId")
                  VALUES (@name, 'Example', DATE '1985-05-20', @phone, @email, @service) RETURNING "Id"
                  """
                : """INSERT INTO "Patients" ("UserName", "Phone", "Email", "ServiceId") VALUES (@name, 61234567, @email, @service) RETURNING "Id" """,
                connection);
            insert.Parameters.AddWithValue("name", (object?)names[i] ?? DBNull.Value);
            insert.Parameters.AddWithValue("phone", phone);
            insert.Parameters.AddWithValue("email", $"mig.{Guid.NewGuid():N}@hospital.test");
            insert.Parameters.AddWithValue("service", serviceId);
            ids.Add((int)(await insert.ExecuteScalarAsync())!);
        }
        return ids.ToArray();
    }

    private static async Task<(int Id, string First, string Last, string Phone, DateOnly DateOfBirth, DateTime? ArchivedAt)[]> PatientsAsync(string cs)
    {
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await using var query = new NpgsqlCommand(
            """SELECT "Id", "FirstName", "LastName", "Phone", "DateOfBirth", "ArchivedAt" FROM "Patients" ORDER BY "Id" """, connection);
        await using var reader = await query.ExecuteReaderAsync();
        var rows = new List<(int, string, string, string, DateOnly, DateTime?)>();
        while (await reader.ReadAsync())
            rows.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetFieldValue<DateOnly>(4), reader.IsDBNull(5) ? null : reader.GetDateTime(5)));
        return rows.ToArray();
    }
}
