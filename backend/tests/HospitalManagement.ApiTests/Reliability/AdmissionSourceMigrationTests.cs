using System.Globalization;
using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-161: the migration that lets a record name a stay (RISK_REGISTER Q-179) leaves every existing record as it is, also the
/// oldest ones without a visit (Q-131). The test has its own database in the shared PostgreSQL container, migrated to the
/// migration before this one.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class AdmissionSourceMigrationTests : IAsyncLifetime
{
    private const string Previous = "20261223120000_Admissions";
    private const string ThisMigration = "20261224120000_RecordFromStay";

    private readonly ApiFixture _fixture;
    private readonly List<string> _databases = new();

    public AdmissionSourceMigrationTests(ApiFixture fixture) => _fixture = fixture;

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
    [Trait("Risk", "R-161")]
    [Trait("Scenario", "F-22.7")]
    public async Task Migration_ExistingRecords_KeepTheirVisitOrNone_AndGetNoStay()
    {
        var (cs, db) = await PreviousDatabaseAsync();
        await using var owned = db;
        await using var connection = await OpenAsync(cs);
        var (patient, doctor) = await PatientAndDoctorAsync(connection);
        var visit = await VisitAsync(connection, patient, doctor);
        var ofAVisit = await RecordAsync(connection, patient, doctor, visit);
        var withoutASource = await RecordAsync(connection, patient, doctor, null); // from before Q-131

        await db.GetService<IMigrator>().MigrateAsync(ThisMigration); // only this migration: later ones are not what this test is about

        await using var query = new NpgsqlCommand(
            """SELECT "Id", "AppointmentId", "AdmissionId", "StayDepartmentId", "Diagnosis" FROM "MedicalRecords" ORDER BY "Id" """, connection);
        await using var reader = await query.ExecuteReaderAsync();
        var records = new List<(int, int?, int?, int?, string)>();
        while (await reader.ReadAsync())
            records.Add((reader.GetInt32(0), Number(reader, 1), Number(reader, 2), Number(reader, 3), reader.GetString(4)));
        Assert.Equal(new (int, int?, int?, int?, string)[]
        {
            (ofAVisit, visit, null, null, "Migrated diagnosis"), (withoutASource, null, null, null, "Migrated diagnosis")
        }, records);
    }

    private static int? Number(NpgsqlDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetInt32(column);

    private async Task<(string, ApplicationDbContext)> PreviousDatabaseAsync()
    {
        var name = $"smig_{Guid.NewGuid().ToString("N")[..8]}";
        await using (var connection = new NpgsqlConnection(_fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await create.ExecuteNonQueryAsync();
        }
        _databases.Add(name);
        var cs = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = name }.ConnectionString;
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs).Options);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        return (cs, db);
    }

    private static async Task<NpgsqlConnection> OpenAsync(string cs)
    {
        var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<int> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<(int, int)> PatientAndDoctorAsync(NpgsqlConnection connection)
    {
        var service = await ScalarAsync(connection,
            """INSERT INTO "Services" ("Name", "Description") VALUES ('Migration service', '') RETURNING "Id" """);
        var patient = await ScalarAsync(connection, $"""
            INSERT INTO "Patients" ("FirstName", "LastName", "Email", "Phone", "DateOfBirth", "ServiceId")
            VALUES ('Test', 'Migrated', 'mig.patient@hospital.test', '+38761000000', '1980-01-01', {service}) RETURNING "Id"
            """);
        var doctor = await ScalarAsync(connection,
            """INSERT INTO "Doctors" ("FirstName", "LastName") VALUES ('Test', 'Doctor') RETURNING "Id" """);
        return (patient, doctor);
    }

    private static Task<int> VisitAsync(NpgsqlConnection connection, int patient, int doctor) => ScalarAsync(connection, $"""
        INSERT INTO "Appointments" ("PatientId", "DoctorId", "ScheduledAt", "DurationMinutes", "EndsAt", "Status", "CreatedAt")
        VALUES ({patient}, {doctor}, now() - interval '1 hour', 30, now() - interval '30 minutes', 'Completed', now()) RETURNING "Id"
        """);

    private static Task<int> RecordAsync(NpgsqlConnection connection, int patient, int doctor, int? visit) =>
        ScalarAsync(connection, $"""
            INSERT INTO "MedicalRecords" ("PatientId", "DoctorId", "AppointmentId", "Diagnosis", "Status", "CreatedAt")
            VALUES ({patient}, {doctor}, {visit?.ToString(CultureInfo.InvariantCulture) ?? "NULL"}, 'Migrated diagnosis', 'Draft', now()) RETURNING "Id"
            """);
}
