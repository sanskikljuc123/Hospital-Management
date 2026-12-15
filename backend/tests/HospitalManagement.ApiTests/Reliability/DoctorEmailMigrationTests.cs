using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-135: the migration that gives doctors an email (RISK_REGISTER Q-147 2) copies the linked account's email, trimmed and
/// in lower case, into each linked doctor, whatever the account's role (Q-147 4), so a linked doctor can still be edited.
/// A doctor stays without an email when the account has none, when no account is linked, or when the address would not
/// be unique among doctors and nurses (Q-147 5). The test has its own database in the shared PostgreSQL container,
/// migrated to the migration before this one.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class DoctorEmailMigrationTests : IAsyncLifetime
{
    private const string Previous = "20261214120000_NurseEmailAndAutoLink";

    private readonly ApiFixture _fixture;
    private readonly List<string> _databases = new();

    public DoctorEmailMigrationTests(ApiFixture fixture) => _fixture = fixture;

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
    [Trait("Risk", "R-135")]
    [Trait("Risk", "R-133")]
    [Trait("Scenario", "F-18.9")]
    public async Task Migration_LinkedDoctorsGetTheirAccountsEmailTrimmedInLowerCase_OthersStayWithout()
    {
        var cs = await NewDatabaseAsync(Guid.NewGuid().ToString("N")[..8]);
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs).Options);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        await using var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        await ExecuteAsync(connection, """INSERT INTO "Nurses" ("FirstName", "LastName", "Email") VALUES ('Test', 'Nurse', 'taken.nurse@hospital.test')""");
        var doctorAccount = await UserAsync(connection, "doctor", "Doctor", " Doc.One@Hospital.TEST ");
        var patientAccount = await UserAsync(connection, "patient", "Patient", "pat.two@hospital.test");
        var noEmail = await UserAsync(connection, "noemail", "Doctor", null);
        var nursesEmail = await UserAsync(connection, "nursemail", "Doctor", "Taken.Nurse@hospital.test");
        var sharedA = await UserAsync(connection, "shared-a", "Doctor", "shared@hospital.test");
        var sharedB = await UserAsync(connection, "shared-b", "Doctor", " SHARED@hospital.test");
        int?[] linkedTo = [doctorAccount, patientAccount, noEmail, null, nursesEmail, sharedA, sharedB];
        var ids = new List<int>();
        foreach (var userId in linkedTo)
            ids.Add(await DoctorAsync(connection, userId));

        await db.Database.MigrateAsync();

        Assert.Equal(new (int, string?, string?, int?, bool)[]
        {
            (ids[0], "doc.one@hospital.test", null, doctorAccount, false),
            (ids[1], "pat.two@hospital.test", null, patientAccount, false), // a link of another role is kept (Q-147 4)
            (ids[2], null, null, noEmail, false),
            (ids[3], null, null, null, false),
            (ids[4], null, null, nursesEmail, false), // a nurse holds the address
            (ids[5], null, null, sharedA, false),     // two linked doctors' accounts share it
            (ids[6], null, null, sharedB, false),
        }, await DoctorsAsync(connection));
    }

    private async Task<string> NewDatabaseAsync(string tag)
    {
        var name = $"dmig_{tag}";
        await using var connection = new NpgsqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection))
            await create.ExecuteNonQueryAsync();
        _databases.Add(name);
        return new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = name }.ConnectionString;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> UserAsync(NpgsqlConnection connection, string name, string role, string? email)
    {
        await using var insert = new NpgsqlCommand("""
            INSERT INTO "Users" ("KeycloakId", "UserName", "Email", "Role", "IsActive", "CreatedAt", "PatientAutoLinkBlocked",
                                 "NurseAutoLinkBlocked")
            VALUES (@subject, @name, @email, @role, TRUE, now(), FALSE, FALSE) RETURNING "Id"
            """, connection);
        insert.Parameters.AddWithValue("subject", $"sub-mig-{name}-{Guid.NewGuid():N}"[..40]);
        insert.Parameters.AddWithValue("name", $"mig.{name}");
        insert.Parameters.AddWithValue("email", (object?)email ?? DBNull.Value);
        insert.Parameters.AddWithValue("role", role);
        return (int)(await insert.ExecuteScalarAsync())!;
    }

    private static async Task<int> DoctorAsync(NpgsqlConnection connection, int? userId)
    {
        await using var insert = new NpgsqlCommand(
            """INSERT INTO "Doctors" ("FirstName", "LastName", "UserId") VALUES ('Test', 'Migrated', @user) RETURNING "Id" """, connection);
        insert.Parameters.AddWithValue("user", (object?)userId ?? DBNull.Value);
        return (int)(await insert.ExecuteScalarAsync())!;
    }

    private static async Task<(int, string?, string?, int?, bool)[]> DoctorsAsync(NpgsqlConnection connection)
    {
        await using var query = new NpgsqlCommand("""
            SELECT d."Id", d."Email", d."EmployeeNumber", d."UserId", coalesce(u."DoctorAutoLinkBlocked", FALSE)
            FROM "Doctors" AS d LEFT JOIN "Users" AS u ON u."Id" = d."UserId"
            ORDER BY d."Id"
            """, connection);
        await using var reader = await query.ExecuteReaderAsync();
        var rows = new List<(int, string?, string?, int?, bool)>();
        while (await reader.ReadAsync())
            rows.Add((reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.GetBoolean(4)));
        return rows.ToArray();
    }
}
